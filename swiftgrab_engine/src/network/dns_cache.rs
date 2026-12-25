use parking_lot::RwLock;
use std::collections::HashMap;
use std::net::{IpAddr, ToSocketAddrs};
use std::sync::Arc;
use std::time::{Duration, Instant};
use tokio::task;
use tracing::{debug, warn};

/// Cached DNS entry with TTL-based expiration.
struct CacheEntry {
    addresses: Vec<IpAddr>,
    inserted_at: Instant,
    ttl: Duration,
}

impl CacheEntry {
    fn is_expired(&self) -> bool {
        self.inserted_at.elapsed() > self.ttl
    }
}

/// Lightweight async DNS resolver with in-memory caching and configurable TTL.
/// Uses the system resolver via `std::net::ToSocketAddrs` offloaded to a
/// blocking thread pool to avoid stalling the async runtime.
pub struct CachingDnsResolver {
    cache: Arc<RwLock<HashMap<String, CacheEntry>>>,
    default_ttl: Duration,
}

impl CachingDnsResolver {
    /// Creates a new caching resolver.
    pub fn new(default_ttl_secs: u64) -> Self {
        Self {
            cache: Arc::new(RwLock::new(HashMap::with_capacity(128))),
            default_ttl: Duration::from_secs(default_ttl_secs),
        }
    }

    /// Resolves a hostname to IP addresses, using cache when available.
    pub async fn resolve(
        &self,
        host: &str,
    ) -> Result<Vec<IpAddr>, Box<dyn std::error::Error + Send + Sync>> {
        // Check cache first (read lock)
        {
            let cache = self.cache.read();
            if let Some(entry) = cache.get(host) {
                if !entry.is_expired() {
                    debug!(host, cached_ips = entry.addresses.len(), "DNS cache hit");
                    return Ok(entry.addresses.clone());
                }
            }
        }

        // Cache miss — resolve on blocking thread
        debug!(host, "DNS cache miss, resolving");
        let host_owned = host.to_string();
        let addresses: Vec<IpAddr> =
            task::spawn_blocking(move || -> Result<Vec<IpAddr>, std::io::Error> {
                let socket_addrs: Vec<_> = (host_owned.as_str(), 0u16).to_socket_addrs()?.collect();
                Ok(socket_addrs.into_iter().map(|sa| sa.ip()).collect())
            })
            .await
            .map_err(|e| -> Box<dyn std::error::Error + Send + Sync> {
                Box::new(std::io::Error::new(
                    std::io::ErrorKind::Other,
                    format!("DNS task panicked: {e}"),
                ))
            })??;

        if addresses.is_empty() {
            warn!(host, "DNS resolution returned no addresses");
            return Err(format!("No addresses found for {host}").into());
        }

        // Update cache (write lock)
        {
            let mut cache = self.cache.write();
            cache.insert(
                host.to_string(),
                CacheEntry {
                    addresses: addresses.clone(),
                    inserted_at: Instant::now(),
                    ttl: self.default_ttl,
                },
            );
        }

        debug!(host, count = addresses.len(), "DNS resolved and cached");
        Ok(addresses)
    }

    /// Evicts expired entries from the cache.
    pub fn evict_expired(&self) {
        let mut cache = self.cache.write();
        cache.retain(|_, entry| !entry.is_expired());
    }

    /// Clears the entire DNS cache.
    pub fn clear(&self) {
        self.cache.write().clear();
    }

    /// Returns the number of cached entries.
    pub fn cache_size(&self) -> usize {
        self.cache.read().len()
    }
}
