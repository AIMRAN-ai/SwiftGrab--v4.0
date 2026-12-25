use reqwest::{header, Client, Proxy, Response, StatusCode};
use std::time::Duration;
use tracing::{debug, info, instrument, warn};

use crate::error::{EngineError, EngineResult};
use crate::ffi_types::{FileInfo, ProxyConfig};

/// Advanced HTTP client with HTTP/2 multiplexing, rustls TLS,
/// transparent gzip/brotli/zstd decompression, proxy support,
/// and optimized connection pooling for high-throughput segmented downloads.
pub struct HttpDownloadClient {
    client: Client,
    user_agent: String,
}

/// Configuration for building an `HttpDownloadClient`.
#[derive(Debug, Clone)]
pub struct HttpClientConfig {
    pub connect_timeout_secs: u64,
    pub read_timeout_secs: u64,
    pub pool_max_idle_per_host: usize,
    pub pool_idle_timeout_secs: u64,
    pub tcp_keepalive_secs: u64,
    pub user_agent: String,
    pub proxy: Option<ProxyConfig>,
    pub max_redirects: usize,
}

impl Default for HttpClientConfig {
    fn default() -> Self {
        Self {
            connect_timeout_secs: 30,
            read_timeout_secs: 300,
            pool_max_idle_per_host: 128,
            pool_idle_timeout_secs: 120,
            tcp_keepalive_secs: 30,
            user_agent: "SwiftGrab/4.0".to_string(),
            proxy: None,
            max_redirects: 10,
        }
    }
}

impl HttpDownloadClient {
    /// Creates a new HTTP client with basic parameters (legacy API compatibility).
    pub fn new(timeout_secs: u64, user_agent: &str) -> EngineResult<Self> {
        Self::with_config(HttpClientConfig {
            connect_timeout_secs: timeout_secs,
            read_timeout_secs: timeout_secs * 10,
            user_agent: user_agent.to_string(),
            ..Default::default()
        })
    }

    /// Creates a new HTTP client from a full configuration.
    #[instrument(skip_all, fields(user_agent = %config.user_agent))]
    pub fn with_config(config: HttpClientConfig) -> EngineResult<Self> {
        // Build a default header set that mimics a real browser so CDNs and
        // video hosts (YouTube, Twitch, etc.) don't reject the download agent.
        let mut default_headers = header::HeaderMap::new();
        default_headers.insert(
            header::ACCEPT,
            header::HeaderValue::from_static(
                "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8",
            ),
        );
        default_headers.insert(
            header::ACCEPT_LANGUAGE,
            header::HeaderValue::from_static("en-US,en;q=0.9"),
        );
        default_headers.insert(
            "sec-fetch-dest",
            header::HeaderValue::from_static("document"),
        );
        default_headers.insert(
            "sec-fetch-mode",
            header::HeaderValue::from_static("navigate"),
        );
        default_headers.insert(
            "sec-fetch-site",
            header::HeaderValue::from_static("none"),
        );

        let mut builder = Client::builder()
            // TLS — rustls with native root certificates (no OpenSSL dependency)
            .use_rustls_tls()
            // HTTP/2 — enable adaptive window and multiplexing
            .http2_adaptive_window(true)
            .http2_keep_alive_interval(Duration::from_secs(config.tcp_keepalive_secs))
            .http2_keep_alive_timeout(Duration::from_secs(20))
            // Timeouts
            .connect_timeout(Duration::from_secs(config.connect_timeout_secs))
            .read_timeout(Duration::from_secs(config.read_timeout_secs))
            // Connection pool
            .pool_max_idle_per_host(config.pool_max_idle_per_host)
            .pool_idle_timeout(Duration::from_secs(config.pool_idle_timeout_secs))
            // TCP tuning
            .tcp_keepalive(Duration::from_secs(config.tcp_keepalive_secs))
            .tcp_nodelay(true)
            // Headers
            .user_agent(&config.user_agent)
            .default_headers(default_headers)
            // Transparent decompression (gzip, brotli, zstd)
            .gzip(true)
            .brotli(true)
            .zstd(true)
            // Redirects — follow all including cross-origin (common for CDNs)
            .redirect(reqwest::redirect::Policy::limited(config.max_redirects));

        // Proxy configuration
        if let Some(ref proxy_cfg) = config.proxy {
            if proxy_cfg.enabled {
                let proxy_url = format!("{}:{}", proxy_cfg.address(), proxy_cfg.port);
                let proxy = match proxy_cfg.proxy_type {
                    0 => Proxy::http(&proxy_url)
                        .map_err(|e| EngineError::Proxy(format!("HTTP proxy: {e}")))?,
                    1 => Proxy::https(&proxy_url)
                        .map_err(|e| EngineError::Proxy(format!("HTTPS proxy: {e}")))?,
                    2 => Proxy::all(format!("socks5://{proxy_url}"))
                        .map_err(|e| EngineError::Proxy(format!("SOCKS5 proxy: {e}")))?,
                    _ => Proxy::all(&proxy_url)
                        .map_err(|e| EngineError::Proxy(format!("proxy: {e}")))?,
                };
                builder = builder.proxy(proxy);
                info!(proxy_url, "Proxy configured");
            }
        }

        let client = builder.build().map_err(EngineError::Http)?;

        info!("HTTP client initialized — HTTP/2, rustls TLS, gzip+brotli+zstd decompression");
        Ok(Self {
            client,
            user_agent: config.user_agent,
        })
    }

    /// Probes the server with a HEAD/GET request to retrieve file metadata
    /// and range support without downloading content.
    /// Falls back to a GET with Range: bytes=0-0 if HEAD is blocked.
    #[instrument(skip(self), fields(url = %url))]
    pub async fn probe_file(&self, url: &str) -> EngineResult<FileInfo> {
        debug!("Probing file metadata");

        // Some servers (especially YouTube CDN) reject HEAD — try HEAD first,
        // then fall back to a minimal GET range request.
        let response = match self.client.head(url).send().await {
            Ok(r) if r.status().is_success() || r.status() == reqwest::StatusCode::METHOD_NOT_ALLOWED => {
                if r.status() == reqwest::StatusCode::METHOD_NOT_ALLOWED {
                    // Fallback: GET first byte only
                    self.client
                        .get(url)
                        .header(header::RANGE, "bytes=0-0")
                        .send()
                        .await
                        .map_err(EngineError::Http)?
                } else {
                    r
                }
            }
            Ok(r) => r,
            Err(_) => {
                // HEAD failed entirely — try GET with Range
                self.client
                    .get(url)
                    .header(header::RANGE, "bytes=0-0")
                    .send()
                    .await
                    .map_err(EngineError::Http)?
            }
        };

        let status = response.status();
        // Accept 200 OK, 206 Partial Content (range probe fallback), and 204 No Content
        if !status.is_success() && status != reqwest::StatusCode::PARTIAL_CONTENT {
            return Err(EngineError::ServerStatus {
                url: url.to_string(),
                status: status.as_u16(),
            });
        }

        let headers = response.headers();

        let content_length = headers
            .get(header::CONTENT_LENGTH)
            .and_then(|v| v.to_str().ok())
            .and_then(|v| v.parse::<u64>().ok())
            .unwrap_or(0);

        let supports_ranges = status == reqwest::StatusCode::PARTIAL_CONTENT
            || headers
                .get(header::ACCEPT_RANGES)
                .and_then(|v| v.to_str().ok())
                .map(|v| v.contains("bytes"))
                .unwrap_or(false);

        let etag = headers
            .get(header::ETAG)
            .and_then(|v| v.to_str().ok())
            .unwrap_or("")
            .to_string();

        let last_modified = headers
            .get(header::LAST_MODIFIED)
            .and_then(|v| v.to_str().ok())
            .unwrap_or("")
            .to_string();

        let content_type = headers
            .get(header::CONTENT_TYPE)
            .and_then(|v| v.to_str().ok())
            .unwrap_or("")
            .to_string();

        // Detect HTTP/2 usage
        let is_http2 = response.version() == reqwest::Version::HTTP_2;

        info!(
            content_length,
            supports_ranges,
            is_http2,
            content_type = content_type.as_str(),
            "File probe complete"
        );

        Ok(FileInfo {
            content_length,
            supports_ranges,
            is_http2,
            etag: string_to_fixed_buffer(&etag),
            last_modified: string_to_fixed_buffer(&last_modified),
            content_type: string_to_fixed_buffer(&content_type),
        })
    }

    /// Downloads a byte range from the given URL for segmented downloading.
    /// Returns the raw response for streaming consumption.
    #[instrument(skip(self), fields(url = %url, range = %format!("{start}-{end}")))]
    pub async fn download_range(
        &self,
        url: &str,
        start: u64,
        end: u64,
    ) -> EngineResult<Response> {
        let range_header = format!("bytes={start}-{end}");

        let response = self
            .client
            .get(url)
            .header(header::RANGE, &range_header)
            .send()
            .await
            .map_err(EngineError::Http)?;

        let status = response.status();
        if status != StatusCode::PARTIAL_CONTENT && !status.is_success() {
            return Err(EngineError::ServerStatus {
                url: url.to_string(),
                status: status.as_u16(),
            });
        }

        debug!(status = %status, "Range response received");
        Ok(response)
    }

    /// Downloads the full file without range headers (single stream).
    #[instrument(skip(self), fields(url = %url))]
    pub async fn download_full(&self, url: &str) -> EngineResult<Response> {
        let response = self
            .client
            .get(url)
            .send()
            .await
            .map_err(EngineError::Http)?;

        let status = response.status();
        if !status.is_success() {
            return Err(EngineError::ServerStatus {
                url: url.to_string(),
                status: status.as_u16(),
            });
        }

        Ok(response)
    }

    /// Returns a reference to the inner reqwest Client.
    pub fn inner(&self) -> &Client {
        &self.client
    }

    /// Returns the configured user agent.
    pub fn user_agent(&self) -> &str {
        &self.user_agent
    }
}

/// Converts a Rust string into a fixed-size FFI byte buffer with null termination.
fn string_to_fixed_buffer<const N: usize>(s: &str) -> [u8; N] {
    let mut buf = [0u8; N];
    let bytes = s.as_bytes();
    let copy_len = bytes.len().min(N - 1); // leave room for null terminator
    buf[..copy_len].copy_from_slice(&bytes[..copy_len]);
    buf
}
