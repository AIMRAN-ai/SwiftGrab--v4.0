using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Services
{
    public interface IFFmpegService
    {
        bool IsAvailable { get; }
        Task<string?> GetVersionAsync();
        Task ExecuteAsync(string arguments, CancellationToken cancellationToken = default);
    }
}
