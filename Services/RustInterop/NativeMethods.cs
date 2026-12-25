using System;
using System.Runtime.InteropServices;

namespace SwiftGrab.Services.RustInterop
{
    /// <summary>
    /// Download status matching the Rust engine's DownloadStatus enum.
    /// </summary>
    public enum NativeDownloadStatus : int
    {
        Pending = 0,
        Downloading = 1,
        Paused = 2,
        Completed = 3,
        Failed = 4,
        Canceled = 5,
    }

    /// <summary>
    /// Result code matching the Rust engine's ResultCode enum.
    /// </summary>
    public enum NativeResultCode : int
    {
        Ok = 0,
        InvalidUrl = 1,
        InvalidPath = 2,
        NetworkError = 3,
        DiskError = 4,
        Canceled = 5,
        AlreadyExists = 6,
        NotFound = 7,
        InternalError = 8,
        ChecksumFailed = 9,
        Paused = 10,
        InsufficientDiskSpace = 11,
    }

    /// <summary>
    /// Checksum algorithm selection matching the Rust engine's ChecksumAlgorithm enum.
    /// </summary>
    public enum NativeChecksumAlgorithm : byte
    {
        None = 0,
        Blake3 = 1,
    }

    /// <summary>
    /// Proxy type matching the Rust engine's ProxyType enum.
    /// </summary>
    public enum NativeProxyType : byte
    {
        Http = 0,
        Https = 1,
        Socks5 = 2,
    }

    /// <summary>
    /// Proxy configuration passed to the Rust engine.
    /// Must match the Rust ProxyConfig struct layout exactly.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeProxyConfig
    {
        [MarshalAs(UnmanagedType.U1)]
        public bool Enabled;

        public byte ProxyType;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
        public byte[] AddressBuffer;

        public ushort Port;

        /// <summary>
        /// Sets the proxy address into the fixed-size buffer.
        /// </summary>
        public void SetAddress(string address)
        {
            AddressBuffer ??= new byte[256];
            Array.Clear(AddressBuffer, 0, AddressBuffer.Length);
            if (!string.IsNullOrEmpty(address))
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(address);
                var copyLen = Math.Min(bytes.Length, 255);
                Array.Copy(bytes, AddressBuffer, copyLen);
            }
        }

        /// <summary>
        /// Creates a default (disabled) proxy config.
        /// </summary>
        public static NativeProxyConfig CreateDefault() => new()
        {
            Enabled = false,
            ProxyType = 0,
            AddressBuffer = new byte[256],
            Port = 8080,
        };
    }

    /// <summary>
    /// Download configuration passed to the Rust engine.
    /// Must match the Rust DownloadConfig struct layout exactly.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeDownloadConfig
    {
        public uint SegmentCount;
        public uint SpeedLimitKBps;
        public uint ConnectionTimeoutSecs;
        public uint MaxRetries;
        public uint RetryDelaySecs;

        [MarshalAs(UnmanagedType.U1)]
        public bool OverwriteExisting;

        public byte ChecksumAlgorithm;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 129)]
        public byte[] ExpectedHash;

        /// <summary>
        /// Sets the expected hash into the fixed-size buffer.
        /// </summary>
        public void SetExpectedHash(string hash)
        {
            ExpectedHash ??= new byte[129];
            Array.Clear(ExpectedHash, 0, ExpectedHash.Length);
            if (!string.IsNullOrEmpty(hash))
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(hash);
                var copyLen = Math.Min(bytes.Length, 128);
                Array.Copy(bytes, ExpectedHash, copyLen);
            }
        }

        /// <summary>
        /// Creates a default config with sensible defaults.
        /// </summary>
        public static NativeDownloadConfig CreateDefault() => new()
        {
            SegmentCount = 8,
            SpeedLimitKBps = 0,
            ConnectionTimeoutSecs = 30,
            MaxRetries = 3,
            RetryDelaySecs = 5,
            OverwriteExisting = false,
            ChecksumAlgorithm = 0,
            ExpectedHash = new byte[129],
        };
    }

    /// <summary>
    /// Progress report from the Rust engine.
    /// Must match the Rust DownloadProgress struct layout exactly.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeDownloadProgress
    {
        public ulong Handle;
        public NativeDownloadStatus Status;
        public ulong DownloadedBytes;
        public ulong TotalBytes;
        public ulong SpeedBytesPerSec;
        public uint ActiveSegments;
        [MarshalAs(UnmanagedType.U1)]
        public bool SupportsResume;
    }

    /// <summary>
    /// Extended file info returned from server capability check.
    /// Must match the Rust FileInfo struct layout exactly.
    /// Includes HTTP/2 detection, ETag, Last-Modified, and Content-Type.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeFileInfo
    {
        public ulong ContentLength;

        [MarshalAs(UnmanagedType.U1)]
        public bool SupportsRanges;

        [MarshalAs(UnmanagedType.U1)]
        public bool IsHttp2;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
        public byte[] ETag;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] LastModified;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] ContentType;

        /// <summary>
        /// Extracts the ETag string from the fixed buffer.
        /// </summary>
        public readonly string GetETag() => ExtractString(ETag);

        /// <summary>
        /// Extracts the Last-Modified string from the fixed buffer.
        /// </summary>
        public readonly string GetLastModified() => ExtractString(LastModified);

        /// <summary>
        /// Extracts the Content-Type string from the fixed buffer.
        /// </summary>
        public readonly string GetContentType() => ExtractString(ContentType);

        private static string ExtractString(byte[]? buffer)
        {
            if (buffer is null) return string.Empty;
            int end = Array.IndexOf(buffer, (byte)0);
            if (end < 0) end = buffer.Length;
            return System.Text.Encoding.UTF8.GetString(buffer, 0, end);
        }
    }

    /// <summary>
    /// Engine-wide configuration passed to swiftgrab_init_with_config.
    /// Must match the Rust EngineConfig struct layout exactly.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeEngineConfig
    {
        public uint WorkerThreads;
        public uint DnsCacheTtlSecs;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] UserAgent;

        public NativeProxyConfig Proxy;

        /// <summary>
        /// Sets the user agent into the fixed-size buffer.
        /// </summary>
        public void SetUserAgent(string ua)
        {
            UserAgent ??= new byte[128];
            Array.Clear(UserAgent, 0, UserAgent.Length);
            if (!string.IsNullOrEmpty(ua))
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(ua);
                var copyLen = Math.Min(bytes.Length, 127);
                Array.Copy(bytes, UserAgent, copyLen);
            }
        }

        /// <summary>
        /// Creates a default engine config.
        /// </summary>
        public static NativeEngineConfig CreateDefault()
        {
            var config = new NativeEngineConfig
            {
                WorkerThreads = 0,
                DnsCacheTtlSecs = 300,
                UserAgent = new byte[128],
                Proxy = NativeProxyConfig.CreateDefault(),
            };
            config.SetUserAgent("SwiftGrab/3.0");
            return config;
        }
    }

    /// <summary>
    /// Checksum verification result from the Rust engine.
    /// Must match the Rust ChecksumResult struct layout exactly.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeChecksumResult
    {
        [MarshalAs(UnmanagedType.U1)]
        public bool Verified;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 65)]
        public byte[] ComputedHash;

        /// <summary>
        /// Extracts the computed hash as a hex string.
        /// </summary>
        public readonly string GetComputedHash()
        {
            if (ComputedHash is null) return string.Empty;
            int end = Array.IndexOf(ComputedHash, (byte)0);
            if (end < 0) end = ComputedHash.Length;
            return System.Text.Encoding.UTF8.GetString(ComputedHash, 0, end);
        }
    }

    /// <summary>
    /// Delegate matching the Rust ProgressCallback function pointer type.
    /// </summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void NativeProgressCallback(ref NativeDownloadProgress progress);

    /// <summary>
    /// P/Invoke declarations for the swiftgrab_engine native library.
    /// The DLL name resolves to swiftgrab_engine.dll on Windows.
    /// </summary>
    internal static class NativeMethods
    {
        private const string DllName = "swiftgrab_engine";

        /// <summary>
        /// Initializes the Rust download engine with default settings.
        /// </summary>
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern NativeResultCode swiftgrab_init();

        /// <summary>
        /// Initializes the Rust download engine with custom configuration
        /// (proxy, user agent, worker threads, DNS cache TTL).
        /// </summary>
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern NativeResultCode swiftgrab_init_with_config(ref NativeEngineConfig config);

        /// <summary>
        /// Shuts down the engine and cancels all active downloads.
        /// </summary>
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void swiftgrab_shutdown();

        /// <summary>
        /// Registers a progress callback for all downloads.
        /// </summary>
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void swiftgrab_set_progress_callback(NativeProgressCallback callback);

        /// <summary>
        /// Probes a URL for extended file info (size, range support, HTTP/2, ETag, Content-Type).
        /// </summary>
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern NativeResultCode swiftgrab_check_capabilities(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string url,
            out NativeFileInfo fileInfo);

        /// <summary>
        /// Starts a new download. Returns a handle (> 0) or 0 on failure.
        /// </summary>
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern ulong swiftgrab_start_download(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string url,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string filePath,
            ref NativeDownloadConfig config);

        /// <summary>
        /// Pauses an active download.
        /// </summary>
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern NativeResultCode swiftgrab_pause_download(ulong handle);

        /// <summary>
        /// Resumes a paused download.
        /// </summary>
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern ulong swiftgrab_resume_download(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string url,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string filePath,
            ref NativeDownloadConfig config,
            ulong alreadyDownloaded);

        /// <summary>
        /// Cancels an active download.
        /// </summary>
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern NativeResultCode swiftgrab_cancel_download(ulong handle);

        /// <summary>
        /// Gets the current progress of a download.
        /// </summary>
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern NativeResultCode swiftgrab_get_progress(ulong handle, out NativeDownloadProgress progress);

        /// <summary>
        /// Verifies the integrity of a downloaded file using the specified algorithm.
        /// </summary>
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern NativeResultCode swiftgrab_verify_checksum(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string filePath,
            byte algorithm,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string? expectedHash,
            out NativeChecksumResult result);

        /// <summary>
        /// Computes the BLAKE3 hash of a file.
        /// The outHash pointer must point to a 65-byte buffer.
        /// </summary>
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern NativeResultCode swiftgrab_compute_hash(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string filePath,
            IntPtr outHash);

        /// <summary>
        /// Returns the number of currently active downloads.
        /// </summary>
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint swiftgrab_active_download_count();

        /// <summary>
        /// Returns the engine version string.
        /// The returned pointer is static (process lifetime) — do NOT pass it to swiftgrab_free_string.
        /// </summary>
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr swiftgrab_version();

        /// <summary>
        /// Frees a string previously allocated by the engine.
        /// </summary>
        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void swiftgrab_free_string(IntPtr ptr);
    }
}
