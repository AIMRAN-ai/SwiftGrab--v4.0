using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace SwiftGrab.Services.VideoDownload;

internal enum AudioCheck { NotChecked, Present, Converted, Recovered, SourceIsSilent }

/// <summary>
/// Confirms with ffprobe that a finished video has sound that Windows players can decode,
/// and repairs it when it does not.
/// </summary>
internal sealed class MediaFinalizer(IProcessRunner runner, string ffmpeg, string ffprobe)
{
    /// <param name="fetchAudio">
    /// Downloads the best audio track and returns its path, or null when the source has none.
    /// </param>
    public async Task<AudioCheck> EnsureAudioAsync(string path,
        Func<CancellationToken, Task<string?>> fetchAudio, CancellationToken token)
    {
        if (await ProbeAsync(path, token).ConfigureAwait(false) is not { } streams) return AudioCheck.NotChecked;
        if (!streams.Any(s => s.Type == "video")) return AudioCheck.NotChecked;
        if (streams.FirstOrDefault(s => s.Type == "audio") is { } audio)
        {
            if (!NeedsAac(path, audio.Codec)) return AudioCheck.Present;
            await RewriteAsync(path, ["-i", path], ["-map", "0:v:0", "-map", "0:a:0", "-c:v", "copy", .. Aac], token)
                .ConfigureAwait(false);
            return AudioCheck.Converted;
        }

        if (await fetchAudio(token).ConfigureAwait(false) is not { } track) return AudioCheck.SourceIsSilent;
        try
        {
            var codec = (await ProbeAsync(track, token).ConfigureAwait(false))?.FirstOrDefault(s => s.Type == "audio")?.Codec;
            if (codec == null) return AudioCheck.SourceIsSilent;
            await RewriteAsync(path, ["-i", path, "-i", track],
                ["-map", "0:v:0", "-map", "1:a:0", "-c:v", "copy", .. NeedsAac(path, codec) ? Aac : ["-c:a", "copy"]], token)
                .ConfigureAwait(false);
            return AudioCheck.Recovered;
        }
        finally { File.Delete(track); }
    }

    private static readonly string[] Aac = ["-c:a", "aac", "-b:a", "192k"];

    // Opus and Vorbis are valid in MP4, but Windows Media Player and many TVs play such files silently.
    private static bool NeedsAac(string path, string codec) =>
        IsMp4(path) && codec is "opus" or "vorbis";

    private static bool IsMp4(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".m4v" or ".mov";

    private sealed record StreamInfo(string Type, string Codec);

    private async Task<List<StreamInfo>?> ProbeAsync(string path, CancellationToken token)
    {
        var run = await runner.RunAsync(Start(ffprobe,
            ["-v", "error", "-show_entries", "stream=codec_type,codec_name", "-of", "json", path]),
            timeoutSeconds: 60, cancellationToken: token).ConfigureAwait(false);
        if (run.ExitCode != 0) return null;
        try
        {
            using var json = JsonDocument.Parse(string.Join('\n', run.StdOut));
            if (!json.RootElement.TryGetProperty("streams", out var list)) return null;
            string Read(JsonElement e, string key) => e.TryGetProperty(key, out var v) ? v.GetString() ?? "" : "";
            return list.EnumerateArray().Select(s => new StreamInfo(Read(s, "codec_type"), Read(s, "codec_name"))).ToList();
        }
        catch (JsonException) { return null; }
    }

    private async Task RewriteAsync(string path, string[] inputs, string[] options, CancellationToken token)
    {
        // Write beside the file and swap only after success, so a failure leaves the original intact.
        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,
            Guid.NewGuid().ToString("N") + Path.GetExtension(path));
        try
        {
            string[] fast = IsMp4(path) ? ["-movflags", "+faststart"] : [];
            var run = await runner.RunAsync(Start(ffmpeg,
                ["-hide_banner", "-nostdin", "-y", "-loglevel", "error", .. inputs, .. options, .. fast, temporary]),
                cancellationToken: token).ConfigureAwait(false);
            if (run.ExitCode != 0 || !File.Exists(temporary) || new FileInfo(temporary).Length == 0)
                throw new InvalidOperationException("FFmpeg could not add the audio track. " + run.StdErr.LastOrDefault());
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static ProcessStartInfo Start(string file, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo { FileName = file, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }
}
