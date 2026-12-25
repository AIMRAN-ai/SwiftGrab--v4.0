using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using WpfApplication = System.Windows.Application;

namespace SwiftGrab.Services;

/// <summary>
/// Centralized window manager for coordinating multi-window operations.
/// Handles window registration, focus management, and lifecycle events with thread-safe operations.
/// </summary>
public interface IWindowManager
{
    /// <summary>
    /// Register a window with the manager.
    /// </summary>
    void RegisterWindow(Window window);

    /// <summary>
    /// Unregister a window from the manager.
    /// </summary>
    void UnregisterWindow(Window window);

    /// <summary>
    /// Get the currently active window.
    /// </summary>
    Window? GetActiveWindow();

    /// <summary>
    /// Get all registered windows.
    /// </summary>
    IEnumerable<Window> GetAllWindows();

    /// <summary>
    /// Get all windows of a specific type.
    /// </summary>
    IEnumerable<T> GetWindowsOfType<T>() where T : Window;

    /// <summary>
    /// Activate or focus a specific window.
    /// </summary>
    void ActivateWindow(Window window);

    /// <summary>
    /// Bring all windows to front in order.
    /// </summary>
    void BringAllWindowsToFront();

    /// <summary>
    /// Close all windows except the main window.
    /// </summary>
    void CloseSecondaryWindows();

    /// <summary>
    /// Get the main application window.
    /// </summary>
    Window? GetMainWindow();

    /// <summary>
    /// Event fired when the active window changes.
    /// </summary>
    event EventHandler<Window?>? ActiveWindowChanged;

    /// <summary>
    /// Event fired when a window is registered.
    /// </summary>
    event EventHandler<Window>? WindowRegistered;

    /// <summary>
    /// Event fired when a window is unregistered.
    /// </summary>
    event EventHandler<Window>? WindowUnregistered;
}

/// <summary>
/// Default implementation of IWindowManager.
/// Provides centralized coordination for multiple windows in SwiftGrab.
/// Thread-safe implementation using weak references and lock-based synchronization.
/// </summary>
public class WindowManager : IWindowManager
{
    private readonly List<WeakReference<Window>> _registeredWindows = [];
    private Window? _activeWindow;
    private Window? _mainWindow;
    private readonly object _syncLock = new();

    public event EventHandler<Window?>? ActiveWindowChanged;
    public event EventHandler<Window>? WindowRegistered;
    public event EventHandler<Window>? WindowUnregistered;

    /// <summary>
    /// Register a window with the manager with null-safety and event subscription.
    /// </summary>
    public void RegisterWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        lock (_syncLock)
        {
            // Remove dead references
            _registeredWindows.RemoveAll(wr => !wr.TryGetTarget(out _));

            // Check if already registered
            if (_registeredWindows.Any(wr => wr.TryGetTarget(out var w) && w == window))
                return;

            _registeredWindows.Add(new WeakReference<Window>(window));

            // Set as main window if this is the first registration or if it's the main app window
            if (_mainWindow is null && WpfApplication.Current?.MainWindow == window)
                _mainWindow = window;

            try
            {
                // Subscribe to window events
                window.Activated += Window_Activated;
                window.Closed += Window_Closed;
            }
            catch (Exception ex)
            {
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("WindowManager: Failed to subscribe to window events", ex);
            }

            try
            {
                WindowRegistered?.Invoke(this, window);
            }
            catch (Exception ex)
            {
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("WindowManager: Error in WindowRegistered event handler", ex);
            }
        }
    }

    /// <summary>
    /// Unregister a window from the manager with proper cleanup.
    /// </summary>
    public void UnregisterWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        lock (_syncLock)
        {
            var removed = _registeredWindows.RemoveAll(wr => !wr.TryGetTarget(out var w) || w == window);

            if (removed > 0)
            {
                if (_activeWindow == window)
                {
                    _activeWindow = null;
                    try
                    {
                        ActiveWindowChanged?.Invoke(this, null);
                    }
                    catch (Exception ex)
                    {
                        (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("WindowManager: Error in ActiveWindowChanged event handler", ex);
                    }
                }

                if (_mainWindow == window)
                    _mainWindow = null;

                try
                {
                    window.Activated -= Window_Activated;
                    window.Closed -= Window_Closed;
                }
                catch (Exception ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("WindowManager: Error unsubscribing from window events", ex);
                }

                try
                {
                    WindowUnregistered?.Invoke(this, window);
                }
                catch (Exception ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("WindowManager: Error in WindowUnregistered event handler", ex);
                }
            }
        }
    }

    /// <summary>
    /// Get the currently active window (thread-safe).
    /// </summary>
    public Window? GetActiveWindow()
    {
        lock (_syncLock)
        {
            return _activeWindow;
        }
    }

    /// <summary>
    /// Get all registered windows (thread-safe, with dead reference cleanup).
    /// </summary>
    public IEnumerable<Window> GetAllWindows()
    {
        lock (_syncLock)
        {
            return _registeredWindows
                .Where(wr => wr.TryGetTarget(out _))
                .Select(wr => wr.TryGetTarget(out var w) ? w : null!)
                .Where(w => w is not null)
                .ToList();
        }
    }

    /// <summary>
    /// Get all windows of a specific type (thread-safe).
    /// </summary>
    public IEnumerable<T> GetWindowsOfType<T>() where T : Window
    {
        lock (_syncLock)
        {
            return GetAllWindows()
                .OfType<T>()
                .ToList();
        }
    }

    /// <summary>
    /// Activate or focus a specific window with robust error handling.
    /// </summary>
    public void ActivateWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (!window.IsLoaded)
        {
            (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportWarning("WindowManager", "Cannot activate unloaded window");
            return;
        }

        try
        {
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;

            window.Show();
            window.Focus();
            window.Activate();
        }
        catch (InvalidOperationException ex)
        {
            (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("WindowManager: Invalid operation activating window", ex);
        }
        catch (Exception ex)
        {
            (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("WindowManager: Failed to activate window", ex);
        }
    }

    /// <summary>
    /// Bring all windows to front in order with resilient error handling.
    /// </summary>
    public void BringAllWindowsToFront()
    {
        lock (_syncLock)
        {
            var allWindows = GetAllWindows().ToList();
            foreach (var window in allWindows.OrderBy(w => w.OwnedWindows.Count))
            {
                try
                {
                    if (window.IsLoaded)
                        window.Topmost = true;
                }
                catch (Exception ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("WindowManager: Error setting window topmost state", ex);
                }
            }

            // Reset topmost after brief delay
            try
            {
                WpfApplication.Current?.Dispatcher.BeginInvoke(() =>
                {
                    foreach (var window in allWindows)
                    {
                        try
                        {
                            if (window.IsLoaded)
                                window.Topmost = false;
                        }
                        catch (Exception ex)
                        {
                            (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("WindowManager: Error resetting window topmost state", ex);
                        }
                    }
                }, System.Windows.Threading.DispatcherPriority.Background);
            }
            catch (Exception ex)
            {
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("WindowManager: Error scheduling topmost reset", ex);
            }
        }
    }

    /// <summary>
    /// Close all windows except the main window with resilient error handling.
    /// </summary>
    public void CloseSecondaryWindows()
    {
        lock (_syncLock)
        {
            var allWindows = GetAllWindows().ToList();
            foreach (var window in allWindows)
            {
                if (window != _mainWindow && window != WpfApplication.Current?.MainWindow)
                {
                    try
                    {
                        window.Close();
                    }
                    catch (InvalidOperationException ex)
                    {
                        (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("WindowManager: Invalid operation closing secondary window", ex);
                    }
                    catch (Exception ex)
                    {
                        (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("WindowManager: Error closing secondary window", ex);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Get the main application window (thread-safe).
    /// </summary>
    public Window? GetMainWindow()
    {
        lock (_syncLock)
        {
            return _mainWindow ?? WpfApplication.Current?.MainWindow;
        }
    }

    // Event Handlers

    private void Window_Activated(object? sender, EventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        var window = sender as Window;
        if (window is null)
            return;

        lock (_syncLock)
        {
            if (_activeWindow != window)
            {
                _activeWindow = window;
                try
                {
                    ActiveWindowChanged?.Invoke(this, window);
                }
                catch (Exception ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("WindowManager: Error in ActiveWindowChanged event handler", ex);
                }
            }
        }
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        var window = sender as Window;
        if (window is not null)
        {
            try
            {
                UnregisterWindow(window);
            }
            catch (Exception ex)
            {
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("WindowManager: Error unregistering closed window", ex);
            }
        }
    }
}
