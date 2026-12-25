using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MahApps.Metro.Controls;
using SwiftGrab.Models;
using SwiftGrab.Services;
using ThemeMode = SwiftGrab.Models.ThemeMode;

using Button = System.Windows.Controls.Button;
using Image = System.Windows.Controls.Image;
using MessageBox = System.Windows.MessageBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;

namespace SwiftGrab.Views
{
    public partial class SettingsWindow : MetroWindow
    {
        private readonly SettingsService _settingsService;
        private readonly IThemeService? _themeService;
        private readonly AppIconService _iconService;

        public SettingsWindow()
        {
            InitializeComponent();

            _settingsService = SettingsService.Required;
            _themeService = ThemeService.Instance;
            _iconService = AppIconService.Instance;

            // Register this window with the window manager
            this.Loaded += (s, e) =>
            {
                WindowIntegrationHelper.RegisterWindow(this);
            };

            this.Closing += (s, e) =>
            {
                WindowIntegrationHelper.UnregisterWindow(this);
            };

            // Phase 3: Professional Accessibility Integration
            try
            {
                AccessibilityService.ConfigureControl(this, "Settings Dialog",
                    "Application preferences and configuration window with tabbed interface");
            }
            catch (Exception a11yEx)
            {
                System.Diagnostics.Debug.WriteLine($"? Settings accessibility config failed: {a11yEx.Message}");
            }

            // Phase 3: Apply animation-aware dialog transitions
            this.Loaded += (s, e) =>
            {
                try
                {
                    // Synchronize animations with accessibility settings
                    var profile = AnimationService.GetRecommendedProfile();
                    System.Diagnostics.Debug.WriteLine($"✓ Settings dialog using animation profile: {profile}");
                }
                catch (Exception animEx)
                {
                    System.Diagnostics.Debug.WriteLine($"? Settings animation profile failed: {animEx.Message}");
                }
            };

            LoadSettings();
            LoadIconPreviews();

            // Phase 3: Hook theme change events for reactive updates
            if (_themeService is not null)
            {
                _themeService.ThemeChanged += OnThemeChanged;
            }
        }

        /// <summary>
        /// Reactive theme change handler - updates UI when theme changes.
        /// </summary>
        private void OnThemeChanged(object? sender, EventArgs e)
        {
            System.Diagnostics.Debug.WriteLine("⚡ Theme changed reactively");
            // UI will automatically update via dynamic resources
        }

        private void LoadSettings()
        {
            var settings = _settingsService.Settings;

            // General
            DownloadFolderTextBox.Text = settings.DefaultDownloadFolder;
            StartWithWindowsToggle.IsOn = settings.StartWithWindows;
            MinimizeToTrayToggle.IsOn = settings.MinimizeToTray;
            ShowNotificationsToggle.IsOn = settings.ShowNotifications;

            // Appearance
            DarkThemeRadio.IsChecked = settings.Theme == SwiftGrab.Models.ThemeMode.Dark;
            LightThemeRadio.IsChecked = settings.Theme == SwiftGrab.Models.ThemeMode.Light;
            SystemThemeRadio.IsChecked = settings.Theme == SwiftGrab.Models.ThemeMode.System;
            CompactModeToggle.IsOn = settings.CompactMode;
            AcrylicThemeStyleRadio.IsChecked = settings.ThemeStyle == ThemeRenderStyle.Acrylic;
            MahAppsThemeStyleRadio.IsChecked = settings.ThemeStyle == ThemeRenderStyle.MahApps;
            EnableAcrylicToggle.IsOn = settings.EnableAcrylic;
            MahAppsThemeComboBox.SelectedIndex = (int)settings.MahAppsTheme;
            UpdateCurrentIconIndicator(settings.AppIcon);

            // Load logo preview
            if (!string.IsNullOrEmpty(settings.CustomLogoPath) && File.Exists(settings.CustomLogoPath))
            {
                UpdateLogoPreview(settings.CustomLogoPath);
            }
            else
            {
                UpdateLogoPreview("pack://application:,,,/Assets/Images/SwiftGrab-Logo.png");
            }

            // Downloads
            MaxDownloadsUpDown.Value = settings.MaxSimultaneousDownloads;
            SegmentsUpDown.Value = settings.SegmentsPerDownload;
            MaxSpeedTextBox.Text = settings.MaxDownloadSpeedKBps.ToString();
            AutoStartToggle.IsOn = settings.AutoStartDownloads;

            // YouTube access
            PopulateCookieBrowsers(settings.CookieBrowser);
            CookieProfileTextBox.Text = settings.CookieProfile ?? string.Empty;
            AllowInsecureCertsToggle.IsOn = settings.AllowInsecureCertificates;

            // Torrents
            TorrentPortUpDown.Value = settings.TorrentListenPort;
            EnableDhtToggle.IsOn = settings.EnableDht;
            EnableUpnpToggle.IsOn = settings.EnableUpnp;
            MaxConnectionsUpDown.Value = settings.MaxTorrentConnections;

            // Browser
            EnableBrowserToggle.IsOn = settings.EnableBrowserIntegration;

            // Advanced
            TimeoutUpDown.Value = settings.ConnectionTimeout;
            RetryUpDown.Value = settings.RetryAttempts;
        }

        private void SaveCurrentSettings()
        {
            _settingsService.Update(settings =>
            {
                // General
                settings.DefaultDownloadFolder = DownloadFolderTextBox.Text;
                settings.StartWithWindows = StartWithWindowsToggle.IsOn;
                settings.MinimizeToTray = MinimizeToTrayToggle.IsOn;
                settings.ShowNotifications = ShowNotificationsToggle.IsOn;

                // Appearance
                if (DarkThemeRadio.IsChecked == true) settings.Theme = SwiftGrab.Models.ThemeMode.Dark;
                else if (LightThemeRadio.IsChecked == true) settings.Theme = SwiftGrab.Models.ThemeMode.Light;
                else settings.Theme = SwiftGrab.Models.ThemeMode.System;
                settings.CompactMode = CompactModeToggle.IsOn;
                settings.EnableAcrylic = EnableAcrylicToggle.IsOn;
                settings.ThemeStyle = AcrylicThemeStyleRadio.IsChecked == true
                    ? ThemeRenderStyle.Acrylic
                    : ThemeRenderStyle.MahApps;
                settings.MahAppsTheme = (MahAppsColorTheme)Math.Max(0, MahAppsThemeComboBox.SelectedIndex);

                // Downloads
                settings.MaxSimultaneousDownloads = (int)(MaxDownloadsUpDown.Value ?? 3);
                settings.SegmentsPerDownload = (int)(SegmentsUpDown.Value ?? 8);
                if (int.TryParse(MaxSpeedTextBox.Text, out var speed))
                    settings.MaxDownloadSpeedKBps = speed;
                settings.AutoStartDownloads = AutoStartToggle.IsOn;

                // YouTube access
                settings.CookieBrowser = (CookieBrowserCombo.SelectedItem as CookieBrowserOption)?.Value;
                settings.CookieProfile = string.IsNullOrWhiteSpace(CookieProfileTextBox.Text)
                    ? null
                    : CookieProfileTextBox.Text.Trim();
                settings.AllowInsecureCertificates = AllowInsecureCertsToggle.IsOn;

                // Torrents
                settings.TorrentListenPort = (int)(TorrentPortUpDown.Value ?? 6881);
                settings.EnableDht = EnableDhtToggle.IsOn;
                settings.EnableUpnp = EnableUpnpToggle.IsOn;
                settings.MaxTorrentConnections = (int)(MaxConnectionsUpDown.Value ?? 200);

                // Browser
                settings.EnableBrowserIntegration = EnableBrowserToggle.IsOn;

                // App Icon
                settings.AppIcon = _iconService.CurrentStyle;

                // Advanced
                settings.ConnectionTimeout = (int)(TimeoutUpDown.Value ?? 30);
                settings.RetryAttempts = (int)(RetryUpDown.Value ?? 3);
            });
        }

        private void BrowseDownloadFolder_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Select default download folder",
                SelectedPath = DownloadFolderTextBox.Text,
                ShowNewFolderButton = true
            };

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                DownloadFolderTextBox.Text = dialog.SelectedPath;
            }
        }

        private void ThemeRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
             try
            {
                SwiftGrab.Models.ThemeMode theme;
                if (DarkThemeRadio.IsChecked == true) theme = SwiftGrab.Models.ThemeMode.Dark;
                else if (LightThemeRadio.IsChecked == true) theme = SwiftGrab.Models.ThemeMode.Light;
                else theme = SwiftGrab.Models.ThemeMode.System;

                _themeService?.ApplyTheme(theme);
                _settingsService.Update(s => s.Theme = theme);
                System.Diagnostics.Debug.WriteLine($"✓ Theme applied live: {theme}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"✗ Theme application failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Applies theme rendering style (Acrylic or MahApps) changes live.
        /// Phase 3: Enables instant visual feedback for theme style switching.
        /// </summary>
        private void ThemeStyle_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            try
            {
                var themeStyle = AcrylicThemeStyleRadio.IsChecked == true ? ThemeRenderStyle.Acrylic : ThemeRenderStyle.MahApps;
                _themeService?.ApplyThemeStyle(themeStyle, EnableAcrylicToggle.IsOn);
                _settingsService.Update(s => s.ThemeStyle = themeStyle);
                System.Diagnostics.Debug.WriteLine($"✓ Theme style applied live: {themeStyle}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"✗ Theme style application failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Applies Acrylic backdrop toggle changes live.
        /// Phase 3: Enables instant visual feedback for Acrylic enable/disable.
        /// </summary>
        private void EnableAcrylic_Toggled(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            try
            {
                var themeStyle = AcrylicThemeStyleRadio.IsChecked == true ? ThemeRenderStyle.Acrylic : ThemeRenderStyle.MahApps;
                _themeService?.ApplyThemeStyle(themeStyle, EnableAcrylicToggle.IsOn);
                _settingsService.Update(s => s.EnableAcrylic = EnableAcrylicToggle.IsOn);
                System.Diagnostics.Debug.WriteLine($"✓ Acrylic backdrop applied live: {EnableAcrylicToggle.IsOn}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"✗ Acrylic backdrop application failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Applies MahApps color theme selection changes live.
        /// Phase 3: Enables instant visual feedback for color theme switching.
        /// </summary>
        private void MahAppsTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            try
            {
                var mahAppsTheme = (MahAppsColorTheme)Math.Max(0, MahAppsThemeComboBox.SelectedIndex);
                _themeService?.ApplyMahAppsColorTheme(mahAppsTheme);
                _settingsService.Update(s => s.MahAppsTheme = mahAppsTheme);
                System.Diagnostics.Debug.WriteLine($"✓ MahApps color theme applied live: {mahAppsTheme}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"✗ MahApps color theme application failed: {ex.Message}");
            }
        }

         private void ApplyTheme_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                SwiftGrab.Models.ThemeMode theme;
                if (DarkThemeRadio.IsChecked == true) theme = SwiftGrab.Models.ThemeMode.Dark;
                else if (LightThemeRadio.IsChecked == true) theme = SwiftGrab.Models.ThemeMode.Light;
                else theme = SwiftGrab.Models.ThemeMode.System;

                 // Phase 3: Theme changes are already applied live by event handlers,
                // this button provides explicit re-application if needed
                _themeService?.ApplyTheme(theme);
                _themeService?.ApplyThemeStyle(
                    AcrylicThemeStyleRadio.IsChecked == true ? ThemeRenderStyle.Acrylic : ThemeRenderStyle.MahApps,
                    EnableAcrylicToggle.IsOn);
                _themeService?.ApplyMahAppsColorTheme((MahAppsColorTheme)Math.Max(0, MahAppsThemeComboBox.SelectedIndex));

                System.Diagnostics.Debug.WriteLine($"✓ Theme explicitly applied: {theme}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"✗ Theme application failed: {ex.Message}");
                MessageBox.Show($"Failed to apply theme: {ex.Message}", "Theme Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

         private void AccentColor_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is string colorName)
            {
                if (Enum.TryParse<AccentColor>(colorName, out var accent))
                {
                    _themeService?.ApplyAccent(accent);
                    _settingsService.Update(s => s.AccentColor = accent);
                }
            }
        }

        /// <summary>
        /// Browse and load a custom logo file for the application title bar.
        /// Updates the logo immediately across all open windows.
        /// </summary>
        private void LoadLogoButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new OpenFileDialog
                {
                    Title = "Select Application Logo",
                    Filter = "Image Files (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All Files (*.*)|*.*",
                    CheckFileExists = true,
                    CheckPathExists = true
                };

                if (dialog.ShowDialog() == true)
                {
                    var selectedPath = dialog.FileName;

                    // Validate file exists and is readable
                    if (!File.Exists(selectedPath))
                    {
                        MessageBox.Show("Selected file does not exist.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }

                    // Get the logo manager from DI
                    var logoManager = App.Services?.GetService(typeof(ILogoManager)) as ILogoManager;
                    if (logoManager != null)
                    {
                        // Load the logo and update all windows
                        logoManager.LoadLogoFromFile(selectedPath);

                        // Update preview
                        UpdateLogoPreview(selectedPath);

                        // Save to settings
                        _settingsService.Update(s => s.CustomLogoPath = selectedPath);

                        System.Diagnostics.Debug.WriteLine($"✓ Logo loaded from: {selectedPath}");
                        MessageBox.Show("Logo updated successfully! The new logo will appear in the title bar.", "Success", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"✗ Failed to load logo: {ex.Message}");
                MessageBox.Show($"Failed to load logo: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Reset the logo to the default SwiftGrab branding.
        /// Updates all open windows immediately.
        /// </summary>
        private void ResetLogoButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var logoManager = App.Services?.GetService(typeof(ILogoManager)) as ILogoManager;
                if (logoManager != null)
                {
                    logoManager.ResetToDefaultLogo();

                    // Update preview
                    var defaultLogoUri = new Uri("pack://application:,,,/Assets/Images/SwiftGrab-Logo.png", UriKind.Absolute);
                    UpdateLogoPreview(defaultLogoUri.ToString());

                    // Clear custom path from settings
                    _settingsService.Update(s => s.CustomLogoPath = null);

                    System.Diagnostics.Debug.WriteLine("✓ Logo reset to default");
                    MessageBox.Show("Logo reset to default SwiftGrab branding.", "Success", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"✗ Failed to reset logo: {ex.Message}");
                MessageBox.Show($"Failed to reset logo: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Update the logo preview image in the Settings UI.
        /// </summary>
        private void UpdateLogoPreview(string logoPath)
        {
            try
            {
                if (string.IsNullOrEmpty(logoPath))
                {
                    logoPath = "pack://application:,,,/Assets/Images/SwiftGrab-Logo.png";
                }

                // Check if it's a URI or file path
                Uri logoUri;
                if (logoPath.StartsWith("pack://", StringComparison.OrdinalIgnoreCase))
                {
                    logoUri = new Uri(logoPath, UriKind.Absolute);
                }
                else if (File.Exists(logoPath))
                {
                    logoUri = new Uri(logoPath, UriKind.Absolute);
                }
                else
                {
                    return;
                }

                var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = logoUri;
                bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                bitmap.Freeze();

                LogoPreviewImage.Source = bitmap;
                CurrentLogoPath.Text = string.IsNullOrEmpty(logoPath) || logoPath.StartsWith("pack://") 
                    ? "Default SwiftGrab Logo" 
                    : logoPath;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"✗ Failed to update logo preview: {ex.Message}");
            }
        }

        private void InstallChromeExtension_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var extensionDir = BrowserIntegrationService.GetExtensionDirectory();
                BrowserIntegrationService.ExportExtensionFiles(extensionDir);
                
                // Ask if user wants to open Chrome extensions page
                var result = MessageBox.Show(
                    $"Extension files exported to:\n{extensionDir}\n\n" +
                    "Would you like to open Chrome's extensions page now?\n\n" +
                    "Then:\n" +
                    "1. Enable 'Developer mode' (top-right toggle)\n" +
                    "2. Click 'Load unpacked'\n" +
                    "3. Select the folder shown above",
                    "Chrome Extension", MessageBoxButton.YesNo, MessageBoxImage.Question);
                
                if (result == MessageBoxResult.Yes)
                {
                    BrowserIntegrationService.OpenChromeExtensionsPage();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to export extension: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void InstallEdgeExtension_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var extensionDir = BrowserIntegrationService.GetExtensionDirectory();
                BrowserIntegrationService.ExportExtensionFiles(extensionDir);
                
                // Ask if user wants to open Edge extensions page
                var result = MessageBox.Show(
                    $"Extension files exported to:\n{extensionDir}\n\n" +
                    "Would you like to open Edge's extensions page now?\n\n" +
                    "Then:\n" +
                    "1. Enable 'Developer mode' (left sidebar toggle)\n" +
                    "2. Click 'Load unpacked'\n" +
                    "3. Select the folder shown above",
                    "Edge Extension", MessageBoxButton.YesNo, MessageBoxImage.Question);
                
                if (result == MessageBoxResult.Yes)
                {
                    BrowserIntegrationService.OpenEdgeExtensionsPage();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to export extension: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Handles icon style selection — applies instantly to all windows.
        /// </summary>
        private void AppIconBorder_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is Border border && border.Tag is string styleName
                && Enum.TryParse<AppIconStyle>(styleName, out var style))
            {
                _iconService.ApplyIcon(style);
                UpdateCurrentIconIndicator(style);
                HighlightSelectedIcon(style);
            }
        }

        /// <summary>
        /// Loads PNG previews into the icon picker borders.
        /// </summary>
        private void LoadIconPreviews()
        {
            try
            {
                AquaIconPreview.Source = AppIconService.Instance.GetPreviewSource(AppIconStyle.Aqua);
                SunsetIconPreview.Source = AppIconService.Instance.GetPreviewSource(AppIconStyle.Sunset);
                CosmicIconPreview.Source = AppIconService.Instance.GetPreviewSource(AppIconStyle.Cosmic);
                ClassicIconPreview.Source = AppIconService.Instance.GetPreviewSource(AppIconStyle.Classic);

                HighlightSelectedIcon(_iconService.CurrentStyle);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to load icon previews: {ex.Message}");
            }
        }

        /// <summary>
        /// Highlights the currently selected icon border with the accent color.
        /// </summary>
        private void HighlightSelectedIcon(AppIconStyle style)
        {
            var accentBrush = FindResource("AccentBrush") as System.Windows.Media.Brush
                              ?? System.Windows.Media.Brushes.Cyan;
            var defaultBrush = FindResource("BorderColor") as System.Windows.Media.Brush
                               ?? System.Windows.Media.Brushes.Gray;

            AquaIconBorder.BorderBrush = style == AppIconStyle.Aqua ? accentBrush : defaultBrush;
            SunsetIconBorder.BorderBrush = style == AppIconStyle.Sunset ? accentBrush : defaultBrush;
            CosmicIconBorder.BorderBrush = style == AppIconStyle.Cosmic ? accentBrush : defaultBrush;
            ClassicIconBorder.BorderBrush = style == AppIconStyle.Classic ? accentBrush : defaultBrush;
        }

        /// <summary>
        /// Updates the "Current: [icon] Name" indicator below the picker.
        /// </summary>
        private void UpdateCurrentIconIndicator(AppIconStyle style)
        {
            try
            {
                CurrentIconPreview.Source = AppIconService.Instance.GetPreviewSource(style);
                CurrentIconLabel.Text = style.ToString();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to update icon indicator: {ex.Message}");
            }
        }

        private void ExportSettings_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "JSON files (*.json)|*.json",
                FileName = "swiftgrab_settings.json",
                Title = "Export Settings"
            };

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    _settingsService.ExportTo(dialog.FileName);
                    MessageBox.Show("Settings exported successfully!", "Export", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to export settings: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void ImportSettings_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Filter = "JSON files (*.json)|*.json",
                Title = "Import Settings"
            };

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    if (_settingsService.ImportFrom(dialog.FileName))
                    {
                        LoadSettings();
                        MessageBox.Show("Settings imported successfully!", "Import", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                    else
                    {
                        MessageBox.Show("Failed to import settings. The file may be corrupted.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to import settings: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void ResetSettings_Click(object sender, RoutedEventArgs e)
        {
            var result = MessageBox.Show(
                "Are you sure you want to reset all settings to their default values?",
                "Reset Settings",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

             if (result == MessageBoxResult.Yes)
            {
                _settingsService.Reset();
                LoadSettings();
                _themeService?.ApplyTheme(SwiftGrab.Models.ThemeMode.Dark);
                _themeService?.ApplyAccent(AccentColor.Teal);
                MessageBox.Show("Settings have been reset to defaults.", "Reset", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void SaveSettings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Phase 3: Save all settings (appearance changes already applied live)
                SaveCurrentSettings();

                 // Theme was already applied live by the event handlers,
                // but ensure final consistency on save
                SwiftGrab.Models.ThemeMode theme;
                if (DarkThemeRadio.IsChecked == true) theme = SwiftGrab.Models.ThemeMode.Dark;
                else if (LightThemeRadio.IsChecked == true) theme = SwiftGrab.Models.ThemeMode.Light;
                else theme = SwiftGrab.Models.ThemeMode.System;
                _themeService?.ApplyTheme(theme);

                // Ensure icon style is persisted and re-applied on save
                _iconService.ApplyIcon(_iconService.CurrentStyle);

                MessageBox.Show("Settings saved successfully!", "SwiftGrab", MessageBoxButton.OK, MessageBoxImage.Information);
                Close();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"✗ Settings save failed: {ex.Message}");
                MessageBox.Show($"Failed to save settings: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void OpenExtensionManager_Click(object sender, RoutedEventArgs e)
        {
            var extensionDialog = new BrowserExtensionDialog { Owner = this };
            extensionDialog.ShowDialog();
        }

        /// <summary>
        /// Opens extension pages in all detected browsers.
        /// </summary>
        private async void OpenAllBrowserExtensions_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var extensionManager = new BrowserExtensionManagerService();
                int count = await extensionManager.OpenExtensionInAllBrowsersAsync();

                MessageBox.Show(
                    $"Opened extension pages in {count} browser(s).\n\n" +
                    "In each browser:\n" +
                    "1. Enable 'Developer Mode'\n" +
                    "2. Click 'Load unpacked' or drag the extension folder\n" +
                    "3. Select the SwiftGrab extension folder",
                    "Browsers Opened",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void InstallFirefoxExtension_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var extensionManager = new BrowserExtensionManagerService();
                var browsers = extensionManager.DetectInstalledBrowsers();
                var firefox = browsers.Find(b => b.Type == BrowserExtensionManagerService.BrowserType.Firefox);

                if (firefox != null)
                {
                    extensionManager.OpenExtensionInBrowser(firefox);
                    MessageBox.Show(
                        "Firefox debugging page opened.\n\n" +
                        "To install:\n" +
                        "1. Click 'This Firefox' in the left sidebar\n" +
                        "2. Click 'Load Temporary Add-on'\n" +
                        "3. Select the manifest.json file from the extension folder\n\n" +
                        "Note: Firefox requires signed extensions for permanent install.",
                        "Firefox Extension",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                else
                {
                    MessageBox.Show("Firefox was not detected on this system.", "Firefox Not Found", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void InstallBraveExtension_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var extensionManager = new BrowserExtensionManagerService();
                var browsers = extensionManager.DetectInstalledBrowsers();
                var brave = browsers.Find(b => b.Type == BrowserExtensionManagerService.BrowserType.Brave);

                if (brave != null)
                {
                    extensionManager.OpenExtensionInBrowser(brave);
                    MessageBox.Show(
                        "Brave extensions page opened.\n\n" +
                        "To install:\n" +
                        "1. Enable 'Developer mode' (top-right toggle)\n" +
                        "2. Click 'Load unpacked'\n" +
                        "3. Select the SwiftGrab extension folder",
                        "Brave Extension",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                else
                {
                    MessageBox.Show("Brave browser was not detected on this system.", "Brave Not Found", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
