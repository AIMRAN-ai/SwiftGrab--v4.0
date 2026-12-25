using System;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Helpers
{
    /// <summary>
    /// Provides retry logic with exponential backoff for transient failures.
    /// Integrates with <see cref="Services.DownloadHealthMonitor"/> for AI-powered
    /// recovery decisions and circuit-breaking on repeated failures.
    /// </summary>
    public static class RetryPolicy
    {
        /// <summary>
        /// Maximum total retry duration — prevents indefinite retry loops.
        /// </summary>
        private static readonly TimeSpan MaxTotalRetryDuration = TimeSpan.FromMinutes(10);

        /// <summary>
        /// Executes an async operation with exponential backoff retry on transient failures.
        /// </summary>
        /// <param name="operation">The async operation to execute.</param>
        /// <param name="maxRetries">Maximum number of retry attempts (default from settings).</param>
        /// <param name="baseDelaySeconds">Base delay between retries in seconds.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <param name="onRetry">Optional callback invoked before each retry with (exception, retryCount, delay).</param>
        public static async Task ExecuteAsync(
            Func<CancellationToken, Task> operation,
            int maxRetries = 3,
            int baseDelaySeconds = 2,
            CancellationToken cancellationToken = default,
            Action<Exception, int, TimeSpan>? onRetry = null)
        {
            int attempt = 0;
            var totalStopwatch = Stopwatch.StartNew();

            while (true)
            {
                try
                {
                    await operation(cancellationToken).ConfigureAwait(false);
                    return;
                }
                catch (Exception ex) when (
                    IsTransient(ex)
                    && attempt < maxRetries
                    && totalStopwatch.Elapsed < MaxTotalRetryDuration
                    && !cancellationToken.IsCancellationRequested)
                {
                    attempt++;
                    var delay = CalculateDelay(attempt, baseDelaySeconds);
                    onRetry?.Invoke(ex, attempt, delay);
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Executes an async operation with exponential backoff retry, returning a result.
        /// </summary>
        public static async Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> operation,
            int maxRetries = 3,
            int baseDelaySeconds = 2,
            CancellationToken cancellationToken = default,
            Action<Exception, int, TimeSpan>? onRetry = null)
        {
            int attempt = 0;
            var totalStopwatch = Stopwatch.StartNew();

            while (true)
            {
                try
                {
                    return await operation(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (
                    IsTransient(ex)
                    && attempt < maxRetries
                    && totalStopwatch.Elapsed < MaxTotalRetryDuration
                    && !cancellationToken.IsCancellationRequested)
                {
                    attempt++;
                    var delay = CalculateDelay(attempt, baseDelaySeconds);
                    onRetry?.Invoke(ex, attempt, delay);
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Determines whether an exception represents a transient failure that can be retried.
        /// Covers network errors, server errors, stall detection, connection resets,
        /// and DNS resolution failures.
        /// </summary>
        public static bool IsTransient(Exception ex)
        {
            return ex switch
            {
                HttpRequestException httpEx =>
                    httpEx.StatusCode is null // Network-level failure (DNS, connection refused)
                    || (int?)httpEx.StatusCode >= 500 // Server errors (500, 502, 503, 504)
                    || httpEx.StatusCode == System.Net.HttpStatusCode.RequestTimeout     // 408
                    || httpEx.StatusCode == System.Net.HttpStatusCode.TooManyRequests    // 429
                    || httpEx.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable // 503
                    || httpEx.StatusCode == (System.Net.HttpStatusCode)522               // Cloudflare connection timeout
                    || httpEx.StatusCode == (System.Net.HttpStatusCode)524,              // Cloudflare timeout

                TaskCanceledException { InnerException: TimeoutException } => true, // HTTP timeout

                // Stall detection from SegmentDownloader
                System.IO.IOException ioEx when ioEx.Message.Contains("stalled", StringComparison.OrdinalIgnoreCase) => true,
                // Transport-level errors
                System.IO.IOException ioEx when ioEx.Message.Contains("transport", StringComparison.OrdinalIgnoreCase) => true,
                // Connection reset / broken pipe
                System.IO.IOException ioEx when ioEx.Message.Contains("connection", StringComparison.OrdinalIgnoreCase) => true,
                // Premature stream end
                System.IO.IOException ioEx when ioEx.Message.Contains("unexpected end", StringComparison.OrdinalIgnoreCase) => true,
                System.IO.IOException ioEx when ioEx.Message.Contains("truncated", StringComparison.OrdinalIgnoreCase) => true,

                System.Net.Sockets.SocketException => true,

                // Aggregate exceptions — check if any inner exception is transient
                AggregateException aggEx => aggEx.InnerExceptions.Count > 0
                    && aggEx.InnerExceptions[0] is not null
                    && IsTransient(aggEx.InnerExceptions[0]),

                _ => false
            };
        }

        /// <summary>
        /// Calculates delay with exponential backoff and jitter.
        /// </summary>
        private static TimeSpan CalculateDelay(int attempt, int baseDelaySeconds)
        {
            // Exponential backoff: 2s, 4s, 8s, 16s... capped at 60s
            var exponentialDelay = Math.Min(baseDelaySeconds * Math.Pow(2, attempt - 1), 60);

            // Add jitter (±25%) to prevent thundering herd
            var jitter = Random.Shared.NextDouble() * 0.5 + 0.75; // 0.75 to 1.25
            var totalSeconds = exponentialDelay * jitter;

            return TimeSpan.FromSeconds(totalSeconds);
        }
    }
}
