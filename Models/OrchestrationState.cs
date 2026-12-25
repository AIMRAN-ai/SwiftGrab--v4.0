using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace SwiftGrab.Models
{
    /// <summary>
    /// Centralized state model for AI Orchestration.
    /// Maintains synchronized view of all services, resources, and active operations.
    /// Thread-safe for concurrent access from multiple services.
    /// </summary>
    public class OrchestrationState
    {
        /// <summary>Unique identifier for this orchestration session.</summary>
        public string SessionId { get; } = Guid.NewGuid().ToString();

        /// <summary>When this orchestration session started.</summary>
        public DateTime SessionStartTime { get; } = DateTime.UtcNow;

        // ── Service Health ──────────────────────────────────────────

        /// <summary>Overall system health score (0-100).</summary>
        public int OverallHealthScore { get; set; } = 100;

        /// <summary>Health status for each service type.</summary>
        public ConcurrentDictionary<ServiceType, ServiceHealth> ServiceHealth { get; } = new();

        /// <summary>Real-time availability of each service.</summary>
        public ConcurrentDictionary<string, ServiceAvailability> ServiceAvailability { get; } = new();

        // ── Resource Monitoring ─────────────────────────────────────

        /// <summary>Current CPU usage percentage (0-100).</summary>
        public double CurrentCpuPercent { get; set; }

        /// <summary>Available memory in bytes.</summary>
        public long AvailableMemoryBytes { get; set; }

        /// <summary>Current network throughput in bytes/sec.</summary>
        public double NetworkThroughputBytesPerSec { get; set; }

        /// <summary>Network latency in milliseconds.</summary>
        public double NetworkLatencyMs { get; set; }

        /// <summary>True if system is under resource pressure.</summary>
        public bool IsSystemUnderPressure { get; set; }

        // ── Download Operations ─────────────────────────────────────

        /// <summary>Active download operations keyed by ID.</summary>
        public ConcurrentDictionary<string, DownloadOperationState> ActiveDownloads { get; } = new();

        /// <summary>Count of downloads in queue awaiting processing.</summary>
        public int QueuedDownloadsCount { get; set; }

        /// <summary>Total throughput across all active downloads (bytes/sec).</summary>
        public double TotalActiveThroughput { get; set; }

        // ── Network Conditions ──────────────────────────────────────

        /// <summary>Current network condition classification.</summary>
        public NetworkCondition CurrentNetworkCondition { get; set; } = NetworkCondition.Good;

        /// <summary>Time since last successful network operation.</summary>
        public DateTime LastSuccessfulNetworkOperation { get; set; } = DateTime.UtcNow;

        /// <summary>Count of consecutive network failures.</summary>
        public int ConsecutiveNetworkFailures { get; set; }

        // ── AI Decision State ───────────────────────────────────────

        /// <summary>Latest AI recommendation from the engine.</summary>
        public AIRecommendation? LatestRecommendation { get; set; }

        /// <summary>Decisions made by AI orchestration that require audit.</summary>
        public ConcurrentQueue<AIOrchestratedDecision> DecisionAuditLog { get; } = new();

        /// <summary>Operations waiting for user confirmation before proceeding.</summary>
        public ConcurrentDictionary<string, PendingConfirmation> PendingConfirmations { get; } = new();

        // ── Failover State ──────────────────────────────────────────

        /// <summary>Services currently in failover mode.</summary>
        public ConcurrentBag<ServiceFailover> ActiveFailovers { get; } = new();

        /// <summary>Degradation level (0 = full features, 3 = minimal safe mode).</summary>
        public int DegradationLevel { get; set; } = 0;

        // ── Monitoring & Statistics ─────────────────────────────────

        /// <summary>Time when state was last updated.</summary>
        public DateTime LastUpdatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>Number of AI decisions made in this session.</summary>
        public long TotalDecisionsMade { get; set; }

        /// <summary>Number of decisions that required user confirmation.</summary>
        public long ConfirmationsRequested { get; set; }

        /// <summary>Number of automatic failovers triggered.</summary>
        public long AutomaticFailoverCount { get; set; }

        /// <summary>Historic snapshots for trend analysis.</summary>
        public ConcurrentQueue<OrchestrationStateSnapshot> HistoricSnapshots { get; } = new();

        // ── Safety & Guardrails ─────────────────────────────────────

        /// <summary>Actions explicitly blocked by safety gates.</summary>
        public ConcurrentBag<BlockedAction> BlockedActions { get; } = new();

        /// <summary>When the last safety gate prevented an operation.</summary>
        public DateTime? LastSafetyGateTriggered { get; set; }

        /// <summary>Description of the last safety gate trigger reason.</summary>
        public string? LastSafetyGateReason { get; set; }

        // ── Browser Extension State ─────────────────────────────────

        /// <summary>Connection status to browser extension.</summary>
        public ExtensionConnectionState ExtensionConnection { get; set; } = new();

        /// <summary>Get a snapshot of current state for historical analysis.</summary>
        public OrchestrationStateSnapshot CreateSnapshot()
        {
            return new OrchestrationStateSnapshot
            {
                Timestamp = DateTime.UtcNow,
                HealthScore = OverallHealthScore,
                CpuUsage = CurrentCpuPercent,
                NetworkThroughput = NetworkThroughputBytesPerSec,
                ActiveDownloads = ActiveDownloads.Count,
                QueuedDownloads = QueuedDownloadsCount,
                NetworkCondition = CurrentNetworkCondition,
                DegradationLevel = DegradationLevel,
                ConsecutiveFailures = ConsecutiveNetworkFailures
            };
        }
    }

    // ── Sub-Models ──────────────────────────────────────────────────────────

    /// <summary>Health status of a specific service type.</summary>
    public class ServiceHealth
    {
        public ServiceType Type { get; set; }
        public int HealthScore { get; set; } = 100;
        public bool IsResponsive { get; set; } = true;
        public DateTime LastHealthCheck { get; set; } = DateTime.UtcNow;
        public string? LastErrorMessage { get; set; }
        public int ConsecutiveFailures { get; set; }
        public TimeSpan AverageResponseTime { get; set; }
    }

    /// <summary>Real-time availability information for a service instance.</summary>
    public class ServiceAvailability
    {
        public string ServiceName { get; set; } = "";
        public bool IsAvailable { get; set; } = true;
        public DateTime LastAvailableUtc { get; set; } = DateTime.UtcNow;
        public string? FailureReason { get; set; }
        public int FailoverAttempts { get; set; }
    }

    /// <summary>State of a download operation being orchestrated.</summary>
    public class DownloadOperationState
    {
        public string DownloadId { get; set; } = "";
        public string Url { get; set; } = "";
        public DownloadStatus Status { get; set; } = DownloadStatus.Pending;
        public ServiceType AssignedService { get; set; } = ServiceType.HttpDownload;
        public double CurrentThroughputBytesPerSec { get; set; }
        public int RetryCount { get; set; }
        public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
        public TimeSpan EstimatedTimeRemaining { get; set; }
        public bool IsUsingFailover { get; set; }
    }

    /// <summary>Types of download services that can be orchestrated.</summary>
    public enum ServiceType
    {
        HttpDownload,
        VideoExtraction,
        TorrentEngine,
        BrowserIntegration,
        FFmpegProcessing,
        RustEngine,
        BackgroundService
    }

    /// <summary>Classification of current network conditions.</summary>
    public enum NetworkCondition
    {
        Excellent,  // > 10 Mbps
        Good,       // 1-10 Mbps
        Fair,       // 256 Kbps - 1 Mbps
        Poor,       // < 256 Kbps
        Offline     // No connectivity
    }

    /// <summary>AI recommendation for system adjustment.</summary>
    public class AIRecommendation
    {
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
        public string RecommendationType { get; set; } = "";
        public string Description { get; set; } = "";
        public Dictionary<string, object> Parameters { get; set; } = new();
        public RecommendationPriority Priority { get; set; } = RecommendationPriority.Normal;
        public bool RequiresUserConfirmation { get; set; }
    }

    /// <summary>Priority level for AI recommendations.</summary>
    public enum RecommendationPriority
    {
        Low,
        Normal,
        High,
        Critical
    }

    /// <summary>Audit record for orchestrated decisions.</summary>
    public class AIOrchestratedDecision
    {
        public string DecisionId { get; set; } = Guid.NewGuid().ToString();
        public DateTime MadeAtUtc { get; set; } = DateTime.UtcNow;
        public string DecisionType { get; set; } = "";
        public string Rationale { get; set; } = "";
        public Dictionary<string, object> Context { get; set; } = new();
        public bool WasSuccessful { get; set; } = true;
        public string? ErrorIfFailed { get; set; }
        public TimeSpan TimeToOutcome { get; set; }
    }

    /// <summary>Operation awaiting user confirmation.</summary>
    public class PendingConfirmation
    {
        public string ConfirmationId { get; set; } = Guid.NewGuid().ToString();
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public DateTime RequestedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime? ExpiresAtUtc { get; set; }
        public Dictionary<string, object> ContextData { get; set; } = new();
        public ConfirmationStatus Status { get; set; } = ConfirmationStatus.Pending;
    }

    /// <summary>Status of a pending confirmation.</summary>
    public enum ConfirmationStatus
    {
        Pending,
        Approved,
        Rejected,
        Expired,
        Cancelled
    }

    /// <summary>Record of a service failover event.</summary>
    public class ServiceFailover
    {
        public string FailoverId { get; set; } = Guid.NewGuid().ToString();
        public ServiceType FailedService { get; set; }
        public ServiceType FallbackService { get; set; }
        public DateTime TriggeredAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime? ResolvedAtUtc { get; set; }
        public string Reason { get; set; } = "";
        public bool IsAutomatic { get; set; } = true;
    }

    /// <summary>Action blocked by safety guardrails.</summary>
    public class BlockedAction
    {
        public string ActionId { get; set; } = Guid.NewGuid().ToString();
        public string ActionType { get; set; } = "";
        public string BlockReason { get; set; } = "";
        public DateTime BlockedAtUtc { get; set; } = DateTime.UtcNow;
        public Dictionary<string, object> AttemptedParameters { get; set; } = new();
    }

    /// <summary>Browser extension connection state.</summary>
    public class ExtensionConnectionState
    {
        public bool IsConnected { get; set; } = false;
        public DateTime? LastHeartbeatUtc { get; set; }
        public int ConnectionCount { get; set; }
        public double AverageLatencyMs { get; set; }
        public int QueuedMessages { get; set; }
    }

    /// <summary>Historical snapshot for trend analysis.</summary>
    public class OrchestrationStateSnapshot
    {
        public DateTime Timestamp { get; set; }
        public int HealthScore { get; set; }
        public double CpuUsage { get; set; }
        public double NetworkThroughput { get; set; }
        public int ActiveDownloads { get; set; }
        public int QueuedDownloads { get; set; }
        public NetworkCondition NetworkCondition { get; set; }
        public int DegradationLevel { get; set; }
        public int ConsecutiveFailures { get; set; }
    }
}
