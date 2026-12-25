using System;
using System.Windows;
using System.Diagnostics;
using SwiftGrab.Models;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Window Integration Helper - provides static utilities for windows to integrate with the window manager and focus coordinator.
    /// Simplifies the process of registering windows and handling focus properly in the application.
    /// </summary>
    public static class WindowIntegrationHelper
    {
        /// <summary>
        /// Register a window with the window manager on load.
        /// Call this from your window's OnLoaded or constructor.
        /// </summary>
        public static void RegisterWindow(Window window)
        {
            if (window == null)
                return;

            try
            {
                var windowManager = App.Services.GetService(typeof(IWindowManager)) as IWindowManager;
                if (windowManager != null)
                {
                    windowManager.RegisterWindow(window);
                    Debug.WriteLine($"✓ Window registered with WindowManager: {window.Title}");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"✗ Failed to register window: {ex.Message}");
            }
        }

        /// <summary>
        /// Unregister a window when it closes.
        /// Call this from your window's OnClosing event.
        /// </summary>
        public static void UnregisterWindow(Window window)
        {
            if (window == null)
                return;

            try
            {
                var windowManager = App.Services.GetService(typeof(IWindowManager)) as IWindowManager;
                if (windowManager != null)
                {
                    windowManager.UnregisterWindow(window);
                    Debug.WriteLine($"✓ Window unregistered from WindowManager: {window.Title}");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"✗ Failed to unregister window: {ex.Message}");
            }
        }

        /// <summary>
        /// Focus a window with professional activation.
        /// Call this when you want to bring a window to the front and focus it.
        /// </summary>
        public static void FocusWindow(Window window, bool bringToFront = true)
        {
            if (window == null)
                return;

            try
            {
                var focusCoordinator = App.Services.GetService(typeof(IWindowFocusCoordinator)) as IWindowFocusCoordinator;
                if (focusCoordinator != null)
                {
                    focusCoordinator.FocusWindow(window, bringToFront);
                    Debug.WriteLine($"✓ Window focused: {window.Title}");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"✗ Failed to focus window: {ex.Message}");
            }
        }

        /// <summary>
        /// Apply a theme change with automatic propagation to all open windows.
        /// </summary>
        public static void ApplyTheme(Models.ThemeMode theme)
        {
            try
            {
                var themeService = App.Services.GetService(typeof(IThemeService)) as IThemeService;
                if (themeService != null)
                {
                    themeService.ApplyTheme(theme);
                    Debug.WriteLine($"✓ Theme applied globally: {theme}");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"✗ Failed to apply theme: {ex.Message}");
            }
        }

        /// <summary>
        /// Get the theme settings manager for coordinated theme operations.
        /// </summary>
        public static ThemeSettingsManager? GetThemeSettingsManager()
        {
            try
            {
                // Create on-demand since it's not registered as singleton
                var themeService = App.Services.GetService(typeof(IThemeService)) as IThemeService;
                var settingsService = App.Services.GetService(typeof(SettingsService)) as SettingsService;

                if (themeService != null && settingsService != null)
                {
                    return new ThemeSettingsManager(themeService, settingsService);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"✗ Failed to get ThemeSettingsManager: {ex.Message}");
            }

            return null;
        }

        /// <summary>
        /// Get the window manager instance.
        /// </summary>
        public static IWindowManager? GetWindowManager()
        {
            try
            {
                return App.Services.GetService(typeof(IWindowManager)) as IWindowManager;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"✗ Failed to get IWindowManager: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Get the window focus coordinator instance.
        /// </summary>
        public static IWindowFocusCoordinator? GetFocusCoordinator()
        {
            try
            {
                return App.Services.GetService(typeof(IWindowFocusCoordinator)) as IWindowFocusCoordinator;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"✗ Failed to get IWindowFocusCoordinator: {ex.Message}");
                return null;
            }
        }
    }
}
