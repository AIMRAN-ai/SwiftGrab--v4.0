using System;
using System.Diagnostics;
using System.Threading.Tasks;
using SwiftGrab.Services;
using Xunit;

namespace SwiftGrab.Tests
{
    public class ProcessRunnerTests
    {
        [Fact]
        public async Task RunAsync_ProcessExceedsTimeout_ThrowsTimeoutExceptionPromptly()
        {
            // Spawns a process that sleeps far longer (30s) than the configured timeout (2s).
            // If the timeout mechanism works, this should throw TimeoutException in ~2s.
            // If broken, it will either hang for the full 30s or never throw at all.
            var startInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 30\""
            };

            var sw = Stopwatch.StartNew();

            await Assert.ThrowsAsync<TimeoutException>(async () =>
            {
                await ProcessRunner.Default.RunAsync(startInfo, timeoutSeconds: 2);
            });

            sw.Stop();

            // Must complete well before the process's natural 30s runtime.
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10),
                $"Expected timeout to fire around 2s, but took {sw.Elapsed.TotalSeconds:F1}s");
        }
    }
}
