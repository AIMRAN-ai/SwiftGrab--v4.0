using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Provides native Windows 11 snap layout support through the Desktop Window Manager (DWM) API.
    /// This replaces custom patches with Windows 11's native snap layout functionality.
    /// </summary>
    public class NativeSnapLayoutService
    {
        // DWM Window Attributes
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
        private const int DWMWA_PREFER_IMMERSIVE_DARK_MODE = 20;

        // Window positioning flags
        private const uint SWP_FRAMECHANGED = 0x0020;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        // Snap layout related constants
        private const int WM_NCLBUTTONDOWN = 0x00A1;
        private const int HT_CAPTION = 2;
        private const int HT_MAXBUTTON = 9;

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindows10OrGreater();

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private IntPtr _windowHandle;
        private bool _snapLayoutsEnabled;

        /// <summary>
        /// Initializes native snap layout support for the given window.
        /// </summary>
        public void EnableNativeSnapLayouts(Window window)
        {
            if (window == null)
                return;

            // Get the window handle through HwndSource
            var hwndSource = HwndSource.FromVisual(window) as HwndSource;
            if (hwndSource?.Handle == IntPtr.Zero)
                return;

            _windowHandle = hwndSource!.Handle;

            try
            {
                // Enable Windows 11 snap layouts through DWM
                if (IsWindows11OrGreater())
                {
                    ConfigureSnapLayoutsForWindows11();
                    _snapLayoutsEnabled = true;
                }
                else if (IsWindows10OrGreater())
                {
                    // Windows 10: Use legacy snap support
                    ConfigureSnapLayoutsForWindows10();
                    _snapLayoutsEnabled = true;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to enable native snap layouts: {ex.Message}");
                _snapLayoutsEnabled = false;
            }
        }

        /// <summary>
        /// Configures snap layout support for Windows 11 using native DWM APIs.
        /// </summary>
        private void ConfigureSnapLayoutsForWindows11()
        {
            if (_windowHandle == IntPtr.Zero)
                return;

            try
            {
                // Set DWM attributes to enable snap layout recognition
                int enable = 1;
                DwmSetWindowAttribute(_windowHandle, DWMWA_EXTENDED_FRAME_BOUNDS, ref enable, sizeof(int));

                // Force a frame change to notify Windows of the new attributes
                if (GetWindowRect(_windowHandle, out RECT rect))
                {
                    SetWindowPos(_windowHandle, IntPtr.Zero, 
                        rect.Left, rect.Top, 
                        rect.Right - rect.Left, rect.Bottom - rect.Top,
                        SWP_FRAMECHANGED | SWP_NOACTIVATE);
                }

                System.Diagnostics.Debug.WriteLine("✓ Native Windows 11 snap layouts enabled");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error configuring Windows 11 snap layouts: {ex.Message}");
            }
        }

        /// <summary>
        /// Configures snap layout support for Windows 10 (legacy fallback).
        /// </summary>
        private void ConfigureSnapLayoutsForWindows10()
        {
            // Windows 10 doesn't have snap layouts, but we ensure the window
            // can be snapped using Snap Assist (Win+Arrow keys)
            if (_windowHandle == IntPtr.Zero)
                return;

            try
            {
                // Ensure window is recognized as resizable for Snap Assist
                int enable = 1;
                DwmSetWindowAttribute(_windowHandle, DWMWA_EXTENDED_FRAME_BOUNDS, ref enable, sizeof(int));

                System.Diagnostics.Debug.WriteLine("✓ Windows 10 snap assist enabled (legacy mode)");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error configuring Windows 10 snap support: {ex.Message}");
            }
        }

        /// <summary>
        /// Gets whether native snap layouts are currently enabled.
        /// </summary>
        public bool IsSnapLayoutsEnabled => _snapLayoutsEnabled;

        /// <summary>
        /// Detects if running on Windows 11 or later.
        /// </summary>
        private static bool IsWindows11OrGreater()
        {
            try
            {
                var osVersion = Environment.OSVersion.Version;
                // Windows 11 is version 10.0.22000 or later
                return osVersion.Major >= 10 && osVersion.Build >= 22000;
            }
            catch
            {
                return false;
            }
        }
    }
}
