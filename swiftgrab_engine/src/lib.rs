pub mod downloader;
pub mod error;
pub mod ffi_types;
pub mod network;
pub mod sparse_file_engine;

use downloader::{execute_download, Download};
use ffi_types::*;
use network::http_client::{HttpClientConfig, HttpDownloadClient};

use std::collections::HashMap;
use std::ffi::{CStr, CString};
use std::os::raw::c_char;
use std::path::PathBuf;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Arc, OnceLock};
use tracing::{debug, error, info, warn};

/// Global runtime for async operations.
fn runtime() -> &'static tokio::runtime::Runtime {
    static RT: OnceLock<tokio::runtime::Runtime> = OnceLock::new();
    RT.get_or_init(|| {
        tokio::runtime::Builder::new_multi_thread()
            .worker_threads(
                std::thread::available_parallelism()
                    .map(|n| n.get().min(16))
                    .unwrap_or(4),
            )
            .enable_all()
            .thread_name("swiftgrab-worker")
            .build()
            .expect("Failed to create Tokio runtime")
    })
}

/// Global shared HTTP client.
fn http_client() -> &'static Arc<HttpDownloadClient> {
    static CLIENT: OnceLock<Arc<HttpDownloadClient>> = OnceLock::new();
    CLIENT.get_or_init(|| {
        Arc::new(
                HttpDownloadClient::new(30, "SwiftGrab/4.0")
                    .expect("Failed to create HTTP client"),
            )
    })
}

/// Mutable client storage for reconfiguration via `swiftgrab_init_with_config`.
static CONFIGURED_CLIENT: OnceLock<parking_lot::Mutex<Option<Arc<HttpDownloadClient>>>> =
    OnceLock::new();

fn configured_client_store() -> &'static parking_lot::Mutex<Option<Arc<HttpDownloadClient>>> {
    CONFIGURED_CLIENT.get_or_init(|| parking_lot::Mutex::new(None))
}

/// Returns the active HTTP client (configured or default).
fn active_client() -> Arc<HttpDownloadClient> {
    if let Some(client) = configured_client_store().lock().as_ref() {
        Arc::clone(client)
    } else {
        http_client().clone()
    }
}

/// Handle counter for generating unique download IDs.
static NEXT_HANDLE: AtomicU64 = AtomicU64::new(1);

/// Active download registry.
fn downloads() -> &'static parking_lot::Mutex<HashMap<u64, Arc<Download>>> {
    static DOWNLOADS: OnceLock<parking_lot::Mutex<HashMap<u64, Arc<Download>>>> = OnceLock::new();
    DOWNLOADS.get_or_init(|| parking_lot::Mutex::new(HashMap::new()))
}

/// Global progress callback stored for reuse.
static PROGRESS_CB: OnceLock<parking_lot::Mutex<Option<ProgressCallback>>> = OnceLock::new();

fn progress_callback_store() -> &'static parking_lot::Mutex<Option<ProgressCallback>> {
    PROGRESS_CB.get_or_init(|| parking_lot::Mutex::new(None))
}

// ═══════════════════════════════════════════════════════════════
// FFI EXPORTS — Called from C# via P/Invoke
// ═══════════════════════════════════════════════════════════════

/// Initializes the engine with default settings. Must be called once before any other function.
/// Returns ResultCode::Ok on success.
#[no_mangle]
pub extern "C" fn swiftgrab_init() -> ResultCode {
    // Initialize tracing (structured logging)
    let _ = tracing_subscriber::fmt()
        .with_env_filter(
            tracing_subscriber::EnvFilter::try_from_default_env()
                .unwrap_or_else(|_| tracing_subscriber::EnvFilter::new("swiftgrab_engine=info")),
        )
        .with_target(true)
        .try_init();

    // Force-initialize the runtime and client
    let _ = runtime();
    let _ = http_client();

    info!(
        version = env!("CARGO_PKG_VERSION"),
        "SwiftGrab engine initialized"
    );
    ResultCode::Ok
}

/// Initializes the engine with custom configuration.
/// Allows setting worker threads, proxy, DNS cache TTL, and user agent.
#[no_mangle]
pub unsafe extern "C" fn swiftgrab_init_with_config(config: *const EngineConfig) -> ResultCode {
    // Initialize tracing
    let _ = tracing_subscriber::fmt()
        .with_env_filter(
            tracing_subscriber::EnvFilter::try_from_default_env()
                .unwrap_or_else(|_| tracing_subscriber::EnvFilter::new("swiftgrab_engine=info")),
        )
        .with_target(true)
        .try_init();

    let _ = runtime();

    if config.is_null() {
        let _ = http_client();
        info!("Engine initialized with default config");
        return ResultCode::Ok;
    }

    let cfg = &*config;
    let user_agent = cfg.user_agent_str().to_string();

    let client_config = HttpClientConfig {
        connect_timeout_secs: 30,
        read_timeout_secs: 300,
        user_agent: if user_agent.is_empty() {
            "SwiftGrab/4.0".to_string()
        } else {
            user_agent
        },
        proxy: if cfg.proxy.enabled {
            Some(cfg.proxy.clone())
        } else {
            None
        },
        ..Default::default()
    };

    match HttpDownloadClient::with_config(client_config) {
        Ok(client) => {
            *configured_client_store().lock() = Some(Arc::new(client));
            info!(
                version = env!("CARGO_PKG_VERSION"),
                "Engine initialized with custom config"
            );
            ResultCode::Ok
        }
        Err(e) => {
            error!("Failed to create configured HTTP client: {e}");
            // Fall back to default client
            let _ = http_client();
            ResultCode::Ok
        }
    }
}

/// Shuts down the engine and cancels all active downloads.
#[no_mangle]
pub extern "C" fn swiftgrab_shutdown() {
    info!("Engine shutting down");
    let mut map = downloads().lock();
    for (_, dl) in map.iter() {
        dl.cancel_flag.store(true, Ordering::Relaxed);
    }
    map.clear();
}

/// Registers a global progress callback that receives progress updates for all downloads.
#[no_mangle]
pub extern "C" fn swiftgrab_set_progress_callback(callback: ProgressCallback) {
    *progress_callback_store().lock() = Some(callback);
    debug!("Progress callback registered");
}

/// Probes a URL to get file info (size, range support, HTTP/2, ETag, Content-Type)
/// without starting a download.
#[no_mangle]
pub unsafe extern "C" fn swiftgrab_check_capabilities(
    url: *const c_char,
    out_info: *mut FileInfo,
) -> ResultCode {
    if url.is_null() || out_info.is_null() {
        return ResultCode::InvalidUrl;
    }

    let url_str = match CStr::from_ptr(url).to_str() {
        Ok(s) => s.to_string(),
        Err(_) => return ResultCode::InvalidUrl,
    };

    let client = active_client();

    let result = runtime().block_on(async { client.probe_file(&url_str).await });

    match result {
        Ok(info) => {
            *out_info = info;
            ResultCode::Ok
        }
        Err(e) => {
            warn!("Capability check failed for {url_str}: {e}");
            e.to_result_code()
        }
    }
}

/// Starts a new download. Returns a handle (>0) on success, 0 on failure.
#[no_mangle]
pub unsafe extern "C" fn swiftgrab_start_download(
    url: *const c_char,
    file_path: *const c_char,
    config: *const DownloadConfig,
) -> u64 {
    if url.is_null() || file_path.is_null() || config.is_null() {
        return 0;
    }

    let url_str = match CStr::from_ptr(url).to_str() {
        Ok(s) => s.to_string(),
        Err(_) => return 0,
    };

    let path_str = match CStr::from_ptr(file_path).to_str() {
        Ok(s) => s.to_string(),
        Err(_) => return 0,
    };

    let cfg = (*config).clone();
    let handle = NEXT_HANDLE.fetch_add(1, Ordering::Relaxed);

    let download = Arc::new(Download::new(
        handle,
        url_str.clone(),
        PathBuf::from(&path_str),
        cfg,
    ));

    // Register in active downloads
    downloads().lock().insert(handle, Arc::clone(&download));

    // Get progress callback
    let progress_cb = *progress_callback_store().lock();

    let client = active_client();

    info!(handle, url = url_str.as_str(), path = path_str.as_str(), "Download started");

    // Spawn the download on the runtime
    let dl = Arc::clone(&download);
    runtime().spawn(async move {
        let result = execute_download(dl.clone(), client, progress_cb).await;

        // Remove from active downloads when done
        downloads().lock().remove(&handle);

        debug!(handle, result = ?result, "Download task completed");
        result
    });

    handle
}

/// Pauses an active download.
#[no_mangle]
pub extern "C" fn swiftgrab_pause_download(handle: u64) -> ResultCode {
    let map = downloads().lock();
    if let Some(dl) = map.get(&handle) {
        dl.cancel_flag.store(true, Ordering::Relaxed);
        dl.status
            .store(DownloadStatus::Paused as u8, Ordering::Relaxed);
        info!(handle, "Download paused");
        return ResultCode::Ok;
    }
    ResultCode::NotFound
}

/// Resumes a paused download by restarting it.
#[no_mangle]
pub unsafe extern "C" fn swiftgrab_resume_download(
    url: *const c_char,
    file_path: *const c_char,
    config: *const DownloadConfig,
    _already_downloaded: u64,
) -> u64 {
    swiftgrab_start_download(url, file_path, config)
}

/// Cancels an active download.
#[no_mangle]
pub extern "C" fn swiftgrab_cancel_download(handle: u64) -> ResultCode {
    let map = downloads().lock();
    if let Some(dl) = map.get(&handle) {
        dl.cancel_flag.store(true, Ordering::Relaxed);
        dl.status
            .store(DownloadStatus::Canceled as u8, Ordering::Relaxed);
        info!(handle, "Download canceled");
        return ResultCode::Ok;
    }
    ResultCode::NotFound
}

/// Gets the current progress of a download.
#[no_mangle]
pub unsafe extern "C" fn swiftgrab_get_progress(
    handle: u64,
    out_progress: *mut DownloadProgress,
) -> ResultCode {
    if out_progress.is_null() {
        return ResultCode::InvalidUrl;
    }

    let map = downloads().lock();
    if let Some(dl) = map.get(&handle) {
        *out_progress = dl.get_progress();
        return ResultCode::Ok;
    }
    ResultCode::NotFound
}

/// Verifies the integrity of a downloaded file using BLAKE3.
/// The expected_hash must be a null-terminated hex string.
#[no_mangle]
pub unsafe extern "C" fn swiftgrab_verify_checksum(
    file_path: *const c_char,
    algorithm: u8,
    expected_hash: *const c_char,
    out_result: *mut ChecksumResult,
) -> ResultCode {
    if file_path.is_null() || out_result.is_null() {
        return ResultCode::InvalidPath;
    }

    let path_str = match CStr::from_ptr(file_path).to_str() {
        Ok(s) => s.to_string(),
        Err(_) => return ResultCode::InvalidPath,
    };

    let expected = if expected_hash.is_null() {
        String::new()
    } else {
        CStr::from_ptr(expected_hash)
            .to_str()
            .unwrap_or("")
            .to_string()
    };

    let algo = ChecksumAlgorithm::from_u8(algorithm);
    let path = PathBuf::from(&path_str);

    let result = runtime().block_on(async {
        downloader::checksum::verify_file(&path, algo, &expected).await
    });

    match result {
        Ok(check_result) => {
            *out_result = ChecksumResult {
                verified: check_result.verified,
                computed_hash: check_result.computed_hash,
            };
            if check_result.verified {
                ResultCode::Ok
            } else {
                ResultCode::ChecksumFailed
            }
        }
        Err(e) => {
            warn!("Checksum verification error: {e}");
            e.to_result_code()
        }
    }
}

/// Computes the BLAKE3 hash of a file and returns it as a hex string.
/// The out_hash buffer must be at least 65 bytes (64 hex chars + null).
#[no_mangle]
pub unsafe extern "C" fn swiftgrab_compute_hash(
    file_path: *const c_char,
    out_hash: *mut [u8; 65],
) -> ResultCode {
    if file_path.is_null() || out_hash.is_null() {
        return ResultCode::InvalidPath;
    }

    let path_str = match CStr::from_ptr(file_path).to_str() {
        Ok(s) => s.to_string(),
        Err(_) => return ResultCode::InvalidPath,
    };

    let path = PathBuf::from(&path_str);
    let result = runtime().block_on(async { downloader::checksum::compute_blake3(&path).await });

    match result {
        Ok(hash) => {
            let hash_bytes = hash.as_bytes();
            let buf = &mut *out_hash;
            let copy_len = hash_bytes.len().min(64);
            buf[..copy_len].copy_from_slice(&hash_bytes[..copy_len]);
            buf[copy_len] = 0; // null terminate
            ResultCode::Ok
        }
        Err(e) => {
            warn!("Hash computation error: {e}");
            e.to_result_code()
        }
    }
}

/// Returns the number of currently active downloads.
#[no_mangle]
pub extern "C" fn swiftgrab_active_download_count() -> u32 {
    downloads().lock().len() as u32
}

/// Returns the version string of the engine.
/// The returned pointer is valid for the lifetime of the process.
#[no_mangle]
pub extern "C" fn swiftgrab_version() -> *const c_char {
    static VERSION: OnceLock<CString> = OnceLock::new();
    let version = VERSION.get_or_init(|| {
        CString::new(env!("CARGO_PKG_VERSION")).unwrap()
    });
    version.as_ptr()
}

/// Frees a C string previously allocated by the engine.
/// Calling with null is a safe no-op.
#[no_mangle]
pub unsafe extern "C" fn swiftgrab_free_string(ptr: *mut c_char) {
    if !ptr.is_null() {
        let _ = CString::from_raw(ptr);
    }
}
