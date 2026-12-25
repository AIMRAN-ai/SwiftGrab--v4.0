using System.Net.Http;
using System.Net;

namespace SwiftGrab.Helpers
{
    /// <summary>
    /// Provides optimized, shared HttpClient instances configured for high-throughput downloads.
    /// Uses connection pooling, HTTP/2, and aggressive connection limits to maximize bandwidth.
    /// </summary>
    public static class HttpHelper
    {
        // Lazy rather than static readonly: reading AppSettings here touches
        // SettingsService, which touches App.AppDataDirectory. Initialising eagerly at
        // type load risks a static-constructor cycle depending on which type is touched
        // first. Lazy defers that resolution to first actual use.
        private static readonly Lazy<HttpClient> _sharedClient = new(CreateClient, LazyThreadSafetyMode.ExecutionAndPublication);

        /// <summary>
        /// Proxy settings for the shared client. Deliberately static state rather than a
        /// read of AppSettings here: coupling HttpHelper to SettingsService would drag the
        /// DI container into every HTTP call and make this helper untestable in isolation.
        /// SettingsService pushes values here when settings load or change.
        /// </summary>
        private static volatile IWebProxy? _proxyOverride;

        private static volatile bool _useSystemProxy = true;

        /// <summary>
        /// Applies proxy configuration to the shared client.
        /// </summary>
        /// <param name="useSystemProxy">When false, no proxy is used at all.</param>
        /// <param name="address">Host or IP. Ignored when <paramref name="useSystemProxy"/> is false.</param>
        /// <param name="port">Port. Ignored when <paramref name="useSystemProxy"/> is false.</param>
        public static void ConfigureProxy(bool useSystemProxy, string? address, int port)
        {
            _useSystemProxy = useSystemProxy;

            if (!useSystemProxy || string.IsNullOrWhiteSpace(address))
            {
                _proxyOverride = null;
                return;
            }

            try
            {
                _proxyOverride = new WebProxy($"http://{address.Trim()}:{port}")
                {
                    BypassProxyOnLocal = true
                };
            }
            catch (UriFormatException)
            {
                // A malformed proxy address must not take down HTTP for the whole app.
                _proxyOverride = null;
            }
        }

        /// <summary>
        /// Returns a shared HttpClient instance to avoid socket exhaustion.
        /// Configured for maximum download throughput with connection pooling.
        /// </summary>
        public static HttpClient SharedClient => _sharedClient.Value;

        /// <summary>
        /// Creates a new HttpClient. Use <see cref="SharedClient"/> for general use.
        /// Only call this when you need an isolated client with its own cookie jar.
        /// </summary>
        public static HttpClient CreateDefaultClient() => CreateClient();

        private static HttpClient CreateClient()
        {
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 10,
                UseCookies = true,

                // Connection pooling: keep connections alive and reuse aggressively
                PooledConnectionLifetime = TimeSpan.FromMinutes(10),
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),

                // Allow many concurrent connections per server (Chrome uses 6-16)
                MaxConnectionsPerServer = 16,

                // Faster connection establishment
                ConnectTimeout = TimeSpan.FromSeconds(15),

                // Enable TCP keep-alive to prevent idle connection drops
                KeepAlivePingPolicy = HttpKeepAlivePingPolicy.WithActiveRequests,
                KeepAlivePingDelay = TimeSpan.FromSeconds(30),
                KeepAlivePingTimeout = TimeSpan.FromSeconds(10),

                // Larger initial receive buffer for high-throughput transfers
                InitialHttp2StreamWindowSize = 4 * 1024 * 1024, // 4 MB

                // Enable HTTP/2 multiplexing for servers that support it
                EnableMultipleHttp2Connections = true
            };

            // AppSettings.UseSystemProxy / ProxyAddress / ProxyPort have existed since the
            // settings model was introduced but were never consulted, so users behind a
            // proxy could not download tools or reach any HTTP-based feature.
            // SocketsHttpHandler bypasses the system proxy by default, so this is explicit.
            handler.UseProxy = _useSystemProxy;
            handler.Proxy = _proxyOverride;

            var client = new HttpClient(handler)
            {
                // No global timeout — per-request timeouts are managed by callers
                Timeout = System.Threading.Timeout.InfiniteTimeSpan
            };

            client.DefaultRequestHeaders.UserAgent.ParseAdd("SwiftGrab/4.0");
            client.DefaultRequestHeaders.ConnectionClose = false;
            client.DefaultRequestHeaders.AcceptEncoding.ParseAdd("gzip, deflate, br");

            return client;
        }
    }
}
