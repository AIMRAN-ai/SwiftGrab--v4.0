using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Probes HTTP server capabilities such as range-request support.
    /// Uses the shared HttpClient to avoid socket exhaustion.
    /// </summary>
    public static class HttpCapabilityService
    {
        /// <summary>
        /// Checks whether the server for <paramref name="url"/> supports HTTP Range requests.
        /// </summary>
        public static async Task<bool> SupportsRangesAsync(string url, CancellationToken cancellationToken = default)
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await Helpers.HttpHelper.SharedClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            return response.Headers.AcceptRanges.Contains("bytes");
        }
    }
}
