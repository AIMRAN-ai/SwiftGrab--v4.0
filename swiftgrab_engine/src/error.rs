use std::ffi::c_char;
use thiserror::Error;

use crate::ffi_types::ResultCode;

/// Top-level engine error covering every failure mode.
#[derive(Debug, Error)]
pub enum EngineError {
    // ── Network ──────────────────────────────────────────
    #[error("HTTP request failed: {0}")]
    Http(#[from] reqwest::Error),

    #[error("DNS resolution failed for {host}: {source}")]
    Dns {
        host: String,
        #[source]
        source: Box<dyn std::error::Error + Send + Sync>,
    },

    #[error("Server returned status {status} for {url}")]
    ServerStatus { url: String, status: u16 },

    #[error("Server does not support range requests")]
    RangesNotSupported,

    #[error("Connection timed out after {timeout_secs}s")]
    ConnectionTimeout { timeout_secs: u64 },

    #[error("Proxy connection failed: {0}")]
    Proxy(String),

    // ── Disk / I/O ──────────────────────────────────────
    #[error("I/O error: {0}")]
    Io(#[from] std::io::Error),

    #[error("Memory-map failed for {path}: {source}")]
    Mmap {
        path: String,
        #[source]
        source: std::io::Error,
    },

    #[error("Insufficient disk space: need {required} bytes, have {available} bytes")]
    InsufficientDiskSpace { required: u64, available: u64 },

    // ── Integrity ────────────────────────────────────────
    #[error("Checksum mismatch: expected {expected}, got {actual}")]
    ChecksumMismatch { expected: String, actual: String },

    // ── Lifecycle ────────────────────────────────────────
    #[error("Download was canceled")]
    Canceled,

    #[error("Download was paused")]
    Paused,

    #[error("Download handle {0} not found")]
    HandleNotFound(u64),

    // ── Configuration ────────────────────────────────────
    #[error("Invalid URL: {0}")]
    InvalidUrl(String),

    #[error("Invalid file path: {0}")]
    InvalidPath(String),

    #[error("Invalid configuration: {0}")]
    InvalidConfig(String),

    // ── Internal ─────────────────────────────────────────
    #[error("Internal engine error: {0}")]
    Internal(String),

    #[error("Lock poisoned: {0}")]
    LockPoisoned(String),

    #[error("All retry attempts exhausted after {attempts} tries for segment {segment_index}")]
    RetriesExhausted {
        segment_index: u32,
        attempts: u32,
    },
}

impl EngineError {
    /// Maps this error to the FFI-safe `ResultCode` for C# consumption.
    pub fn to_result_code(&self) -> ResultCode {
        match self {
            Self::InvalidUrl(_) => ResultCode::InvalidUrl,
            Self::InvalidPath(_) | Self::InvalidConfig(_) => ResultCode::InvalidPath,
            Self::Http(_)
            | Self::Dns { .. }
            | Self::ServerStatus { .. }
            | Self::RangesNotSupported
            | Self::ConnectionTimeout { .. }
            | Self::Proxy(_)
            | Self::RetriesExhausted { .. } => ResultCode::NetworkError,
            Self::Io(_) | Self::Mmap { .. } | Self::InsufficientDiskSpace { .. } => {
                ResultCode::DiskError
            }
            Self::ChecksumMismatch { .. } => ResultCode::ChecksumFailed,
            Self::Canceled => ResultCode::Canceled,
            Self::Paused => ResultCode::Paused,
            Self::HandleNotFound(_) => ResultCode::NotFound,
            Self::Internal(_) | Self::LockPoisoned(_) => ResultCode::InternalError,
        }
    }

    /// Converts the error message into a heap-allocated C string.
    /// Caller is responsible for freeing via `swiftgrab_free_string`.
    pub fn to_c_string(&self) -> *mut c_char {
        let msg = self.to_string();
        match std::ffi::CString::new(msg) {
            Ok(cs) => cs.into_raw(),
            Err(_) => std::ptr::null_mut(),
        }
    }
}

/// Convenience type alias for engine results.
pub type EngineResult<T> = Result<T, EngineError>;
