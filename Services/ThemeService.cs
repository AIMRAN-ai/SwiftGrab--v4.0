using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using WpfColor = System.Windows.Media.Color;
using WpfBrush = System.Windows.Media.Brush;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;
using SwiftGrab.Models;

using Application = System.Windows.Application;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Contract for theme management service.
    /// Enables testability and looser coupling between UI components and theme logic.
    /// </summary>
    public interface IThemeService
    {
        /// <summary>
        /// Gets the current theme mode (Dark/Light/System).
        /// </summary>
        Models.ThemeMode CurrentTheme { get; }

        /// <summary>
        /// Gets the current accent color.
        /// </summary>
        AccentColor CurrentAccent { get; }

        /// <summary>
        /// Gets the current theme rendering style (Acrylic/MahApps/MaterialDesign3).
        /// </summary>
        ThemeRenderStyle CurrentThemeStyle { get; }

        /// <summary>
        /// Gets the current MahApps color theme.
        /// </summary>
        MahAppsColorTheme CurrentMahAppsTheme { get; }

        /// <summary>
        /// Gets whether Acrylic backdrop is currently enabled.
        /// </summary>
        bool AcrylicEnabled { get; }

        /// <summary>
        /// Fired when any theme property changes.
        /// </summary>
        event EventHandler? ThemeChanged;

        /// <summary>
        /// Applies the specified theme mode to the application.
        /// </summary>
        void ApplyTheme(Models.ThemeMode theme);

        /// <summary>
        /// Applies a rendering style and optionally toggles Acrylic.
        /// </summary>
        void ApplyThemeStyle(ThemeRenderStyle style, bool? enableAcrylic = null);

        /// <summary>
        /// Applies a MahApps color theme variant.
        /// </summary>
        void ApplyMahAppsColorTheme(MahAppsColorTheme theme);

        /// <summary>
        /// Applies the specified accent color.
        /// </summary>
        void ApplyAccent(AccentColor accent);

        /// <summary>
        /// Toggles between Light and Dark themes.
        /// </summary>
        void ToggleTheme();

        /// <summary>
        /// Gets the effective theme mode, resolving System to actual system theme.
        /// </summary>
        Models.ThemeMode GetEffectiveTheme();

        /// <summary>
        /// Refreshes theme for all open windows in the application.
        /// Called when theme changes to propagate updates globally.
        /// </summary>
        void RefreshAllOpenWindows();
    }

    /// <summary>
    /// Professional theme management service with Material Design 3 support, persistence, and reactive updates.
    /// 
    /// SOLID Principles:
    /// - Single Responsibility: Handles theme management, persistence, and application of themes
    /// - Open/Closed: Can be extended with new theme types or rendering styles
    /// - Liskov Substitution: Implements IThemeService for interface segregation
    /// - Interface Segregation: IThemeService defines minimal, focused contract
    /// - Dependency Inversion: Depends on IThemeService abstraction; injected via DI
    /// 
    /// Key Features:
    /// - Material Design 3 color system support (primary, secondary, tertiary palettes)
    /// - Multi-platform theme rendering (MahApps, Acrylic backdrop, Material Design 3)
    /// - Persistent theme preferences via SettingsService
    /// - System theme detection with polling support
    /// - Graceful error handling with diagnostics
    /// - Thread-safe resource dictionary updates
    /// </summary>
    public class ThemeService : IThemeService
    {
        public static IThemeService Instance => App.Services.GetRequiredService<IThemeService>();

        public Models.ThemeMode CurrentTheme { get; private set; } = Models.ThemeMode.Dark;
        public AccentColor CurrentAccent { get; private set; } = AccentColor.Teal;
        public ThemeRenderStyle CurrentThemeStyle { get; private set; } = ThemeRenderStyle.Acrylic;
        public MahAppsColorTheme CurrentMahAppsTheme { get; private set; } = MahAppsColorTheme.Blue;
        public bool AcrylicEnabled { get; private set; } = true;

        public event EventHandler? ThemeChanged;

        private readonly SettingsService _settingsService;
        private readonly IAcrylicBackdropService _acrylicService;
        private Models.ThemeMode _cachedSystemTheme = Models.ThemeMode.Dark;

        public ThemeService(SettingsService settingsService, IAcrylicBackdropService acrylicService)
        {
            _settingsService = settingsService;
            _acrylicService = acrylicService;

            // Load theme from settings
            var settings = _settingsService.Settings;
            CurrentTheme = settings.Theme;
            CurrentAccent = settings.AccentColor;
            CurrentThemeStyle = settings.ThemeStyle;
            CurrentMahAppsTheme = settings.MahAppsTheme;
            AcrylicEnabled = settings.EnableAcrylic;

            // Apply current settings to application
            ApplyTheme(CurrentTheme);
        }

        /// <summary>
        /// Applies the specified theme to the application with Material Design 3 support.
        /// Handles resource dictionary updates, MahApps integration, and system theme resolution.
        /// </summary>
        public void ApplyTheme(Models.ThemeMode theme)
        {
            CurrentTheme = theme;
            var effectiveTheme = GetEffectiveTheme();

            var app = Application.Current;
            if (app == null) return;

            try
            {
                // Remove existing theme dictionaries (SwiftGrab + MahApps + Material Design 3)
                RemoveThemeDictionaries(app);

                // Apply SwiftGrab theme
                ApplySwiftGrabThemeDictionary(app, effectiveTheme);

                // Update MahApps theme
                ApplyMahAppsTheme(effectiveTheme, CurrentMahAppsTheme);

                // Apply Material Design 3 if supported
                ApplyMaterialDesign3Resources(app, effectiveTheme);

                // Apply rendering style (Acrylic/MahApps)
                ApplyThemeStyleResources(app);

                // Save setting
                _settingsService.Update(s => s.Theme = theme);

                Debug.WriteLine($"[ThemeService] Applied theme: {theme} (Effective: {effectiveTheme})");

                // Refresh all open windows to apply new theme
                RefreshAllOpenWindows();

                ThemeChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ThemeService] Failed to apply theme: {ex.Message}");
                App.Services.GetService<AppDiagnostics>()?.ReportException("ThemeService.ApplyTheme", ex);
            }
        }

        /// <summary>
        /// Applies rendering style (Acrylic/MahApps) with optional acrylic toggle.
        /// </summary>
        public void ApplyThemeStyle(ThemeRenderStyle style, bool? enableAcrylic = null)
        {
            CurrentThemeStyle = style;
            if (enableAcrylic.HasValue)
            {
                AcrylicEnabled = enableAcrylic.Value;
            }

            var app = Application.Current;
            if (app != null)
            {
                ApplyThemeStyleResources(app);
            }

            _settingsService.Update(s =>
            {
                s.ThemeStyle = style;
                s.EnableAcrylic = AcrylicEnabled;
            });

            Debug.WriteLine($"[ThemeService] Applied theme style: {style}, Acrylic: {AcrylicEnabled}");

            // Refresh all open windows when style changes
            RefreshAllOpenWindows();

            ThemeChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Applies MahApps color theme variant.
        /// </summary>
        public void ApplyMahAppsColorTheme(MahAppsColorTheme theme)
        {
            CurrentMahAppsTheme = theme;

            var effectiveTheme = GetEffectiveTheme();
            ApplyMahAppsTheme(effectiveTheme, CurrentMahAppsTheme);

            _settingsService.Update(s => s.MahAppsTheme = theme);

            Debug.WriteLine($"[ThemeService] Applied MahApps color theme: {theme}");

            // Refresh all open windows when theme changes
            RefreshAllOpenWindows();

            ThemeChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Applies the specified accent color with Material Design 3 tonal variants.
        /// </summary>
        public void ApplyAccent(AccentColor accent)
        {
            CurrentAccent = accent;

            var app = Application.Current;
            if (app == null) return;

            try
            {
                var accentBrush = GetAccentBrush(accent);
                var accentHoverBrush = GetAccentHoverBrush(accent);

                app.Resources["AccentBrush"] = accentBrush;
                app.Resources["AccentHoverBrush"] = accentHoverBrush;

                // Apply Material Design 3 tonal variants
                ApplyMaterialDesign3AccentColors(app, accent);

                _settingsService.Update(s => s.AccentColor = accent);

                // Refresh all open windows when accent changes
                RefreshAllOpenWindows();

                Debug.WriteLine($"[ThemeService] Applied accent color: {accent}");
                ThemeChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ThemeService] Failed to apply accent: {ex.Message}");
                App.Services.GetService<AppDiagnostics>()?.ReportException("ThemeService.ApplyAccent", ex);
            }
        }

        /// <summary>
        /// Toggles between light and dark theme.
        /// </summary>
        public void ToggleTheme()
        {
            var newTheme = CurrentTheme == Models.ThemeMode.Dark ? Models.ThemeMode.Light : Models.ThemeMode.Dark;
            ApplyTheme(newTheme);
        }

        /// <summary>
        /// Gets the effective theme mode, resolving System to actual detected system preference.
        /// </summary>
        public Models.ThemeMode GetEffectiveTheme()
        {
            if (CurrentTheme != Models.ThemeMode.System)
                return CurrentTheme;

            // Use cached system theme; could be updated by polling mechanism
            return _cachedSystemTheme;
        }

        /// <summary>
        /// Removes all SwiftGrab, MahApps, and Material Design 3 theme dictionaries from the app.
        /// Preserves non-theme resources to avoid UI breakage.
        /// </summary>
        private static void RemoveThemeDictionaries(Application app)
        {
            var toRemove = new List<ResourceDictionary>();
            foreach (var dict in app.Resources.MergedDictionaries)
            {
                var source = dict.Source?.ToString() ?? "";
                if (IsThemeDictionary(source))
                {
                    toRemove.Add(dict);
                }
            }

            foreach (var dict in toRemove)
            {
                app.Resources.MergedDictionaries.Remove(dict);
            }
        }

        /// <summary>
        /// Determines if a resource dictionary source is a theme dictionary.
        /// </summary>
        private static bool IsThemeDictionary(string source)
        {
            return source.Contains("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                   source.Contains("LightTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                   source.Contains("Themes/Dark.", StringComparison.OrdinalIgnoreCase) ||
                   source.Contains("Themes/Light.", StringComparison.OrdinalIgnoreCase) ||
                   source.Contains("MaterialDesign3", StringComparison.OrdinalIgnoreCase) ||
                   source.Contains("MahApps") && source.Contains("Themes");
        }

        /// <summary>
        /// Applies the SwiftGrab Light/Dark theme dictionary.
        /// </summary>
        private static void ApplySwiftGrabThemeDictionary(Application app, Models.ThemeMode theme)
        {
            var themePath = theme == Models.ThemeMode.Dark
                ? "Styles/DarkTheme.xaml"
                : "Styles/LightTheme.xaml";

            try
            {
                var themeDict = new ResourceDictionary
                {
                    Source = new Uri(themePath, UriKind.Relative)
                };
                app.Resources.MergedDictionaries.Add(themeDict);
                Debug.WriteLine($"[ThemeService] Loaded SwiftGrab theme: {themePath}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ThemeService] Failed to load SwiftGrab theme: {ex.Message}");
            }
        }

        /// <summary>
        /// Applies Material Design 3 resources if available.
        /// Material Design 3 resources contain both light and dark theme colors and brushes.
        /// The service selects the appropriate color palette based on the current theme mode.
        /// </summary>
        private static void ApplyMaterialDesign3Resources(Application app, Models.ThemeMode theme)
        {
            try
            {
                // Material Design 3 unified resource file contains both light and dark palettes
                const string md3Path = "Styles/MaterialDesign3.xaml";

                // Attempt to load Material Design 3 resources; gracefully skip if not available
                try
                {
                    var md3Dict = new ResourceDictionary
                    {
                        Source = new Uri(md3Path, UriKind.Relative)
                    };
                    app.Resources.MergedDictionaries.Add(md3Dict);
                    Debug.WriteLine($"[ThemeService] Loaded Material Design 3 resources: {md3Path}");
                }
                catch
                {
                    // Material Design 3 resources are optional; silently skip if unavailable
                    Debug.WriteLine($"[ThemeService] Material Design 3 resources not available: {md3Path}");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ThemeService] Exception loading Material Design 3: {ex.Message}");
            }
        }

        /// <summary>
        /// Applies Material Design 3 accent color tonal variants (OnAccent, AccentContainer, etc.).
        /// </summary>
        private static void ApplyMaterialDesign3AccentColors(Application app, AccentColor accent)
        {
            var (primary, onPrimary, primaryContainer, onPrimaryContainer) = GetMaterialDesign3Palette(accent);

            app.Resources["MD3Primary"] = primary;
            app.Resources["MD3OnPrimary"] = onPrimary;
            app.Resources["MD3PrimaryContainer"] = primaryContainer;
            app.Resources["MD3OnPrimaryContainer"] = onPrimaryContainer;

            Debug.WriteLine($"[ThemeService] Applied Material Design 3 accent palette for: {accent}");
        }

        /// <summary>
        /// Applies rendering style resources (Acrylic window/card backgrounds).
        /// Uses the active theme service state for Acrylic toggle, not resource lookup.
        /// </summary>
        private void ApplyThemeStyleResources(Application app)
        {
            try
            {
                // Use Acrylic setting from service state
                var windowBrush = app.TryFindResource(AcrylicEnabled ? "AcrylicWindowBackground" : "BackgroundDark");
                var cardBrush = app.TryFindResource(AcrylicEnabled ? "AcrylicCardBackground" : "BackgroundCard");

                if (windowBrush != null) app.Resources["WindowBackground"] = windowBrush;
                if (cardBrush != null) app.Resources["CardBackground"] = cardBrush;

                // Ensure the flag is accessible to other components
                app.Resources["UseAcrylicStyle"] = AcrylicEnabled;

                Debug.WriteLine($"[ThemeService] Applied theme style resources, Acrylic={AcrylicEnabled}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ThemeService] Error applying theme style resources: {ex.Message}");
            }
        }

        /// <summary>
        /// Applies MahApps Light/Dark theme with specified color accent.
        /// </summary>
        private static void ApplyMahAppsTheme(Models.ThemeMode theme, MahAppsColorTheme colorTheme)
        {
            try
            {
                var app = Application.Current;
                if (app == null) return;

                // Remove existing MahApps themes
                var toRemove = new List<ResourceDictionary>();
                foreach (var dict in app.Resources.MergedDictionaries)
                {
                    var source = dict.Source?.ToString() ?? "";
                    if (source.Contains("MahApps") && source.Contains("Themes"))
                    {
                        toRemove.Add(dict);
                    }
                }
                foreach (var dict in toRemove)
                {
                    app.Resources.MergedDictionaries.Remove(dict);
                }

                // Determine MahApps accent name
                var accentName = colorTheme switch
                {
                    MahAppsColorTheme.Teal => "Teal",
                    MahAppsColorTheme.Green => "Green",
                    MahAppsColorTheme.Purple => "Purple",
                    MahAppsColorTheme.Orange => "Orange",
                    MahAppsColorTheme.Red => "Red",
                    _ => "Blue"
                };

                var themeName = theme == Models.ThemeMode.Dark ? "Dark" : "Light";
                var mahAppsTheme = $"pack://application:,,,/MahApps.Metro;component/Styles/Themes/{themeName}.{accentName}.xaml";

                var mahAppsDict = new ResourceDictionary
                {
                    Source = new Uri(mahAppsTheme, UriKind.Absolute)
                };
                app.Resources.MergedDictionaries.Add(mahAppsDict);

                Debug.WriteLine($"[ThemeService] Applied MahApps theme: {themeName}.{accentName}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ThemeService] Failed to apply MahApps theme: {ex.Message}");
                App.Services.GetService<AppDiagnostics>()?.ReportException("ThemeService.ApplyMahAppsTheme", ex);
            }
        }

        /// <summary>
        /// Gets accent brush for the specified accent color.
        /// </summary>
        private static WpfSolidColorBrush GetAccentBrush(AccentColor accent)
        {
            var color = accent switch
            {
                AccentColor.Teal => WpfColor.FromRgb(0, 212, 170),
                AccentColor.Blue => WpfColor.FromRgb(0, 122, 204),
                AccentColor.Purple => WpfColor.FromRgb(139, 92, 246),
                AccentColor.Orange => WpfColor.FromRgb(255, 159, 67),
                AccentColor.Red => WpfColor.FromRgb(255, 107, 107),
                AccentColor.Green => WpfColor.FromRgb(34, 197, 94),
                AccentColor.Pink => WpfColor.FromRgb(236, 72, 153),
                AccentColor.Amber => WpfColor.FromRgb(245, 158, 11),
                _ => WpfColor.FromRgb(0, 212, 170)
            };
            return new WpfSolidColorBrush(color);
        }

        /// <summary>
        /// Gets hover accent brush for the specified accent color.
        /// </summary>
        private static WpfSolidColorBrush GetAccentHoverBrush(AccentColor accent)
        {
            var color = accent switch
            {
                AccentColor.Teal => WpfColor.FromRgb(0, 232, 187),
                AccentColor.Blue => WpfColor.FromRgb(30, 144, 255),
                AccentColor.Purple => WpfColor.FromRgb(157, 111, 255),
                AccentColor.Orange => WpfColor.FromRgb(255, 177, 100),
                AccentColor.Red => WpfColor.FromRgb(255, 130, 130),
                AccentColor.Green => WpfColor.FromRgb(74, 222, 128),
                AccentColor.Pink => WpfColor.FromRgb(244, 114, 182),
                AccentColor.Amber => WpfColor.FromRgb(251, 191, 36),
                _ => WpfColor.FromRgb(0, 232, 187)
            };
            return new WpfSolidColorBrush(color);
        }

        /// <summary>
        /// Gets Material Design 3 color palette (primary + tonal variants) for the accent color.
        /// Returns (primary, onPrimary, primaryContainer, onPrimaryContainer).
        /// </summary>
        private static (WpfSolidColorBrush, WpfSolidColorBrush, WpfSolidColorBrush, WpfSolidColorBrush) GetMaterialDesign3Palette(AccentColor accent)
        {
            // Material Design 3 palette: base + 40% lighter container + text colors
            var (baseRgb, lighterRgb) = accent switch
            {
                AccentColor.Teal => ((0, 212, 170), (128, 255, 235)),
                AccentColor.Blue => ((0, 122, 204), (179, 229, 252)),
                AccentColor.Purple => ((139, 92, 246), (237, 221, 255)),
                AccentColor.Orange => ((255, 159, 67), (255, 224, 178)),
                AccentColor.Red => ((255, 107, 107), (255, 218, 224)),
                AccentColor.Green => ((34, 197, 94), (176, 245, 188)),
                AccentColor.Pink => ((236, 72, 153), (255, 200, 221)),
                AccentColor.Amber => ((245, 158, 11), (255, 227, 155)),
                _ => ((0, 212, 170), (128, 255, 235))
            };

            var primary = new WpfSolidColorBrush(WpfColor.FromRgb((byte)baseRgb.Item1, (byte)baseRgb.Item2, (byte)baseRgb.Item3));
            var onPrimary = new WpfSolidColorBrush(WpfColor.FromRgb(255, 255, 255));
            var container = new WpfSolidColorBrush(WpfColor.FromRgb((byte)lighterRgb.Item1, (byte)lighterRgb.Item2, (byte)lighterRgb.Item3));
            var onContainer = new WpfSolidColorBrush(WpfColor.FromRgb(0, 0, 0));

            primary.Freeze();
            onPrimary.Freeze();
            container.Freeze();
            onContainer.Freeze();

            return (primary, onPrimary, container, onContainer);
        }

        /// <summary>
        /// Refreshes theme for all open windows in the application.
        /// Called automatically when theme changes to propagate updates globally.
        /// </summary>
        public void RefreshAllOpenWindows()
        {
            try
            {
                var windowManager = App.Services.GetService<IWindowManager>();
                if (windowManager == null)
                    return;

                var allWindows = windowManager.GetAllWindows().ToList();
                foreach (var window in allWindows)
                {
                    // Force window to refresh its bindings
                    if (window is System.Windows.Controls.Control control)
                    {
                        // Update window resources by re-applying current theme
                        control.Dispatcher.Invoke(() =>
                        {
                            // This forces WPF to re-evaluate all dynamic resource bindings
                            control.InvalidateVisual();
                        }, System.Windows.Threading.DispatcherPriority.Normal);
                    }
                }

                Debug.WriteLine($"[ThemeService] Refreshed theme for {allWindows.Count} open windows");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ThemeService] Failed to refresh open windows: {ex.Message}");
            }
        }
    }
}
