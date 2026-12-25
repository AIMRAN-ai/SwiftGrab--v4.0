use std::ffi::c_char;

/// FFI-safe download status matching C# DownloadStatus enum.
#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum DownloadStatus {
    Pending = 0,
    Downloading = 1,
    Paused = 2,
    Completed = 3,
    Failed = 4,
    Canceled = 5,
}

/// FFI-safe checksum algorithm selection.
#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ChecksumAlgorithm {
    /// No checksum verification.
    None = 0,
    /// BLAKE3 — parallel, SIMD-accelerated.
    Blake3 = 1,
}

impl ChecksumAlgorithm {
    pub fn from_u8(val: u8) -> Self {
        match val {
            1 => Self::Blake3,
            _ => Self::None,
        }
    }
}

/// FFI-safe proxy type.
#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ProxyType {
    Http = 0,
    Https = 1,
    Socks5 = 2,
}

/// FFI-safe proxy configuration passed from C#.
#[repr(C)]
#[derive(Debug, Clone)]
pub struct ProxyConfig {
    /// Whether proxy is enabled.
    pub enabled: bool,
    /// Proxy type (0=HTTP, 1=HTTPS, 2=SOCKS5).
    pub proxy_type: u8,
    /// Proxy address as null-terminated UTF-8 (up to 255 chars).
    pub address_buf: [u8; 256],
    /// Proxy port.
    pub port: u16,
}

impl ProxyConfig {
    /// Extracts the address string from the fixed buffer.
    pub fn address(&self) -> &str {
        let end = self
            .address_buf
            .iter()
            .position(|&b| b == 0)
            .unwrap_or(self.address_buf.len());
        std::str::from_utf8(&self.address_buf[..end]).unwrap_or("")
    }
}

impl Default for ProxyConfig {
    fn default() -> Self {
        Self {
            enabled: false,
            proxy_type: 0,
            address_buf: [0u8; 256],
            port: 8080,
        }
    }
}

/// FFI-safe download configuration passed from C#.
#[repr(C)]
#[derive(Debug, Clone)]
pub struct DownloadConfig {
    /// Number of parallel segments (1–64).
    pub segment_count: u32,
    /// Speed limit in KB/s (0 = unlimited).
    pub speed_limit_kbps: u32,
    /// Connection timeout in seconds.
    pub connection_timeout_secs: u32,
    /// Maximum retry attempts per segment.
    pub max_retries: u32,
    /// Base delay between retries in seconds.
    pub retry_delay_secs: u32,
    /// Whether to overwrite existing files.
    pub overwrite_existing: bool,
    /// Checksum algorithm (0=None, 1=Blake3).
    pub checksum_algorithm: u8,
    /// Expected hash as null-terminated hex string (up to 128 chars).
    pub expected_hash: [u8; 129],
    /// Whether to use sparse files for zero-copy segment merge (Windows NTFS only).
    pub use_sparse_files: bool,
}

impl DownloadConfig {
    /// Extracts the expected hash string from the fixed buffer.
    pub fn expected_hash_str(&self) -> &str {
        let end = self
            .expected_hash
            .iter()
            .position(|&b| b == 0)
            .unwrap_or(self.expected_hash.len());
        std::str::from_utf8(&self.expected_hash[..end]).unwrap_or("")
    }
}

impl Default for DownloadConfig {
    fn default() -> Self {
        Self {
            segment_count: 8,
            speed_limit_kbps: 0,
            connection_timeout_secs: 30,
            max_retries: 3,
            retry_delay_secs: 5,
            overwrite_existing: false,
            checksum_algorithm: 0,
            expected_hash: [0u8; 129],
            use_sparse_files: false,
        }
    }
}

/// FFI-safe progress report sent to C# via callback.
#[repr(C)]
#[derive(Debug, Clone)]
pub struct DownloadProgress {
    /// Unique download handle.
    pub handle: u64,
    /// Current download status.
    pub status: DownloadStatus,
    /// Total bytes downloaded so far.
    pub downloaded_bytes: u64,
    /// Total file size (0 if unknown).
    pub total_bytes: u64,
    /// Current speed in bytes per second.
    pub speed_bytes_per_sec: u64,
    /// Number of active segments.
    pub active_segments: u32,
    /// Whether the server supports resume/range requests.
    pub supports_resume: bool,
}

/// FFI-safe file info returned from server probe — extended with HTTP/2,
/// ETag, Last-Modified, and Content-Type for cache validation and resume.
#[repr(C)]
#[derive(Debug, Clone)]
pub struct FileInfo {
    /// Content length from server (0 if unknown).
    pub content_length: u64,
    /// Whether the server supports range requests.
    pub supports_ranges: bool,
    /// Whether the connection uses HTTP/2.
    pub is_http2: bool,
    /// ETag header for cache validation (up to 255 chars + null).
    pub etag: [u8; 256],
    /// Last-Modified header value (up to 63 chars + null).
    pub last_modified: [u8; 64],
    /// Content-Type header value (up to 127 chars + null).
    pub content_type: [u8; 128],
}

impl Default for FileInfo {
    fn default() -> Self {
        Self {
            content_length: 0,
            supports_ranges: false,
            is_http2: false,
            etag: [0u8; 256],
            last_modified: [0u8; 64],
            content_type: [0u8; 128],
        }
    }
}

impl FileInfo {
    /// Extracts the ETag string from the fixed buffer.
    pub fn etag_str(&self) -> &str {
        extract_str(&self.etag)
    }

    /// Extracts the Last-Modified string from the fixed buffer.
    pub fn last_modified_str(&self) -> &str {
        extract_str(&self.last_modified)
    }

    /// Extracts the Content-Type string from the fixed buffer.
    pub fn content_type_str(&self) -> &str {
        extract_str(&self.content_type)
    }
}

/// FFI-safe result code for operations.
#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ResultCode {
    Ok = 0,
    InvalidUrl = 1,
    InvalidPath = 2,
    NetworkError = 3,
    DiskError = 4,
    Canceled = 5,
    AlreadyExists = 6,
    NotFound = 7,
    InternalError = 8,
    ChecksumFailed = 9,
    Paused = 10,
    InsufficientDiskSpace = 11,
}

/// FFI-safe engine configuration for global settings.
#[repr(C)]
#[derive(Debug, Clone)]
pub struct EngineConfig {
    /// Number of Tokio worker threads (0 = auto-detect based on CPU cores).
    pub worker_threads: u32,
    /// DNS cache TTL in seconds.
    pub dns_cache_ttl_secs: u32,
    /// User agent string (up to 127 chars + null).
    pub user_agent: [u8; 128],
    /// Proxy configuration.
    pub proxy: ProxyConfig,
}

impl Default for EngineConfig {
    fn default() -> Self {
        let mut user_agent = [0u8; 128];
        let ua = b"SwiftGrab/4.0";
        user_agent[..ua.len()].copy_from_slice(ua);

        Self {
            worker_threads: 0,
            dns_cache_ttl_secs: 300,
            user_agent,
            proxy: ProxyConfig::default(),
        }
    }
}

impl EngineConfig {
    /// Extracts the user agent string from the fixed buffer.
    pub fn user_agent_str(&self) -> &str {
        extract_str(&self.user_agent)
    }
}

/// FFI-safe checksum verification result.
#[repr(C)]
#[derive(Debug, Clone)]
pub struct ChecksumResult {
    /// Whether the checksum matched.
    pub verified: bool,
    /// The computed hash as hex string (up to 64 chars + null).
    pub computed_hash: [u8; 65],
}

impl Default for ChecksumResult {
    fn default() -> Self {
        Self {
            verified: false,
            computed_hash: [0u8; 65],
        }
    }
}

/// Callback function pointer type for progress reporting.
/// C# passes a managed delegate marshaled as a function pointer.
pub type ProgressCallback = extern "C" fn(progress: *const DownloadProgress);

/// Callback function pointer type for status/error messages.
/// The message is a null-terminated UTF-8 string.
pub type StatusCallback = extern "C" fn(handle: u64, message: *const c_char);

/// Callback function pointer type for log messages from the engine.
pub type LogCallback = extern "C" fn(level: u8, message: *const c_char);

/// Helper to extract a string from a null-terminated fixed buffer.
fn extract_str(buf: &[u8]) -> &str {
    let end = buf.iter().position(|&b| b == 0).unwrap_or(buf.len());
    std::str::from_utf8(&buf[..end]).unwrap_or("")
}
