using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using WpfApplication = System.Windows.Application;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Coordinates window focus behavior across the application.
    /// Ensures that when a user clicks on a background window, it properly receives focus and comes to front.
    /// Implements professional window stacking and activation management.
    /// </summary>
    public interface IWindowFocusCoordinator
    {
        /// <summary>
        /// Initialize the coordinator - should be called during application startup.
        /// </summary>
        void Initialize(IWindowManager windowManager);

        /// <summary>
        /// Manually activate a window with proper focus and z-order handling.
        /// </summary>
        void FocusWindow(Window window, bool bringToFront = true);

        /// <summary>
        /// Deactivate a window gracefully.
        /// </summary>
        void DefocusWindow(Window window);

        /// <summary>
        /// Ensure all open windows are in the correct z-order.
        /// </summary>
        void SyncWindowZOrder();
    }

    /// <summary>
    /// Implementation of window focus coordination with professional behavior.
    /// </summary>
    public class WindowFocusCoordinator : IWindowFocusCoordinator
    {
        private IWindowManager? _windowManager;
        private readonly Dictionary<Window, DateTime> _lastActivationTime = new();
        private readonly object _syncLock = new();
        private bool _isInitialized;

        public void Initialize(IWindowManager windowManager)
        {
            if (_isInitialized)
                return;

            _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));

            // Subscribe to window activation events
            _windowManager.ActiveWindowChanged += OnActiveWindowChanged;
            _windowManager.WindowRegistered += OnWindowRegistered;
            _windowManager.WindowUnregistered += OnWindowUnregistered;

            _isInitialized = true;
            Debug.WriteLine("[WindowFocusCoordinator] Initialized successfully");
        }

        /// <summary>
        /// Focus a window and optionally bring it to the front.
        /// Implements professional window activation with proper timing and z-order management.
        /// </summary>
        public void FocusWindow(Window window, bool bringToFront = true)
        {
            if (window == null || !window.IsLoaded)
                return;

            try
            {
                lock (_syncLock)
                {
                    // Record activation time for deduplication
                    _lastActivationTime[window] = DateTime.UtcNow;
                }

                // Execute on UI thread
                WpfApplication.Current?.Dispatcher.Invoke(() =>
                {
                    try
                    {
                        // Bring window to front if requested
                        if (bringToFront)
                        {
                            window.Topmost = true;
                            System.Threading.Thread.Sleep(50);
                            window.Topmost = false;
                        }

                        // Ensure window is visible and not minimized
                        if (window.WindowState == WindowState.Minimized)
                            window.WindowState = WindowState.Normal;

                        if (window.Visibility != Visibility.Visible)
                            window.Visibility = Visibility.Visible;

                        // Activate and focus
                        window.Activate();
                        window.Focus();

                        Debug.WriteLine($"[WindowFocusCoordinator] Focused window: {window.Title}");
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[WindowFocusCoordinator] Failed to focus window: {ex.Message}");
                    }
                }, System.Windows.Threading.DispatcherPriority.Normal);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[WindowFocusCoordinator] FocusWindow error: {ex.Message}");
            }
        }

        /// <summary>
        /// Gracefully defocus a window.
        /// </summary>
        public void DefocusWindow(Window window)
        {
            if (window == null)
                return;

            try
            {
                WpfApplication.Current?.Dispatcher.Invoke(() =>
                {
                    // Reduce opacity slightly to indicate unfocus (optional)
                    // In practice, MahApps/WPF handles this automatically via themes
                    Debug.WriteLine($"[WindowFocusCoordinator] Defocused window: {window.Title}");
                }, System.Windows.Threading.DispatcherPriority.Normal);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[WindowFocusCoordinator] DefocusWindow error: {ex.Message}");
            }
        }

        /// <summary>
        /// Synchronize z-order of all windows to ensure proper stacking.
        /// </summary>
        public void SyncWindowZOrder()
        {
            if (_windowManager == null)
                return;

            try
            {
                WpfApplication.Current?.Dispatcher.Invoke(() =>
                {
                    var allWindows = _windowManager.GetAllWindows()
                        .OrderByDescending(w => GetWindowActivationTime(w))
                        .ToList();

                    foreach (var window in allWindows)
                    {
                        try
                        {
                            if (window.IsLoaded && window.Visibility == Visibility.Visible)
                            {
                                window.Topmost = true;
                                System.Threading.Thread.Sleep(10);
                                window.Topmost = false;
                            }
                        }
                        catch { }
                    }

                    Debug.WriteLine($"[WindowFocusCoordinator] Z-order synced for {allWindows.Count} windows");
                }, System.Windows.Threading.DispatcherPriority.Background);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[WindowFocusCoordinator] SyncWindowZOrder error: {ex.Message}");
            }
        }

        private DateTime GetWindowActivationTime(Window window)
        {
            lock (_syncLock)
            {
                return _lastActivationTime.TryGetValue(window, out var time) 
                    ? time 
                    : DateTime.MinValue;
            }
        }

        private void OnActiveWindowChanged(object? sender, Window? window)
        {
            if (window != null)
            {
                lock (_syncLock)
                {
                    _lastActivationTime[window] = DateTime.UtcNow;
                }
            }
        }

        private void OnWindowRegistered(object? sender, Window window)
        {
            // Optionally hook additional events for new windows
            Debug.WriteLine($"[WindowFocusCoordinator] Window registered: {window.Title}");
        }

        private void OnWindowUnregistered(object? sender, Window window)
        {
            lock (_syncLock)
            {
                _lastActivationTime.Remove(window);
            }
            Debug.WriteLine($"[WindowFocusCoordinator] Window unregistered: {window.Title}");
        }
    }
}
