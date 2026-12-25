using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Helpers
{
    /// <summary>
    /// A stream wrapper that throttles read throughput to a specified maximum bytes-per-second.
    /// Used to implement per-download and global speed limiting.
    /// </summary>
    public class ThrottledStream : Stream
    {
        private readonly Stream _innerStream;
        private readonly long _maxBytesPerSecond;
        private long _bytesReadInCurrentWindow;
        private readonly Stopwatch _windowStopwatch;

        private const int WindowMs = 100; // 100ms sliding window for smooth throttling

        /// <summary>
        /// Creates a throttled stream wrapper.
        /// </summary>
        /// <param name="innerStream">The underlying stream to throttle.</param>
        /// <param name="maxBytesPerSecond">Maximum read speed in bytes per second. 0 = unlimited.</param>
        public ThrottledStream(Stream innerStream, long maxBytesPerSecond)
        {
            _innerStream = innerStream ?? throw new ArgumentNullException(nameof(innerStream));
            _maxBytesPerSecond = maxBytesPerSecond;
            _windowStopwatch = Stopwatch.StartNew();
        }

        public override bool CanRead => _innerStream.CanRead;
        public override bool CanSeek => _innerStream.CanSeek;
        public override bool CanWrite => _innerStream.CanWrite;
        public override long Length => _innerStream.Length;

        public override long Position
        {
            get => _innerStream.Position;
            set => _innerStream.Position = value;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            _innerStream.Read(buffer, offset, count);

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            await ThrottleAsync(cancellationToken).ConfigureAwait(false);

            // Limit read chunk to prevent burst reads
            var maxChunk = GetMaxChunkSize(count);
            var bytesRead = await _innerStream.ReadAsync(buffer.AsMemory(offset, maxChunk), cancellationToken).ConfigureAwait(false);

            Interlocked.Add(ref _bytesReadInCurrentWindow, bytesRead);
            return bytesRead;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await ThrottleAsync(cancellationToken).ConfigureAwait(false);

            var maxChunk = GetMaxChunkSize(buffer.Length);
            var bytesRead = await _innerStream.ReadAsync(buffer[..maxChunk], cancellationToken).ConfigureAwait(false);

            Interlocked.Add(ref _bytesReadInCurrentWindow, bytesRead);
            return bytesRead;
        }

        private int GetMaxChunkSize(int requestedCount)
        {
            if (_maxBytesPerSecond <= 0) return requestedCount;

            // Limit each read to the window's byte allowance
            var bytesPerWindow = (int)(_maxBytesPerSecond * WindowMs / 1000);
            return Math.Min(requestedCount, Math.Max(bytesPerWindow, 1024));
        }

        private async Task ThrottleAsync(CancellationToken cancellationToken)
        {
            if (_maxBytesPerSecond <= 0) return;

            var elapsedMs = _windowStopwatch.Elapsed.TotalMilliseconds;

            if (elapsedMs >= WindowMs)
            {
                // Reset window
                _windowStopwatch.Restart();
                Interlocked.Exchange(ref _bytesReadInCurrentWindow, 0);
                return;
            }

            // Check if we've exceeded the rate for this window
            var bytesPerWindow = _maxBytesPerSecond * WindowMs / 1000;
            var currentBytes = Interlocked.Read(ref _bytesReadInCurrentWindow);

            if (currentBytes >= bytesPerWindow)
            {
                var waitMs = (int)(WindowMs - elapsedMs);
                if (waitMs > 0)
                {
                    await Task.Delay(waitMs, cancellationToken).ConfigureAwait(false);
                }

                _windowStopwatch.Restart();
                Interlocked.Exchange(ref _bytesReadInCurrentWindow, 0);
            }
        }

        public override void Flush() => _innerStream.Flush();
        public override long Seek(long offset, SeekOrigin origin) => _innerStream.Seek(offset, origin);
        public override void SetLength(long value) => _innerStream.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => _innerStream.Write(buffer, offset, count);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _innerStream.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await _innerStream.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }
}
