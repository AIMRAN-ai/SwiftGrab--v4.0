use std::path::Path;
use tokio::task;
use tracing::{info, instrument, warn};

use crate::error::{EngineError, EngineResult};
use crate::ffi_types::{ChecksumAlgorithm, ChecksumResult};

/// Computes the BLAKE3 hash of a file using parallel, SIMD-accelerated hashing.
///
/// BLAKE3 processes files in 64 KiB chunks across multiple threads automatically,
/// making it significantly faster than SHA-256 for large files.
#[instrument(skip_all, fields(path = %path.display()))]
pub async fn compute_blake3(path: &Path) -> EngineResult<String> {
    let path = path.to_path_buf();

    let hash = task::spawn_blocking(move || -> EngineResult<String> {
        let file = std::fs::File::open(&path).map_err(|e| EngineError::Io(e))?;
        let mmap = unsafe {
            memmap2::Mmap::map(&file).map_err(|e| EngineError::Mmap {
                path: path.display().to_string(),
                source: e,
            })?
        };

        // BLAKE3 automatically parallelizes across SIMD lanes and threads
        let hash = blake3::hash(&mmap);
        Ok(hash.to_hex().to_string())
    })
    .await
    .map_err(|e| EngineError::Internal(format!("Checksum task panicked: {e}")))?;

    hash
}

/// Verifies a file's BLAKE3 checksum against an expected hex hash string.
#[instrument(skip_all, fields(path = %path.display(), expected = %expected_hex))]
pub async fn verify_blake3(path: &Path, expected_hex: &str) -> EngineResult<ChecksumResult> {
    let computed = compute_blake3(path).await?;
    let verified = computed.eq_ignore_ascii_case(expected_hex);

    let mut result = ChecksumResult::default();
    result.verified = verified;

    // Copy computed hash into fixed buffer
    let hash_bytes = computed.as_bytes();
    let copy_len = hash_bytes.len().min(64);
    result.computed_hash[..copy_len].copy_from_slice(&hash_bytes[..copy_len]);

    if verified {
        info!("Checksum verified successfully");
    } else {
        warn!(
            expected = expected_hex,
            computed = computed.as_str(),
            "Checksum mismatch"
        );
    }

    Ok(result)
}

/// Verifies a file using the specified algorithm. Returns `None` verification
/// if algorithm is `None`.
pub async fn verify_file(
    path: &Path,
    algorithm: ChecksumAlgorithm,
    expected_hex: &str,
) -> EngineResult<ChecksumResult> {
    match algorithm {
        ChecksumAlgorithm::None => Ok(ChecksumResult {
            verified: true,
            computed_hash: [0u8; 65],
        }),
        ChecksumAlgorithm::Blake3 => verify_blake3(path, expected_hex).await,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Write;
    use tempfile::NamedTempFile;

    #[tokio::test]
    async fn test_blake3_compute_and_verify() {
        let mut tmp = NamedTempFile::new().unwrap();
        tmp.write_all(b"SwiftGrab test data for BLAKE3 verification")
            .unwrap();
        tmp.flush().unwrap();

        let hash = compute_blake3(tmp.path()).await.unwrap();
        assert_eq!(hash.len(), 64); // BLAKE3 hex digest is 64 chars

        let result = verify_blake3(tmp.path(), &hash).await.unwrap();
        assert!(result.verified);

        let bad = verify_blake3(tmp.path(), "0000000000000000000000000000000000000000000000000000000000000000")
            .await
            .unwrap();
        assert!(!bad.verified);
    }
}
