use parking_lot::RwLock;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::Arc;
use std::time::Instant;
use tracing::{debug, info};

/// Minimum remaining bytes before a segment is eligible for work stealing (1 MB).
const MIN_STEALABLE_REMAINING: u64 = 1024 * 1024;

/// Speed ratio threshold: steal from segments slower than this fraction of the fastest.
const SPEED_RATIO_THRESHOLD: f64 = 0.3;

/// Represents a single download segment with thread-safe progress tracking
/// and metadata for work-stealing decisions.
#[derive(Debug)]
pub struct Segment {
    pub index: u32,
    pub start: u64,
    pub end: u64,
    pub downloaded: Arc<AtomicU64>,
    /// Whether this segment has been fully assigned (no more work to steal from it).
    pub locked: AtomicBool,
    /// Instantaneous speed tracker (bytes written in the last measurement window).
    speed_bytes: AtomicU64,
    /// When the segment started downloading.
    started_at: RwLock<Option<Instant>>,
    /// Number of retries this segment has consumed.
    retry_count: AtomicU64,
}

impl Segment {
    pub fn new(index: u32, start: u64, end: u64) -> Self {
        Self {
            index,
            start,
            end,
            downloaded: Arc::new(AtomicU64::new(0)),
            locked: AtomicBool::new(false),
            speed_bytes: AtomicU64::new(0),
            started_at: RwLock::new(None),
            retry_count: AtomicU64::new(0),
        }
    }

    /// Total bytes this segment is responsible for.
    pub fn total_bytes(&self) -> u64 {
        if self.end == u64::MAX {
            return u64::MAX; // unknown size
        }
        self.end - self.start + 1
    }

    /// Current resume offset (start + already downloaded).
    pub fn resume_offset(&self) -> u64 {
        self.start + self.downloaded.load(Ordering::Relaxed)
    }

    /// Whether this segment has finished downloading.
    pub fn is_completed(&self) -> bool {
        if self.end == u64::MAX {
            return false; // unknown size — never "pre-completed"
        }
        self.downloaded.load(Ordering::Relaxed) >= self.total_bytes()
    }

    /// Remaining bytes for this segment.
    pub fn remaining(&self) -> u64 {
        if self.end == u64::MAX {
            return u64::MAX;
        }
        let total = self.total_bytes();
        let downloaded = self.downloaded.load(Ordering::Relaxed);
        total.saturating_sub(downloaded)
    }

    /// Add to downloaded byte count (thread-safe).
    pub fn add_downloaded(&self, bytes: u64) {
        self.downloaded.fetch_add(bytes, Ordering::Relaxed);
    }

    /// Marks this segment as started.
    pub fn mark_started(&self) {
        *self.started_at.write() = Some(Instant::now());
    }

    /// Returns the elapsed time since this segment started.
    pub fn elapsed(&self) -> Option<std::time::Duration> {
        self.started_at.read().map(|t| t.elapsed())
    }

    /// Updates the instantaneous speed measurement.
    pub fn update_speed(&self, bytes_per_sec: u64) {
        self.speed_bytes.store(bytes_per_sec, Ordering::Relaxed);
    }

    /// Returns the last measured speed in bytes/sec.
    pub fn speed(&self) -> u64 {
        self.speed_bytes.load(Ordering::Relaxed)
    }

    /// Increments the retry counter.
    pub fn increment_retries(&self) -> u64 {
        self.retry_count.fetch_add(1, Ordering::Relaxed) + 1
    }

    /// Returns the number of retries consumed.
    pub fn retries(&self) -> u64 {
        self.retry_count.load(Ordering::Relaxed)
    }

    /// Whether this segment is eligible for work stealing (has enough remaining
    /// bytes and isn't locked).
    pub fn is_stealable(&self) -> bool {
        !self.locked.load(Ordering::Relaxed)
            && !self.is_completed()
            && self.remaining() > MIN_STEALABLE_REMAINING
    }

    /// Steals half of the remaining work from this segment.
    /// Returns `Some((new_start, new_end))` for the stolen range, or `None`.
    pub fn steal_work(&self) -> Option<(u64, u64)> {
        if !self.is_stealable() {
            return None;
        }

        let current_offset = self.resume_offset();
        let remaining = self.remaining();
        if remaining < MIN_STEALABLE_REMAINING * 2 {
            return None; // Not enough to split meaningfully
        }

        // Split: give the second half to the stealer
        let midpoint = current_offset + remaining / 2;
        let original_end = self.end;

        // Shrink this segment to the first half
        // NOTE: This requires external synchronization — caller must hold segment coordination
        Some((midpoint, original_end))
    }
}

/// Creates segments for a file of the given total size.
/// Implements adaptive segment count based on file size.
pub fn create_segments(total_bytes: u64, configured_segments: u32) -> Vec<Segment> {
    let effective_count = calculate_optimal_segment_count(total_bytes, configured_segments);
    let segment_size = total_bytes / effective_count as u64;
    let mut segments = Vec::with_capacity(effective_count as usize);

    for i in 0..effective_count {
        let start = i as u64 * segment_size;
        let end = if i == effective_count - 1 {
            total_bytes - 1
        } else {
            start + segment_size - 1
        };

        segments.push(Segment::new(i, start, end));
    }

    info!(
        total_bytes,
        configured = configured_segments,
        effective = effective_count,
        segment_size,
        "Segments created"
    );

    segments
}

/// Adaptive segment count: fewer segments for small files, full count for large ones.
/// More granular thresholds than the original for better performance across file sizes.
fn calculate_optimal_segment_count(file_size: u64, configured: u32) -> u32 {
    if file_size == 0 {
        return 1;
    }

    const ONE_MB: u64 = 1024 * 1024;

    let optimal = if file_size < ONE_MB {
        1
    } else if file_size < 5 * ONE_MB {
        2.min(configured)
    } else if file_size < 20 * ONE_MB {
        4.min(configured)
    } else if file_size < 100 * ONE_MB {
        8.min(configured)
    } else if file_size < 500 * ONE_MB {
        16.min(configured)
    } else {
        // For very large files (>500 MB), use the full configured count
        configured
    };

    optimal.max(1)
}

/// Identifies the slowest segment that has stealable work.
/// Used by the work-stealing scheduler to rebalance load.
pub fn find_slowest_stealable(segments: &[Arc<Segment>]) -> Option<usize> {
    let mut slowest_idx = None;
    let mut slowest_speed = u64::MAX;

    for (i, seg) in segments.iter().enumerate() {
        if seg.is_stealable() {
            let speed = seg.speed();
            if speed < slowest_speed {
                slowest_speed = speed;
                slowest_idx = Some(i);
            }
        }
    }

    slowest_idx
}

/// Identifies the fastest segment (for comparison with slow segments).
pub fn find_fastest_active(segments: &[Arc<Segment>]) -> Option<(usize, u64)> {
    let mut fastest_idx = None;
    let mut fastest_speed = 0u64;

    for (i, seg) in segments.iter().enumerate() {
        if !seg.is_completed() {
            let speed = seg.speed();
            if speed > fastest_speed {
                fastest_speed = speed;
                fastest_idx = Some(i);
            }
        }
    }

    fastest_idx.map(|i| (i, fastest_speed))
}

/// Determines if work stealing should be triggered based on speed disparity.
/// Returns the index of the segment to steal from, if any.
pub fn should_steal_work(segments: &[Arc<Segment>]) -> Option<usize> {
    let (_, fastest_speed) = find_fastest_active(segments)?;
    if fastest_speed == 0 {
        return None;
    }

    let slowest_idx = find_slowest_stealable(segments)?;
    let slowest_speed = segments[slowest_idx].speed();

    let ratio = slowest_speed as f64 / fastest_speed as f64;
    if ratio < SPEED_RATIO_THRESHOLD {
        debug!(
            slowest_idx,
            slowest_speed,
            fastest_speed,
            ratio,
            "Work stealing triggered"
        );
        Some(slowest_idx)
    } else {
        None
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn test_create_segments_divides_evenly() {
        let segments = create_segments(100, 4);
        assert_eq!(segments.len(), 4);
        assert_eq!(segments[0].start, 0);
        assert_eq!(segments[0].end, 24);
        assert_eq!(segments[3].end, 99);
    }

    #[test]
    fn test_small_file_uses_one_segment() {
        let segments = create_segments(500_000, 8);
        assert_eq!(segments.len(), 1);
    }

    #[test]
    fn test_adaptive_segment_count() {
        assert_eq!(calculate_optimal_segment_count(500_000, 8), 1);
        assert_eq!(calculate_optimal_segment_count(5_000_000, 8), 2);
        assert_eq!(calculate_optimal_segment_count(30_000_000, 8), 4);
        assert_eq!(calculate_optimal_segment_count(100_000_000, 8), 8);
        assert_eq!(calculate_optimal_segment_count(600_000_000, 16), 16);
    }

    #[test]
    fn test_segment_stealable() {
        let seg = Segment::new(0, 0, 10 * 1024 * 1024 - 1); // 10 MB
        assert!(seg.is_stealable());

        // After downloading most of it, not stealable
        seg.add_downloaded(9 * 1024 * 1024 + 500_000);
        assert!(!seg.is_stealable());
    }

    #[test]
    fn test_steal_work() {
        let seg = Segment::new(0, 0, 10 * 1024 * 1024 - 1); // 10 MB
        let stolen = seg.steal_work();
        assert!(stolen.is_some());

        let (new_start, new_end) = stolen.unwrap();
        assert!(new_start > 0);
        assert_eq!(new_end, 10 * 1024 * 1024 - 1);
    }
}
