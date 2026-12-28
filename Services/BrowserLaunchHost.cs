using System.Buffers.Binary;
using System.IO;
using System.Text.Json;

namespace SwiftGrab.Services;

/// <summary>
/// The native messaging host. The browser starts it when the extension finds SwiftGrab closed.
/// It only starts the application; the download itself then goes over the local bridge.
/// </summary>
internal static class BrowserLaunchHost
{
    public static int Run(string[] args, Stream input, Stream output, Func<bool> start)
    {
        // The browser checks the origin too. This covers a manifest that someone edited.
        if (!args.Contains(NativeHostBridgeService.ExtensionOrigin + "/")) return 1;
        try
        {
            Span<byte> size = stackalloc byte[4];
            input.ReadExactly(size);
            if (BinaryPrimitives.ReadInt32LittleEndian(size) is not (> 0 and <= 4096) and var length)
                throw new InvalidDataException($"Unexpected message length {length}.");
            var message = new byte[BinaryPrimitives.ReadInt32LittleEndian(size)];
            input.ReadExactly(message);
            using var json = JsonDocument.Parse(message);
            var action = json.RootElement.TryGetProperty("action", out var value) ? value.GetString() : null;
            Reply(output, action == "launch" && start() ? new { status = "ok", message = "Started" }
                : new { status = "error", message = "SwiftGrab could not be started." });
            return 0;
        }
        catch (Exception ex)
        {
            try { Reply(output, new { status = "error", message = ex.Message }); } catch (IOException) { }
            return 1;
        }
    }

    private static void Reply(Stream output, object message)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message);
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        output.Write(frame);
        output.Flush();
    }
}
