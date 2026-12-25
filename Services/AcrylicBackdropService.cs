using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Interop;
using System.Diagnostics;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Provides Acrylic backdrop blur effects for Windows 11+ with graceful Windows 10 fallback.
    /// Implements Win32 P/Invoke for system backdrop APIs with platform version detection.
    /// </summary>
    public interface IAcrylicBackdropService
    {
        /// <summary>
        /// Attempts to apply Acrylic backdrop effect to a window.
        /// Returns true if successful (Windows 11+), false otherwise.
        /// </summary>
        bool TryApplyAcrylicBackdrop(Window window);

        /// <summary>
        /// Gets the current Windows OS version for capability detection.
        /// </summary>
        WindowsVersion GetWindowsVersion();

        /// <summary>
        /// Gets the recommended fallback brush for unsupported platforms.
        /// </summary>
        System.Windows.Media.Brush GetFallbackBrush();
    }

    /// <summary>
    /// Windows OS version detection for capability checks.
    /// </summary>
    public enum WindowsVersion
    {
        Unknown = 0,
        Windows10 = 1,
        Windows11 = 2
    }

    /// <summary>
    /// Implementation of Acrylic backdrop service using Win32 interop.
    /// SOLID Principles:
    /// - Single Responsibility: Only handles backdrop effect application
    /// - Open/Closed: Can be extended with new backdrop types
    /// - Dependency Inversion: Depends on IWindow abstraction (via WPF Window)
    /// </summary>
    public sealed class AcrylicBackdropService : IAcrylicBackdropService
    {
        // Win32 P/Invoke constants and enums
        private const int WM_WINDOWPOSCHANGED = 0x0047;

        // DWM Window Attribute enum for SetWindowAttribute
        private enum DwmWindowAttribute
        {
            DWMWA_USE_IMMERSIVE_DARK_MODE = 20,
            DWMWA_WINDOW_CORNER_PREFERENCE = 33,
            DWMWA_BACKDROP_TYPE = 38
        }

        // Backdrop type enum for Windows 11+
        private enum DwmSystemBackdropType
        {
            DWMSBT_NONE = 0,
            DWMSBT_AUTO = 1,
            DWMSBT_ACRYLIC = 3,
            DWMSBT_MICA = 2
        }

        // Window corner preference enum
        private enum DwmWindowCornerPreference
        {
            DWMWCP_DEFAULT = 0,
            DWMWCP_DONOTROUND = 1,
            DWMWCP_ROUND = 2,
            DWMWCP_ROUNDSMALL = 3
        }

        [DllImport("dwmapi.dll", PreserveSig = false)]
        private static extern void DwmSetWindowAttribute(
            IntPtr hwnd,
            DwmWindowAttribute attribute,
            ref int pvAttribute,
            uint cbAttribute);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetVersionExW(ref OSVERSIONINFOEXW lpVersionInformation);

        [StructLayout(LayoutKind.Sequential)]
        private struct OSVERSIONINFOEXW
        {
            public uint dwOSVersionInfoSize;
            public uint dwMajorVersion;
            public uint dwMinorVersion;
            public uint dwBuildNumber;
            public uint dwPlatformId;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szCSDVersion;
            public ushort wServicePackMajor;
            public ushort wServicePackMinor;
            public ushort wSuiteMask;
            public byte wProductType;
            public byte wReserved;
        }

        private WindowsVersion _cachedVersion = WindowsVersion.Unknown;
        private static readonly System.Windows.Media.Brush FallbackBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(240, 242, 242, 242));

        static AcrylicBackdropService()
        {
            FallbackBrush.Freeze();
        }

        /// <summary>
        /// Attempts to apply Acrylic backdrop effect using DWM APIs.
        /// </summary>
        public bool TryApplyAcrylicBackdrop(Window window)
        {
            if (window == null)
                throw new ArgumentNullException(nameof(window));

            try
            {
                // Only proceed if Windows 11 or later
                if (GetWindowsVersion() != WindowsVersion.Windows11)
                    return false;

                // Get window handle
                var handle = new WindowInteropHelper(window).Handle;
                if (handle == IntPtr.Zero)
                    return false;

                // Apply Acrylic backdrop type
                var backdropType = (int)DwmSystemBackdropType.DWMSBT_ACRYLIC;
                DwmSetWindowAttribute(handle, DwmWindowAttribute.DWMWA_BACKDROP_TYPE, ref backdropType, sizeof(int));

                // Apply rounded corners for modern Windows 11 appearance
                var cornerPreference = (int)DwmWindowCornerPreference.DWMWCP_ROUND;
                DwmSetWindowAttribute(handle, DwmWindowAttribute.DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPreference, sizeof(int));

                Debug.WriteLine("[AcrylicBackdropService] Successfully applied Acrylic backdrop");
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AcrylicBackdropService] Failed to apply Acrylic backdrop: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Detects Windows OS version using GetVersionEx Win32 API.
        /// Caches result for performance (version doesn't change during execution).
        /// </summary>
        public WindowsVersion GetWindowsVersion()
        {
            if (_cachedVersion != WindowsVersion.Unknown)
                return _cachedVersion;

            try
            {
                var osVersionInfo = new OSVERSIONINFOEXW { dwOSVersionInfoSize = (uint)Marshal.SizeOf<OSVERSIONINFOEXW>() };

                if (!GetVersionExW(ref osVersionInfo))
                {
                    Debug.WriteLine("[AcrylicBackdropService] Failed to retrieve Windows version");
                    return _cachedVersion = WindowsVersion.Unknown;
                }

                // Windows 11 = Major 10, Minor 0, Build 22000+
                // Windows 10 = Major 10, Minor 0, Build < 22000
                if (osVersionInfo.dwMajorVersion == 10 && osVersionInfo.dwMinorVersion == 0)
                {
                    _cachedVersion = osVersionInfo.dwBuildNumber >= 22000 ? WindowsVersion.Windows11 : WindowsVersion.Windows10;
                }
                else
                {
                    _cachedVersion = WindowsVersion.Unknown;
                }

                Debug.WriteLine($"[AcrylicBackdropService] Detected Windows version: {_cachedVersion} (Build: {osVersionInfo.dwBuildNumber})");
                return _cachedVersion;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AcrylicBackdropService] Exception detecting Windows version: {ex.Message}");
                return _cachedVersion = WindowsVersion.Unknown;
            }
        }

        /// <summary>
        /// Returns fallback brush for platforms that don't support Acrylic.
        /// Uses semi-transparent white for graceful degradation.
        /// </summary>
        public System.Windows.Media.Brush GetFallbackBrush() => FallbackBrush;
    }
}
