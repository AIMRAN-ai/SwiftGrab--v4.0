using SwiftGrab.Models;
using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Handles native messaging protocol communication with browser extensions.
    /// Chrome/Edge native messaging uses stdin/stdout with length-prefixed JSON messages.
    /// </summary>
    public class NativeMessagingHost
    {
        private readonly Stream _inputStream;
        private readonly Stream _outputStream;

        /// <summary>
        /// Event raised when a download request is received from the browser.
        /// </summary>
        public event EventHandler<BrowserDownloadRequest>? DownloadRequestReceived;

        /// <summary>
        /// Creates a new native messaging host using standard input/output streams.
        /// </summary>
        public NativeMessagingHost()
            : this(Console.OpenStandardInput(), Console.OpenStandardOutput())
        {
        }

        /// <summary>
        /// Creates a new native messaging host with custom streams (for testing).
        /// </summary>
        public NativeMessagingHost(Stream inputStream, Stream outputStream)
        {
            _inputStream = inputStream ?? throw new ArgumentNullException(nameof(inputStream));
            _outputStream = outputStream ?? throw new ArgumentNullException(nameof(outputStream));
        }

        /// <summary>
        /// Starts listening for messages from the browser extension.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token to stop listening.</param>
        public async Task StartListeningAsync(CancellationToken cancellationToken = default)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    var message = await ReadMessageAsync(cancellationToken).ConfigureAwait(false);
                    if (message == null)
                    {
                        break; // Stream closed
                    }

                    var request = JsonSerializer.Deserialize<BrowserDownloadRequest>(message);
                    if (request != null && !string.IsNullOrEmpty(request.Url))
                    {
                        DownloadRequestReceived?.Invoke(this, request);

                        // Send acknowledgment
                        await SendMessageAsync(new { success = true, message = "Download queued" }, cancellationToken)
                            .ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // Log error but continue listening
                    await SendMessageAsync(new { success = false, error = ex.Message }, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Reads a single message from the native messaging stream.
        /// Format: 4-byte little-endian length prefix followed by UTF-8 JSON.
        /// </summary>
        private async Task<string?> ReadMessageAsync(CancellationToken cancellationToken)
        {
            var lengthBytes = new byte[4];
            var totalReadLength = 0;
            
            while (totalReadLength < 4)
            {
                var read = await _inputStream.ReadAsync(
                    lengthBytes.AsMemory(totalReadLength, 4 - totalReadLength), 
                    cancellationToken).ConfigureAwait(false);
                
                if (read == 0)
                {
                    return null; // Stream closed
                }
                
                totalReadLength += read;
            }

            var messageLength = BitConverter.ToInt32(lengthBytes, 0);
            
            if (messageLength <= 0 || messageLength > 1024 * 1024) // Max 1MB
            {
                throw new InvalidOperationException($"Invalid message length: {messageLength}");
            }

            var messageBytes = new byte[messageLength];
            var totalRead = 0;
            
            while (totalRead < messageLength)
            {
                var read = await _inputStream.ReadAsync(
                    messageBytes.AsMemory(totalRead, messageLength - totalRead), 
                    cancellationToken).ConfigureAwait(false);
                
                if (read == 0)
                {
                    throw new InvalidOperationException("Unexpected end of stream");
                }
                
                totalRead += read;
            }

            return Encoding.UTF8.GetString(messageBytes);
        }

        /// <summary>
        /// Sends a message to the browser extension.
        /// </summary>
        public async Task SendMessageAsync<T>(T message, CancellationToken cancellationToken = default)
        {
            var json = JsonSerializer.Serialize(message);
            var messageBytes = Encoding.UTF8.GetBytes(json);
            var lengthBytes = BitConverter.GetBytes(messageBytes.Length);

            await _outputStream.WriteAsync(lengthBytes.AsMemory(), cancellationToken).ConfigureAwait(false);
            await _outputStream.WriteAsync(messageBytes.AsMemory(), cancellationToken).ConfigureAwait(false);
            await _outputStream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Gets the native messaging host manifest for Chrome/Edge.
        /// </summary>
        /// <param name="hostExecutablePath">Full path to the native host executable.</param>
        /// <param name="extensionId">Chrome extension ID (for allowed_origins).</param>
        public static string GenerateHostManifest(string hostExecutablePath, string extensionId)
        {
            var manifest = new
            {
                name = "com.swiftgrab.downloader",
                description = "SwiftGrab Download Manager Native Host",
                path = hostExecutablePath.Replace("\\", "\\\\"),
                type = "stdio",
                allowed_origins = new[] { $"chrome-extension://{extensionId}/" }
            };

            return JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
        }
    }
}
