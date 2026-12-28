using System.Globalization;
using SwiftGrab.Models;

namespace SwiftGrab.Services.VideoDownload;

/// <summary>Turns a requested quality into yt-dlp selection options that always include audio.</summary>
internal sealed record VideoQuality(string Selector, string? Sort, bool AudioOnly, string AudioFormat, string Label)
{
    /// <summary>Best picture plus best sound, or the best single file that has both.</summary>
    internal const string WithAudio = "bv*+ba/b";

    /// <param name="quality">"best", "audio", "mp3", "m4a", "4K", "1080p" or any other height.</param>
    public static VideoQuality Parse(string? quality)
    {
        var value = quality?.Trim().ToLowerInvariant() ?? "";
        value = value switch { "8k" => "4320p", "4k" => "2160p", "2k" => "1440p", _ => value };
        if (value is "audio" or "mp3") return new("ba/b", null, true, "mp3", "audio");
        if (value == "m4a") return new("ba/b", "acodec:aac", true, "m4a", "audio");

        // "res" is the smaller dimension, so portrait video is capped correctly, and it falls back to
        // the nearest available size. H.264 and AAC win ties because every Windows player supports them.
        // Above 1080p sites offer VP9 or AV1 only; resolution is compared first, so those are still used.
        const string rest = "fps,vcodec:h264,lang,acodec:aac";
        return int.TryParse(value.TrimEnd('p'), NumberStyles.None, CultureInfo.InvariantCulture, out var height) && height is >= 100 and <= 8640
            ? new(WithAudio, $"res:{height},{rest}", false, "mp3", $"{height}p")
            : new(WithAudio, $"res,{rest}", false, "mp3", "best");
    }

    /// <summary>
    /// Selector for a stream picked in the format dialog. Site format IDs can change between listing
    /// and downloading, so the nearest equivalent follows the exact IDs.
    /// </summary>
    public static string ForFormat(VideoFormat format, string? audioFormatId)
    {
        if (format.IsAudioOnly) return $"{format.FormatId}/ba/b";
        var cap = format.Height is { } height ? $"[height<={height}]" : "";
        if (audioFormatId != null)
            return $"{format.FormatId}+{audioFormatId}/{format.FormatId}+ba/bv*{cap}+ba/b{cap}/b";
        return format.IsVideoOnly ? $"{format.FormatId}/bv{cap}/bv" : $"{format.FormatId}/b{cap}/bv*{cap}+ba/b";
    }
}
