using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using WpfApplication = System.Windows.Application;
using WpfBrush = System.Windows.Media.Brush;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;
using WpfColor = System.Windows.Media.Color;
using WpfColors = System.Windows.Media.Colors;

namespace SwiftGrab.Utilities
{
    /// <summary>
    /// Pre-flight validation utility for ResourceDictionaries and critical application resources.
    /// Ensures all required WPF resources are loaded before MainWindow renders, preventing blank UI.
    /// 
    /// Professional Pattern: Defensive resource validation with comprehensive logging and fallback system.
    /// </summary>
    public static class ResourceValidator
    {
        private static bool _validationPerformed;
        private static bool _resourcesValid;
        private static List<string> _missingResources = new();

        /// <summary>
        /// Validates that all critical application resources are loaded and accessible.
        /// Called during App.OnStartup AFTER ServiceProvider is ready but BEFORE MainWindow shows.
        /// </summary>
        public static bool ValidateCriticalResources(out List<string> missingResources)
        {
            missingResources = new List<string>();

            if (_validationPerformed)
            {
                missingResources = _missingResources;
                return _resourcesValid;
            }

            try
            {
                var criticalResources = new[]
                {
                    // Material Design 3 - Surface colors (CRITICAL for MainWindow background)
                    "MD3.Dark.Surface.Brush",
                    "MD3.Dark.Surface.Container.Brush",
                    "MD3.Dark.OnSurface.Brush",
                    "MD3.Dark.OnSurfaceVariant.Brush",

                    // MahApps Theme - Window chrome
                    "MahApps.Brushes.Accent",
                    "MahApps.Brushes.ThemeForeground",

                    // SwiftGrab Custom - Title bar and branding
                    "TitleBarLogoGlow",
                    "TitleBarLogoBorder",
                    "TitleBarBackground",
                    "PremiumLogoFrame",
                    "LogoImageStyle",
                    "LogoBrandingText",
                    "LogoSubtitleStyle",
                    "LogoBadgeStyle",
                    "LogoBadgeTextStyle",

                    // Border and control colors
                    "BorderColor",
                };

                foreach (var resourceKey in criticalResources)
                {
                    try
                    {
                        var resource = WpfApplication.Current.Resources[resourceKey];
                        if (resource == null)
                        {
                            missingResources.Add($"{resourceKey} [NULL]");
                            Debug.WriteLine($"⚠ Resource validation FAILED: {resourceKey} = NULL", "ResourceValidator");
                        }
                        else
                        {
                            Debug.WriteLine($"✓ Resource valid: {resourceKey} ({resource.GetType().Name})", "ResourceValidator");
                        }
                    }
                    catch (Exception ex)
                    {
                        missingResources.Add($"{resourceKey} [ERROR: {ex.Message}]");
                        Debug.WriteLine($"⚠ Resource validation ERROR: {resourceKey} - {ex.Message}", "ResourceValidator");
                    }
                }

                _resourcesValid = missingResources.Count == 0;
                _missingResources = missingResources;
                _validationPerformed = true;

                if (_resourcesValid)
                {
                    Debug.WriteLine("✓ ALL CRITICAL RESOURCES VALIDATED SUCCESSFULLY", "ResourceValidator");
                }
                else
                {
                    Debug.WriteLine($"⚠ {missingResources.Count} resources failed validation - FALLBACK SYSTEM WILL ACTIVATE", "ResourceValidator");
                }

                return _resourcesValid;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"✗ CRITICAL: Resource validation framework failed: {ex.Message}", "ResourceValidator");
                missingResources.Add($"Validation framework error: {ex.Message}");
                _resourcesValid = false;
                _validationPerformed = true;
                return false;
            }
        }

        /// <summary>
        /// Gets a resource with fallback support. Returns fallback if primary resource not found.
        /// </summary>
        public static T? GetResourceWithFallback<T>(string key, T? fallback = default) where T : class
        {
            try
            {
                if (WpfApplication.Current.Resources[key] is T resource)
                {
                    return resource;
                }
                Debug.WriteLine($"⚠ Resource not found, using fallback: {key}", "ResourceValidator");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"⚠ Error retrieving resource {key}: {ex.Message}", "ResourceValidator");
            }

            return fallback;
        }

        /// <summary>
        /// Gets a brush resource with Material Design 3 fallback colors.
        /// Used for critical UI elements to prevent invisible UI.
        /// </summary>
        public static WpfBrush GetBrushWithFallback(string resourceKey, WpfColor? fallbackColor = null)
        {
            try
            {
                if (WpfApplication.Current.Resources[resourceKey] is WpfBrush brush)
                {
                    return brush;
                }
            }
            catch { }

            // Use provided fallback or Material Design 3 dark defaults
            var color = fallbackColor ?? GetMaterialDesign3FallbackColor(resourceKey);
            return new WpfSolidColorBrush(color);
        }

        /// <summary>
        /// Returns Material Design 3 dark mode color based on resource key semantics.
        /// </summary>
        private static WpfColor GetMaterialDesign3FallbackColor(string resourceKey)
        {
            return resourceKey switch
            {
                "MD3.Dark.Surface.Brush" => WpfColor.FromRgb(32, 32, 32),              // Dark surface
                "MD3.Dark.Surface.Container.Brush" => WpfColor.FromRgb(49, 49, 49),   // Slightly lighter
                "MD3.Dark.OnSurface.Brush" => WpfColor.FromRgb(230, 230, 230),        // Light text
                "MD3.Dark.OnSurfaceVariant.Brush" => WpfColor.FromRgb(177, 177, 177), // Medium text
                "TitleBarLogoGlow" => WpfColor.FromArgb(200, 0, 255, 255),             // Cyan glow
                "TitleBarLogoBorder" => WpfColor.FromRgb(100, 100, 100),              // Gray border
                "TitleBarBackground" => WpfColor.FromRgb(40, 40, 40),                 // Dark title bar
                "BorderColor" => WpfColor.FromRgb(80, 80, 80),                        // Dark border
                _ => WpfColor.FromRgb(64, 64, 64)                                      // Generic dark fallback
            };
        }

        /// <summary>
        /// Validates that all merged ResourceDictionaries loaded correctly.
        /// Call this during App startup after all service initialization.
        /// </summary>
        public static void LogResourceDictionaryStatus()
        {
            try
            {
                Debug.WriteLine($"\n╔══════════════════════════════════════════════════════════╗", "ResourceValidator");
                Debug.WriteLine($"║ RESOURCE DICTIONARY VALIDATION REPORT                     ║", "ResourceValidator");
                Debug.WriteLine($"╚══════════════════════════════════════════════════════════╝", "ResourceValidator");

                var resources = WpfApplication.Current.Resources;
                var dictCount = resources.MergedDictionaries.Count;

                Debug.WriteLine($"Merged ResourceDictionaries: {dictCount}", "ResourceValidator");

                for (int i = 0; i < resources.MergedDictionaries.Count; i++)
                {
                    var dict = resources.MergedDictionaries[i];
                    var source = dict.Source?.OriginalString ?? "(internal)";
                    var itemCount = dict.Count;
                    Debug.WriteLine($"  [{i}] {source} ({itemCount} items)", "ResourceValidator");
                }

                Debug.WriteLine($"\nTotal application resources: {resources.Count}", "ResourceValidator");
                Debug.WriteLine($"", "ResourceValidator");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"✗ Error logging resource dictionary status: {ex.Message}", "ResourceValidator");
            }
        }

        /// <summary>
        /// Generates comprehensive diagnostics for debugging resource issues.
        /// </summary>
        public static string GenerateDiagnosticReport()
        {
            var report = new System.Text.StringBuilder();
            report.AppendLine("╔════════════════════════════════════════════════════════════════╗");
            report.AppendLine("║ SWIFTGRAB RESOURCE DIAGNOSTICS REPORT                          ║");
            report.AppendLine("╚════════════════════════════════════════════════════════════════╝");
            report.AppendLine();

            report.AppendLine($"Validation Status: {(_validationPerformed ? "Completed" : "Pending")}");
            report.AppendLine($"Resources Valid: {_resourcesValid}");
            report.AppendLine($"Missing Resources: {_missingResources.Count}");
            report.AppendLine();

            if (_missingResources.Count > 0)
            {
                report.AppendLine("Missing Resources:");
                foreach (var missing in _missingResources)
                {
                    report.AppendLine($"  • {missing}");
                }
                report.AppendLine();
            }

            report.AppendLine("Critical Recommendations:");
            report.AppendLine("  1. Check that all ResourceDictionary files exist in Styles/ folder");
            report.AppendLine("  2. Verify Pack URIs are correct (pack://application:,,,/Styles/...)");
            report.AppendLine("  3. Rebuild project to ensure XAML is compiled");
            report.AppendLine("  4. Check OutputWindow for XAML compilation warnings");
            report.AppendLine("  5. Verify MahApps.Metro and MaterialDesignThemes NuGet packages are installed");

            return report.ToString();
        }
    }
}
