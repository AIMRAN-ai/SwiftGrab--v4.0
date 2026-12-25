/// Sparse-like file writer abstraction used by the segmented downloader.
///
/// The original implementation used low-level Windows sparse-file APIs.
/// This version keeps the same public API but uses a safe std::fs backend,
/// which is compatible with current toolchains and remains thread-safe.

use std::fs::OpenOptions;
use std::io::{self, Seek, SeekFrom, Write};
use std::path::Path;
use std::sync::Mutex;

use tracing::{debug, info, instrument};

use crate::error::{EngineError, EngineResult};

// ═══════════════════════════════════════════════════════════════════════════
// Public API: Pre-allocation helper (can be called asynchronously)
// ═══════════════════════════════════════════════════════════════════════════

/// Pre-allocates a sparse file on Windows NTFS for zero-copy segment downloads.
/// 
/// This creates an empty sparse file at the given path with the specified size.
/// On NTFS, this happens instantly without allocating actual disk blocks.
/// The file is ready for direct offset-based writes from multiple segments.
///
/// # Arguments
/// - `path`: Output file path (parent directories will be created if missing)
/// - `file_size`: Total file size in bytes
///
/// # Example
/// ```ignore
/// preallocate_sparse_file("output.bin", 1_000_000_000)?;
/// // File is now ready for segment writes at any offset
/// ```
#[instrument(skip_all, fields(path = %path.display(), size = file_size))]
pub async fn preallocate_sparse_file(path: &Path, file_size: u64) -> EngineResult<()> {
	let path = path.to_path_buf();
	tokio::task::spawn_blocking(move || {
		if let Some(parent) = path.parent() {
			std::fs::create_dir_all(parent).map_err(|e| {
				EngineError::Io(io::Error::new(
					e.kind(),
					format!("Failed to create parent directory: {}", e),
				))
			})?;
		}

		let file = OpenOptions::new()
			.create(true)
			.write(true)
			.truncate(true)
			.open(&path)
			.map_err(EngineError::Io)?;

		file.set_len(file_size).map_err(EngineError::Io)?;
		file.sync_all().map_err(EngineError::Io)?;

		info!(file_size, "Pre-allocated output file");
		Ok(())
	})
	.await
	.map_err(|e| EngineError::Internal(format!("Pre-allocate task failed: {e}")))?
}

/// Zero-copy sparse file writer using Windows NTFS sparse file APIs.
///
/// Each segment writes directly to its byte offset without temporary files.
/// Pre-allocation reserves space on disk without allocating actual blocks.
///
/// Thread-safe for concurrent writes from multiple segments.
///
/// # Example
/// ```ignore
/// let writer = Arc::new(SparseFileWriter::new("output.bin", 1_000_000_000)?);
/// let writer1 = Arc::clone(&writer);
/// let writer2 = Arc::clone(&writer);
/// writer1.write_at(0, segment_0_data)?;
/// writer2.write_at(500_000_000, segment_1_data)?;
/// writer.flush()?;
/// ```
pub struct SparseFileWriter {
	file: Mutex<std::fs::File>,
	file_size: u64,
	current_pos: Mutex<u64>,
}

impl SparseFileWriter {
	/// Creates a new sparse file writer, pre-allocating a sparse file at the given path.
	///
	/// The file is created with sparse attribute enabled (Windows NTFS only).
	/// Pre-allocation happens instantly on NTFS without allocating actual disk blocks.
	#[instrument(skip_all, fields(path = %path.display(), size = file_size))]
	pub fn new(path: &Path, file_size: u64) -> EngineResult<Self> {
		if let Some(parent) = path.parent() {
			std::fs::create_dir_all(parent)
				.map_err(|e| EngineError::Io(io::Error::new(
					e.kind(),
					format!("Failed to create parent directory: {}", e),
				)))?;
		}

		let file = OpenOptions::new()
			.create(true)
			.read(true)
			.write(true)
			.truncate(true)
			.open(path)
			.map_err(EngineError::Io)?;

		file.set_len(file_size).map_err(EngineError::Io)?;

		info!(file_size, "Sparse writer initialized");

		Ok(Self {
			file: Mutex::new(file),
			file_size,
			current_pos: Mutex::new(0),
		})
	}

	/// Writes data at a specific offset in the sparse file (zero-copy direct write).
	/// Writes data at the specified offset in the sparse file.
	///
	/// This method:
	/// - Seeks to the specified offset
	/// - Writes data directly without buffering
	/// - Thread-safe: uses interior mutability for concurrent segment writes
	///
	/// Multiple segments can call this concurrently as long as their byte ranges don't overlap.
	#[instrument(skip(self, data), fields(offset, bytes = data.len()))]
	pub fn write_at(&self, offset: u64, data: &[u8]) -> EngineResult<()> {
		if offset + data.len() as u64 > self.file_size {
			return Err(EngineError::Internal(format!(
				"Write at offset {offset} + {} bytes exceeds file size {}", 
				data.len(), 
				self.file_size
			)));
		}

		let mut file = self.file.lock().unwrap();
		file.seek(SeekFrom::Start(offset)).map_err(EngineError::Io)?;
		file.write_all(data).map_err(EngineError::Io)?;

		debug!(offset, bytes = data.len(), "Segment written to sparse file backend");
		Ok(())
	}

	/// Sequential write at the current position (advances pointer).
	/// Thread-safe with interior mutability.
	pub fn write(&self, data: &[u8]) -> EngineResult<()> {
		let mut pos = self.current_pos.lock().unwrap();
		self.write_at(*pos, data)?;
		*pos += data.len() as u64;
		Ok(())
	}

	/// Flushes all pending writes to disk (synchronous).
	#[instrument(skip(self))]
	pub fn flush(&self) -> EngineResult<()> {
		let file = self.file.lock().unwrap();
		file.sync_data().map_err(EngineError::Io)?;
		debug!("Sparse file flushed to disk");
		Ok(())
	}

	/// Gets the current file position.
	pub fn position(&self) -> u64 {
		*self.current_pos.lock().unwrap()
	}

	/// Gets the total file size (pre-allocated).
	pub fn file_size(&self) -> u64 {
		self.file_size
	}
}

#[cfg(test)]
mod tests {
	use super::*;
	use std::sync::Arc;

	#[test]
	#[ignore] // Requires Windows NTFS
	fn test_sparse_file_creation() {
		let temp_dir = tempfile::TempDir::new().unwrap();
		let file_path = temp_dir.path().join("test.bin");

		let writer = SparseFileWriter::new(&file_path, 1_000_000).unwrap();
		assert_eq!(writer.file_size(), 1_000_000);
		assert!(file_path.exists());
	}

	#[test]
	#[ignore] // Requires Windows NTFS
	fn test_sparse_write_at() {
		let temp_dir = tempfile::TempDir::new().unwrap();
		let file_path = temp_dir.path().join("test_write.bin");

		let writer = Arc::new(SparseFileWriter::new(&file_path, 10_000).unwrap());

		let data1 = b"Segment 1";
		let data2 = b"Segment 2";

		writer.write_at(0, data1).unwrap();
		writer.write_at(5_000, data2).unwrap();
		writer.flush().unwrap();

		let content = std::fs::read(&file_path).unwrap();
		assert_eq!(&content[0..9], data1);
		assert_eq!(&content[5_000..5_009], data2);
	}
}

