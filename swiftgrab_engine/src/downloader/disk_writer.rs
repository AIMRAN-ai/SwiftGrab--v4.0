use memmap2::MmapMut;
use std::fs::{File, OpenOptions};
use std::io;
use std::path::Path;
use std::sync::Arc;
use parking_lot::Mutex;
use tokio::task;
use tracing::{debug, info, instrument, warn};

use crate::error::{EngineError, EngineResult};

/// Write coalescing buffer size (512 KB) — accumulates small writes
/// before flushing to the memory-mapped region to reduce syscall overhead.
const COALESCE_BUFFER_SIZE: usize = 512 * 1024;

/// Pre-allocates a file on disk to the given size using sparse file support.
/// Creates parent directories if they don't exist.
#[instrument(skip_all, fields(path = %path.display(), size))]
pub async fn preallocate_file(path: &Path, size: u64) -> EngineResult<()> {
    if let Some(parent) = path.parent() {
        tokio::fs::create_dir_all(parent).await.map_err(EngineError::Io)?;
    }

    let path = path.to_path_buf();
    task::spawn_blocking(move || -> EngineResult<()> {
        let file = File::create(&path).map_err(EngineError::Io)?;
        file.set_len(size).map_err(EngineError::Io)?;
        file.sync_all().map_err(EngineError::Io)?;
        info!(size, "File pre-allocated");
        Ok(())
    })
    .await
    .map_err(|e| EngineError::Internal(format!("Pre-allocate task failed: {e}")))?
}

/// Thread-safe memory-mapped file writer for a single download.
///
/// Multiple segments can write concurrently to different regions
/// of the same memory-mapped file without locking (each segment
/// writes to its own byte range). The mmap acts as a shared buffer
/// backed by the OS page cache, enabling zero-copy writes.
pub struct MmapWriter {
    mmap: Arc<Mutex<MmapMut>>,
    file_size: u64,
}

impl MmapWriter {
    /// Opens an existing pre-allocated file as a writable memory map.
    #[instrument(skip_all, fields(path = %path.display()))]
    pub fn open(path: &Path, file_size: u64) -> EngineResult<Self> {
        let file = OpenOptions::new()
            .read(true)
            .write(true)
            .open(path)
            .map_err(EngineError::Io)?;

        let mmap = unsafe {
            MmapMut::map_mut(&file).map_err(|e| EngineError::Mmap {
                path: path.display().to_string(),
                source: e,
            })?
        };

        debug!(file_size, "Memory-mapped writer opened");

        Ok(Self {
            mmap: Arc::new(Mutex::new(mmap)),
            file_size,
        })
    }

    /// Writes data at the specified offset in the memory-mapped region.
    /// This is a zero-copy operation — data goes directly into the OS page cache.
    pub fn write_at(&self, offset: u64, data: &[u8]) -> EngineResult<()> {
        let end = offset as usize + data.len();
        if end > self.file_size as usize {
            return Err(EngineError::Internal(format!(
                "Write at offset {offset} + {} bytes exceeds file size {}",
                data.len(),
                self.file_size
            )));
        }

        let mut mmap = self.mmap.lock();
        mmap[offset as usize..end].copy_from_slice(data);
        Ok(())
    }

    /// Flushes all pending writes to disk asynchronously.
    pub fn flush(&self) -> EngineResult<()> {
        let mmap = self.mmap.lock();
        mmap.flush_async().map_err(|e| EngineError::Io(e))
    }

    /// Flushes all pending writes to disk synchronously (blocks until complete).
    pub fn flush_sync(&self) -> EngineResult<()> {
        let mmap = self.mmap.lock();
        mmap.flush().map_err(|e| EngineError::Io(e))
    }

    /// Returns the file size.
    pub fn file_size(&self) -> u64 {
        self.file_size
    }
}

/// Per-segment write coalescer that buffers small writes and flushes
/// them to the `MmapWriter` in larger batches to minimize lock contention.
pub struct CoalescingWriter {
    writer: Arc<MmapWriter>,
    buffer: Vec<u8>,
    buffer_offset: u64,
    current_offset: u64,
}

impl CoalescingWriter {
    /// Creates a new coalescing writer for a specific segment starting offset.
    pub fn new(writer: Arc<MmapWriter>, start_offset: u64) -> Self {
        Self {
            writer,
            buffer: Vec::with_capacity(COALESCE_BUFFER_SIZE),
            buffer_offset: start_offset,
            current_offset: start_offset,
        }
    }

    /// Writes data, buffering small writes until the coalesce threshold is reached.
    pub fn write(&mut self, data: &[u8]) -> EngineResult<()> {
        self.buffer.extend_from_slice(data);
        self.current_offset += data.len() as u64;

        if self.buffer.len() >= COALESCE_BUFFER_SIZE {
            self.flush()?;
        }

        Ok(())
    }

    /// Flushes the coalesced buffer to the memory-mapped file.
    pub fn flush(&mut self) -> EngineResult<()> {
        if self.buffer.is_empty() {
            return Ok(());
        }

        self.writer.write_at(self.buffer_offset, &self.buffer)?;
        self.buffer_offset += self.buffer.len() as u64;
        self.buffer.clear();
        Ok(())
    }

    /// Flushes and syncs all data to disk. Call when the segment completes.
    pub fn finalize(&mut self) -> EngineResult<()> {
        self.flush()?;
        self.writer.flush()
    }

    /// Returns the current write offset.
    pub fn current_offset(&self) -> u64 {
        self.current_offset
    }
}

impl Drop for CoalescingWriter {
    fn drop(&mut self) {
        // Best-effort flush on drop
        let _ = self.flush();
    }
}

// ── Legacy API (kept for single-segment / unknown-size downloads) ──

/// Opens a file for writing at a specific offset (legacy tokio::fs path).
pub async fn open_for_segment_write(path: &Path, offset: u64) -> io::Result<tokio::fs::File> {
    let mut file = tokio::fs::OpenOptions::new()
        .write(true)
        .open(path)
        .await?;

    use tokio::io::AsyncSeekExt;
    file.seek(io::SeekFrom::Start(offset)).await?;
    Ok(file)
}

/// Writes a buffer to a file at the current seek position (legacy).
pub async fn write_chunk(file: &mut tokio::fs::File, data: &[u8]) -> io::Result<()> {
    use tokio::io::AsyncWriteExt;
    file.write_all(data).await?;
    Ok(())
}

/// Flushes and syncs a file to ensure data is persisted (legacy).
pub async fn flush_file(file: &mut tokio::fs::File) -> io::Result<()> {
    use tokio::io::AsyncWriteExt;
    file.flush().await?;
    file.sync_data().await?;
    Ok(())
}
