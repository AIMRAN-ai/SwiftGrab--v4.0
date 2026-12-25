use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::Arc;
use tokio::sync::{OwnedSemaphorePermit, Semaphore};
use tracing::{debug, trace};

/// Async-aware connection pool using `tokio::sync::Semaphore` for
/// non-blocking slot acquisition. Supports RAII-based permit guards
/// that automatically release on drop, preventing connection leaks.
pub struct ConnectionPool {
    semaphore: Arc<Semaphore>,
    max_connections: u32,
    total_acquired: AtomicU64,
}

impl ConnectionPool {
    pub fn new(max_connections: u32) -> Self {
        debug!(max_connections, "Connection pool created");
        Self {
            semaphore: Arc::new(Semaphore::new(max_connections as usize)),
            max_connections,
            total_acquired: AtomicU64::new(0),
        }
    }

    /// Asynchronously waits for a connection slot. Returns an RAII guard
    /// that releases the slot when dropped — no manual release needed.
    pub async fn acquire(&self) -> ConnectionGuard {
        let permit = self
            .semaphore
            .clone()
            .acquire_owned()
            .await
            .expect("Semaphore closed unexpectedly");

        self.total_acquired.fetch_add(1, Ordering::Relaxed);
        trace!(
            active = self.active_count(),
            max = self.max_connections,
            "Connection slot acquired"
        );

        ConnectionGuard { _permit: permit }
    }

    /// Attempts to acquire a connection slot without blocking.
    /// Returns `Some(guard)` if a slot was available, `None` otherwise.
    pub fn try_acquire(&self) -> Option<ConnectionGuard> {
        match self.semaphore.clone().try_acquire_owned() {
            Ok(permit) => {
                self.total_acquired.fetch_add(1, Ordering::Relaxed);
                Some(ConnectionGuard { _permit: permit })
            }
            Err(_) => None,
        }
    }

    /// Returns the number of currently active (in-use) connections.
    pub fn active_count(&self) -> u32 {
        (self.max_connections as usize - self.semaphore.available_permits()) as u32
    }

    /// Returns the number of available connection slots.
    pub fn available_count(&self) -> u32 {
        self.semaphore.available_permits() as u32
    }

    /// Returns the maximum connection limit.
    pub fn max_connections(&self) -> u32 {
        self.max_connections
    }

    /// Total connections acquired over the lifetime of this pool.
    pub fn total_acquired(&self) -> u64 {
        self.total_acquired.load(Ordering::Relaxed)
    }
}

/// RAII guard that automatically releases a connection slot when dropped.
/// Holds an owned semaphore permit — drop releases the slot.
pub struct ConnectionGuard {
    _permit: OwnedSemaphorePermit,
}

#[cfg(test)]
mod tests {
    use super::*;

    #[tokio::test]
    async fn test_connection_pool_limits() {
        let pool = ConnectionPool::new(2);
        assert_eq!(pool.available_count(), 2);

        let g1 = pool.try_acquire();
        assert!(g1.is_some());
        assert_eq!(pool.active_count(), 1);

        let g2 = pool.try_acquire();
        assert!(g2.is_some());
        assert_eq!(pool.active_count(), 2);

        // At capacity
        assert!(pool.try_acquire().is_none());

        // Drop one guard — slot freed
        drop(g1);
        assert_eq!(pool.active_count(), 1);
        assert!(pool.try_acquire().is_some());
    }

    #[tokio::test]
    async fn test_async_acquire() {
        let pool = Arc::new(ConnectionPool::new(1));
        let g1 = pool.acquire().await;
        assert_eq!(pool.active_count(), 1);

        let pool2 = Arc::clone(&pool);
        let handle = tokio::spawn(async move {
            // This will wait until the slot is free
            let _g2 = pool2.acquire().await;
            assert_eq!(pool2.active_count(), 1);
        });

        // Release the first guard
        drop(g1);
        handle.await.unwrap();
    }
}
