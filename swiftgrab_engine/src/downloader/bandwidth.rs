use governor::{Quota, RateLimiter};
use std::num::NonZeroU32;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::Arc;
use tracing::{debug, trace};

/// Token-bucket bandwidth shaper using the `governor` crate.
///
/// Distributes a global speed limit evenly across N segments,
/// then each segment awaits tokens before writing. This gives
/// smooth, jitter-free throttling without the sleep-loop approach.
pub struct BandwidthShaper {
    /// Per-segment rate limiter (tokens = bytes).
    limiter: Option<Arc<RateLimiter<governor::state::NotKeyed, governor::state::InMemoryState, governor::clock::DefaultClock>>>,
    /// Global speed limit in bytes/sec.
    global_limit_bytes_per_sec: u64,
    /// Per-segment limit in bytes/sec.
    per_segment_limit: u64,
    /// Total bytes that passed through the shaper.
    total_bytes_shaped: AtomicU64,
}

impl BandwidthShaper {
    /// Creates a new bandwidth shaper.
    ///
    /// - `speed_limit_kbps`: Global limit in KB/s (0 = unlimited).
    /// - `segment_count`: Number of download segments sharing the limit.
    pub fn new(speed_limit_kbps: u32, segment_count: u32) -> Self {
        let segment_count = segment_count.max(1);

        if speed_limit_kbps == 0 {
            debug!("Bandwidth shaper: unlimited");
            return Self {
                limiter: None,
                global_limit_bytes_per_sec: 0,
                per_segment_limit: 0,
                total_bytes_shaped: AtomicU64::new(0),
            };
        }

        let global_bytes_per_sec = speed_limit_kbps as u64 * 1024;
        let per_segment = (global_bytes_per_sec / segment_count as u64).max(1024); // min 1 KB/s

        // Token bucket: burst of 256KB, replenished at per_segment bytes/sec
        // We use a cell weight approach — each "unit" consumed = 1 byte
        let burst = NonZeroU32::new((per_segment.min(262_144)) as u32).unwrap_or(NonZeroU32::new(1024).unwrap());
        let per_second = NonZeroU32::new(per_segment as u32).unwrap_or(NonZeroU32::new(1024).unwrap());
        let quota = Quota::per_second(per_second).allow_burst(burst);

        let limiter = Arc::new(RateLimiter::direct(quota));

        debug!(
            global_kbps = speed_limit_kbps,
            per_segment_kbps = per_segment / 1024,
            burst_bytes = burst.get(),
            "Bandwidth shaper configured"
        );

        Self {
            limiter: Some(limiter),
            global_limit_bytes_per_sec: global_bytes_per_sec,
            per_segment_limit: per_segment,
            total_bytes_shaped: AtomicU64::new(0),
        }
    }

    /// Waits until the given number of bytes is allowed through.
    /// For unlimited mode, returns immediately.
    ///
    /// Chunks larger than the burst size are split into smaller
    /// token requests to avoid long waits.
    pub async fn acquire(&self, bytes: u64) {
        let limiter = match &self.limiter {
            Some(l) => l,
            None => return, // Unlimited
        };

        self.total_bytes_shaped.fetch_add(bytes, Ordering::Relaxed);

        // Split large chunks into manageable token requests
        let chunk_size = 16_384u64; // 16 KB granularity
        let mut remaining = bytes;

        while remaining > 0 {
            let request = remaining.min(chunk_size) as u32;
            let request = NonZeroU32::new(request.max(1)).unwrap();

            // Wait for tokens — this is where throttling happens
            limiter.until_n_ready(request).await.ok();

            remaining = remaining.saturating_sub(chunk_size);
        }

        trace!(bytes, "Bandwidth tokens acquired");
    }

    /// Returns whether throttling is active.
    pub fn is_limited(&self) -> bool {
        self.limiter.is_some()
    }

    /// Returns the global speed limit in bytes/sec (0 = unlimited).
    pub fn global_limit_bytes_per_sec(&self) -> u64 {
        self.global_limit_bytes_per_sec
    }

    /// Returns the per-segment speed limit in bytes/sec.
    pub fn per_segment_limit_bytes_per_sec(&self) -> u64 {
        self.per_segment_limit
    }

    /// Returns total bytes that passed through the shaper.
    pub fn total_bytes_shaped(&self) -> u64 {
        self.total_bytes_shaped.load(Ordering::Relaxed)
    }
}
