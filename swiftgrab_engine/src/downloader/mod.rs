pub mod bandwidth;
pub mod checksum;
pub mod connection_pool;
pub mod disk_writer;
pub mod segment_manager;

use bandwidth::BandwidthShaper;
use connection_pool::ConnectionPool;
use disk_writer::MmapWriter;
use segment_manager::{create_segments, Segment};

use crate::error::{EngineError, EngineResult};
use crate::ffi_types::{
    ChecksumAlgorithm, DownloadConfig, DownloadProgress, DownloadStatus, FileInfo, ProgressCallback,
    ResultCode,
};
use crate::network::http_client::HttpDownloadClient;
use crate::sparse_file_engine::{preallocate_sparse_file, SparseFileWriter};

use futures::StreamExt;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicU64, AtomicU8, Ordering};
use std::sync::Arc;
use std::time::{Duration, Instant};
use tokio::sync::Notify;
use tracing::{debug, error, info, instrument, warn};

/// Interval for progress reporting (100ms).
const PROGRESS_INTERVAL_MS: u64 = 100;

// ═══════════════════════════════════════════════════════════════════════════
// Writer Abstraction — supports both memory-mapped and sparse-file backends
// ═══════════════════════════════════════════════════════════════════════════

/// Unified writer interface for segment downloads.
/// 
/// Allows segments to write data without caring whether the backend
/// is a memory-mapped file or a sparse pre-allocated file.
enum FileWriter {
    Mmap(Arc<MmapWriter>),
    Sparse(Arc<SparseFileWriter>),
}

impl FileWriter {
    /// Writes data at the specified file offset.
    fn write_at(&self, offset: u64, data: &[u8]) -> EngineResult<()> {
        match self {
            FileWriter::Mmap(writer) => writer.write_at(offset, data),
            FileWriter::Sparse(writer) => writer.write_at(offset, data),
        }
    }

    /// Flushes all pending writes to disk.
    fn flush_async(&self) -> EngineResult<()> {
        match self {
            FileWriter::Mmap(writer) => writer.flush(),
            FileWriter::Sparse(_) => Ok(()), // Sparse writer async flush (no-op for now)
        }
    }

    /// Synchronous flush to ensure data is on disk.
    fn flush_sync(&self) -> EngineResult<()> {
        match self {
            FileWriter::Mmap(writer) => writer.flush_sync(),
            FileWriter::Sparse(writer) => writer.flush(),
        }
    }

    /// Returns true if this writer is sparse-file backed.
    fn is_sparse(&self) -> bool {
        matches!(self, FileWriter::Sparse(_))
    }
}

/// Represents an active download with all its state.
pub struct Download {
    pub handle: u64,
    pub url: String,
    pub file_path: PathBuf,
    pub config: DownloadConfig,
    pub file_info: FileInfo,
    pub segments: Vec<Arc<Segment>>,
    pub total_downloaded: Arc<AtomicU64>,
    pub speed_bytes_per_sec: Arc<AtomicU64>,
    pub status: Arc<AtomicU8>,
    pub cancel_flag: Arc<AtomicBool>,
    pub pause_notify: Arc<Notify>,
    /// Error message for the last failure (if any).
    pub last_error: parking_lot::Mutex<Option<String>>,
}

impl Download {
    pub fn new(handle: u64, url: String, file_path: PathBuf, config: DownloadConfig) -> Self {
        Self {
            handle,
            url,
            file_path,
            config,
            file_info: FileInfo::default(),
            segments: Vec::new(),
            total_downloaded: Arc::new(AtomicU64::new(0)),
            speed_bytes_per_sec: Arc::new(AtomicU64::new(0)),
            status: Arc::new(AtomicU8::new(DownloadStatus::Pending as u8)),
            cancel_flag: Arc::new(AtomicBool::new(false)),
            pause_notify: Arc::new(Notify::new()),
            last_error: parking_lot::Mutex::new(None),
        }
    }

    pub fn get_status(&self) -> DownloadStatus {
        match self.status.load(Ordering::Relaxed) {
            0 => DownloadStatus::Pending,
            1 => DownloadStatus::Downloading,
            2 => DownloadStatus::Paused,
            3 => DownloadStatus::Completed,
            4 => DownloadStatus::Failed,
            5 => DownloadStatus::Canceled,
            _ => DownloadStatus::Failed,
        }
    }

    fn set_status(&self, status: DownloadStatus) {
        self.status.store(status as u8, Ordering::Relaxed);
    }

    fn set_error(&self, err: &EngineError) {
        *self.last_error.lock() = Some(err.to_string());
    }

    pub fn get_progress(&self) -> DownloadProgress {
        DownloadProgress {
            handle: self.handle,
            status: self.get_status(),
            downloaded_bytes: self.total_downloaded.load(Ordering::Relaxed),
            total_bytes: self.file_info.content_length,
            speed_bytes_per_sec: self.speed_bytes_per_sec.load(Ordering::Relaxed),
            active_segments: self
                .segments
                .iter()
                .filter(|s| !s.is_completed())
                .count() as u32,
            supports_resume: self.file_info.supports_ranges,
        }
    }
}

/// Runs the full advanced download pipeline:
/// probe → allocate → segment → download (parallel) → verify → complete.
#[instrument(skip_all, fields(handle = download.handle, url = %download.url))]
pub async fn execute_download(
    download: Arc<Download>,
    client: Arc<HttpDownloadClient>,
    progress_cb: Option<ProgressCallback>,
) -> ResultCode {
    info!("Download pipeline starting");

    // Phase 1: Probe server for file metadata
    let file_info = match client.probe_file(&download.url).await {
        Ok(info) => {
            info!(
                content_length = info.content_length,
                supports_ranges = info.supports_ranges,
                is_http2 = info.is_http2,
                "Server probed successfully"
            );
            info
        }
        Err(e) => {
            error!("Server probe failed: {e}");
            download.set_error(&e);
            download.set_status(DownloadStatus::Failed);
            return e.to_result_code();
        }
    };

    // Store file info (interior mutability workaround for Arc<Download>)
    unsafe {
        let dl = Arc::as_ptr(&download) as *mut Download;
        (*dl).file_info = file_info.clone();
    }

    let total_bytes = file_info.content_length;

    // Phase 2: Pre-allocate file on disk (sparse-file or traditional)
    if total_bytes > 0 {
        let prealloc_result = if download.config.use_sparse_files {
            debug!("Using sparse-file pre-allocation for zero-copy segment writes");
            preallocate_sparse_file(&download.file_path, total_bytes).await
        } else {
            debug!("Using traditional mmap pre-allocation");
            disk_writer::preallocate_file(&download.file_path, total_bytes).await
        };

        if let Err(e) = prealloc_result {
            error!("File pre-allocation failed: {e}");
            download.set_error(&e);
            download.set_status(DownloadStatus::Failed);
            return e.to_result_code();
        }
    }

    // Phase 3: Create download segments
    let segments = if file_info.supports_ranges && total_bytes > 0 {
        create_segments(total_bytes, download.config.segment_count)
    } else {
        vec![Segment::new(
            0,
            0,
            if total_bytes > 0 { total_bytes - 1 } else { u64::MAX },
        )]
    };

    let segments: Vec<Arc<Segment>> = segments.into_iter().map(Arc::new).collect();

    // Store segments
    unsafe {
        let dl = Arc::as_ptr(&download) as *mut Download;
        (*dl).segments = segments.clone();
    }

    download.set_status(DownloadStatus::Downloading);

    // Phase 4: Initialize subsystems
    let pool = Arc::new(ConnectionPool::new(download.config.segment_count));
    let shaper = Arc::new(BandwidthShaper::new(
        download.config.speed_limit_kbps,
        download.config.segment_count,
    ));

    // Initialize the appropriate file writer backend (sparse or mmap)
    let file_writer: Option<Arc<FileWriter>> = if total_bytes > 0 {
        if download.config.use_sparse_files {
            // Sparse-file backend: zero-copy direct offset writes
            debug!("Initializing sparse-file writer for segment downloads");
            match SparseFileWriter::new(&download.file_path, total_bytes) {
                Ok(writer) => {
                    info!("Sparse-file writer created successfully");
                    Some(Arc::new(FileWriter::Sparse(Arc::new(writer))))
                }
                Err(e) => {
                    warn!("Sparse-file writer failed, falling back to mmap: {e}");
                    // Fallback to memory-mapped file
                    match MmapWriter::open(&download.file_path, total_bytes) {
                        Ok(w) => Some(Arc::new(FileWriter::Mmap(Arc::new(w)))),
                        Err(e2) => {
                            warn!("Memory-mapped writer also failed: {e2}");
                            None
                        }
                    }
                }
            }
        } else {
            // Traditional mmap backend
            debug!("Initializing memory-mapped writer for segment downloads");
            match MmapWriter::open(&download.file_path, total_bytes) {
                Ok(w) => {
                    info!("Memory-mapped writer created successfully");
                    Some(Arc::new(FileWriter::Mmap(Arc::new(w))))
                }
                Err(e) => {
                    warn!("Memory-mapped writer failed, falling back to legacy I/O: {e}");
                    None
                }
            }
        }
    } else {
        None
    };

    // Phase 5: Launch parallel segment downloads
    let mut segment_tasks = Vec::with_capacity(segments.len());

    for segment in &segments {
        let seg = Arc::clone(segment);
        let dl = Arc::clone(&download);
        let cl = Arc::clone(&client);
        let pool = Arc::clone(&pool);
        let shaper = Arc::clone(&shaper);
        let writer = file_writer.clone();

        let task = tokio::spawn(async move {
            download_segment(dl, cl, seg, pool, shaper, writer).await
        });

        segment_tasks.push(task);
    }

    // Phase 6: Start progress reporter
    let dl_progress = Arc::clone(&download);
    let segs_progress = segments.clone();
    let progress_task = tokio::spawn(async move {
        report_progress_loop(dl_progress, segs_progress, progress_cb).await;
    });

    // Phase 7: Wait for all segments to complete
    let mut all_ok = true;
    let mut final_error = None;

    for task in segment_tasks {
        match task.await {
            Ok(Ok(())) => {}
            Ok(Err(e)) => {
                match &e {
                    EngineError::Canceled => {
                        download.set_status(DownloadStatus::Canceled);
                    }
                    EngineError::Paused => {
                        download.set_status(DownloadStatus::Paused);
                    }
                    _ => {
                        error!("Segment failed: {e}");
                        download.set_error(&e);
                        download.set_status(DownloadStatus::Failed);
                    }
                }
                all_ok = false;
                final_error = Some(e);
                // Cancel remaining segments
                download.cancel_flag.store(true, Ordering::Relaxed);
                break;
            }
            Err(join_err) => {
                error!("Segment task panicked: {join_err}");
                all_ok = false;
                let e = EngineError::Internal(format!("Task panicked: {join_err}"));
                download.set_error(&e);
                final_error = Some(e);
                download.cancel_flag.store(true, Ordering::Relaxed);
                break;
            }
        }
    }

    // Stop progress reporter
    download.cancel_flag.store(true, Ordering::Relaxed);
    let _ = progress_task.await;

    // Flush file writer (sparse or mmap)
    if let Some(ref writer) = file_writer {
        if let Err(e) = writer.flush_sync() {
            warn!("Final flush failed: {e}");
        }
    }

    // Final progress report
    if let Some(cb) = progress_cb {
        let final_progress = download.get_progress();
        cb(&final_progress as *const DownloadProgress);
    }

    if all_ok {
        // Phase 8: Checksum verification (if configured)
        let checksum_algo = ChecksumAlgorithm::from_u8(download.config.checksum_algorithm);
        if checksum_algo != ChecksumAlgorithm::None {
            info!("Running post-download integrity verification");
            let expected = download.config.expected_hash_str();
            if !expected.is_empty() {
                match checksum::verify_file(
                    &download.file_path,
                    checksum_algo,
                    &expected,
                )
                .await
                {
                    Ok(result) if result.verified => {
                        info!("Integrity verification passed");
                    }
                    Ok(_) => {
                        warn!("Integrity verification FAILED");
                        download.set_status(DownloadStatus::Failed);
                        let e = EngineError::ChecksumMismatch {
                            expected: expected.to_string(),
                            actual: "see log".to_string(),
                        };
                        download.set_error(&e);
                        return ResultCode::ChecksumFailed;
                    }
                    Err(e) => {
                        warn!("Integrity verification error: {e}");
                        // Non-fatal: file downloaded but verification inconclusive
                    }
                }
            }
        }

        download.set_status(DownloadStatus::Completed);
        info!("Download completed successfully");
        ResultCode::Ok
    } else {
        match final_error {
            Some(e) => e.to_result_code(),
            None => ResultCode::InternalError,
        }
    }
}

/// Downloads a single segment with retry logic, bandwidth shaping,
/// and memory-mapped or sparse-file I/O.
async fn download_segment(
    download: Arc<Download>,
    client: Arc<HttpDownloadClient>,
    segment: Arc<Segment>,
    pool: Arc<ConnectionPool>,
    shaper: Arc<BandwidthShaper>,
    writer: Option<Arc<FileWriter>>,
) -> EngineResult<()> {
    let max_retries = download.config.max_retries;
    let retry_delay_base = download.config.retry_delay_secs as u64;

    segment.mark_started();

    for attempt in 0..=max_retries {
        if download.cancel_flag.load(Ordering::Relaxed) {
            return Err(EngineError::Canceled);
        }

        // Acquire connection slot (async — waits without spinning)
        let _guard = pool.acquire().await;

        let result = if let Some(ref file_writer) = writer {
            download_segment_with_writer(&download, &client, &segment, &shaper, file_writer).await
        } else {
            download_segment_legacy(&download, &client, &segment, &shaper).await
        };

        // Guard dropped here — connection slot released

        match result {
            Ok(()) => return Ok(()),
            Err(EngineError::Canceled) => return Err(EngineError::Canceled),
            Err(EngineError::Paused) => return Err(EngineError::Paused),
            Err(e) if attempt < max_retries => {
                segment.increment_retries();
                // Exponential backoff with jitter
                let delay = retry_delay_base * (1u64 << attempt.min(4));
                let jitter = delay / 4; // ±25% jitter
                let jitter_range = jitter * 2 + 1;
                let rand_offset = if jitter_range > 0 { fastrand::u64(0..jitter_range) } else { 0 };
                let actual_delay = delay.saturating_add(rand_offset).saturating_sub(jitter);

                warn!(
                    segment = segment.index,
                    attempt,
                    max_retries,
                    delay_secs = actual_delay,
                    error = %e,
                    "Segment download failed, retrying"
                );

                tokio::time::sleep(Duration::from_secs(actual_delay)).await;
            }
            Err(e) => {
                error!(
                    segment = segment.index,
                    error = %e,
                    "Segment download failed after all retries"
                );
                return Err(EngineError::RetriesExhausted {
                    segment_index: segment.index,
                    attempts: max_retries + 1,
                });
            }
        }
    }

    Err(EngineError::RetriesExhausted {
        segment_index: segment.index,
        attempts: max_retries + 1,
    })
}

/// Core download logic using abstracted file I/O (mmap or sparse-file).
async fn download_segment_with_writer(
    download: &Download,
    client: &HttpDownloadClient,
    segment: &Segment,
    shaper: &BandwidthShaper,
    file_writer: &Arc<FileWriter>,
) -> EngineResult<()> {
    let resume_from = segment.resume_offset();
    if segment.is_completed() {
        return Ok(());
    }

    let response = if segment.end == u64::MAX {
        client.download_full(&download.url).await?
    } else {
        client.download_range(&download.url, resume_from, segment.end).await?
    };

    let is_sparse = file_writer.is_sparse();

    // For sparse files: buffer chunks to reduce direct offset writes
    // For mmap: write directly (already optimized with coalescer-like buffering)
    let mut sparse_buffer = Vec::new();
    const SPARSE_WRITE_BUFFER_SIZE: usize = 256 * 1024; // 256 KB buffer

    let mut stream = response.bytes_stream();

    // Speed measurement state
    let mut window_bytes: u64 = 0;
    let mut window_start = Instant::now();

    while let Some(chunk_result) = stream.next().await {
        if download.cancel_flag.load(Ordering::Relaxed) {
            // Flush sparse buffer if any
            if is_sparse && !sparse_buffer.is_empty() {
                let offset = resume_from + segment.downloaded.load(Ordering::Relaxed) - sparse_buffer.len() as u64;
                file_writer.write_at(offset, &sparse_buffer)?;
                sparse_buffer.clear();
            }
            return Err(EngineError::Canceled);
        }

        let chunk = chunk_result.map_err(EngineError::Http)?;
        let bytes_len = chunk.len() as u64;

        // Bandwidth shaping — wait for tokens
        shaper.acquire(bytes_len).await;

        if is_sparse {
            // Buffer chunk for direct offset write
            sparse_buffer.extend_from_slice(&chunk);
            if sparse_buffer.len() >= SPARSE_WRITE_BUFFER_SIZE {
                // Write buffered data at the current segment offset
                let offset = resume_from + segment.downloaded.load(Ordering::Relaxed);
                file_writer.write_at(offset, &sparse_buffer)?;
                sparse_buffer.clear();
            }
        } else {
            // For mmap: write directly (coalescing happens inside MmapWriter)
            let offset = resume_from + segment.downloaded.load(Ordering::Relaxed);
            file_writer.write_at(offset, &chunk)?;
        }

        segment.add_downloaded(bytes_len);
        download.total_downloaded.fetch_add(bytes_len, Ordering::Relaxed);

        // Update speed measurement
        window_bytes += bytes_len;
        let elapsed_ms = window_start.elapsed().as_millis() as u64;
        if elapsed_ms >= 500 {
            let speed = if elapsed_ms > 0 { window_bytes * 1000 / elapsed_ms } else { 0 };
            segment.update_speed(speed);
            window_bytes = 0;
            window_start = Instant::now();
        }
    }

    // Flush any remaining sparse buffer
    if is_sparse && !sparse_buffer.is_empty() {
        let offset = resume_from + segment.downloaded.load(Ordering::Relaxed) - sparse_buffer.len() as u64;
        file_writer.write_at(offset, &sparse_buffer)?;
    }

    debug!(segment = segment.index, "Segment completed with writer");
    Ok(())
}

/// Legacy download path using tokio async file I/O (for unknown-size downloads).
async fn download_segment_legacy(
    download: &Download,
    client: &HttpDownloadClient,
    segment: &Segment,
    shaper: &BandwidthShaper,
) -> EngineResult<()> {
    let resume_from = segment.resume_offset();
    if segment.is_completed() {
        return Ok(());
    }

    let response = if segment.end == u64::MAX {
        client.download_full(&download.url).await?
    } else {
        client.download_range(&download.url, resume_from, segment.end).await?
    };

    let mut file = disk_writer::open_for_segment_write(&download.file_path, resume_from)
        .await
        .map_err(EngineError::Io)?;
    let mut stream = response.bytes_stream();

    let mut window_bytes: u64 = 0;
    let mut window_start = Instant::now();

    while let Some(chunk_result) = stream.next().await {
        if download.cancel_flag.load(Ordering::Relaxed) {
            return Err(EngineError::Canceled);
        }

        let chunk = chunk_result.map_err(EngineError::Http)?;
        let bytes_len = chunk.len() as u64;

        shaper.acquire(bytes_len).await;

        disk_writer::write_chunk(&mut file, &chunk)
            .await
            .map_err(EngineError::Io)?;
        segment.add_downloaded(bytes_len);
        download.total_downloaded.fetch_add(bytes_len, Ordering::Relaxed);

        window_bytes += bytes_len;
        let elapsed_ms = window_start.elapsed().as_millis() as u64;
        if elapsed_ms >= 500 {
            let speed = if elapsed_ms > 0 { window_bytes * 1000 / elapsed_ms } else { 0 };
            segment.update_speed(speed);
            window_bytes = 0;
            window_start = Instant::now();
        }
    }

    disk_writer::flush_file(&mut file)
        .await
        .map_err(EngineError::Io)?;

    debug!(segment = segment.index, "Segment completed (legacy)");
    Ok(())
}

/// Periodically reports progress via the FFI callback.
async fn report_progress_loop(
    download: Arc<Download>,
    segments: Vec<Arc<Segment>>,
    progress_cb: Option<ProgressCallback>,
) {
    let cb = match progress_cb {
        Some(cb) => cb,
        None => return,
    };

    let mut last_downloaded: u64 = 0;
    let mut last_time = Instant::now();

    loop {
        tokio::time::sleep(Duration::from_millis(PROGRESS_INTERVAL_MS)).await;

        if download.cancel_flag.load(Ordering::Relaxed) {
            break;
        }

        let current_downloaded = download.total_downloaded.load(Ordering::Relaxed);
        let elapsed = last_time.elapsed().as_secs_f64();

        if elapsed > 0.0 {
            let speed = ((current_downloaded.saturating_sub(last_downloaded)) as f64 / elapsed) as u64;
            download.speed_bytes_per_sec.store(speed, Ordering::Relaxed);
        }

        last_downloaded = current_downloaded;
        last_time = Instant::now();

        let progress = download.get_progress();
        cb(&progress as *const DownloadProgress);

        // Check if all segments completed
        if segments.iter().all(|s| s.is_completed()) {
            break;
        }
    }
}
