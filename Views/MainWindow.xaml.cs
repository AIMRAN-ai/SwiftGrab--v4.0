using System;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Diagnostics;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Diagnostics;
using MahApps.Metro.Controls;
using SwiftGrab.ViewModels;
using SwiftGrab.Services;

using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;
using ListBox = System.Windows.Controls.ListBox;
using ListBoxItem = System.Windows.Controls.ListBoxItem;

namespace SwiftGrab.Views
{
    public partial class MainWindow : MetroWindow
    {
        private bool _allowClose;
        private bool _closing;
        private NativeSnapLayoutService? _snapLayoutService;
        private System.Windows.Threading.DispatcherTimer? _refreshTimer;

        public MainWindow(MainViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel ?? throw new ArgumentNullException(nameof(viewModel));

            // Add binding error detection to catch XAML binding issues early
            PresentationTraceSources.DataBindingSource.Listeners.Add(new BindingErrorTraceListener());
            PresentationTraceSources.DataBindingSource.Switch.Level = System.Diagnostics.SourceLevels.Error;

            SourceInitialized += OnSourceInitialized;
            Loaded += OnLoaded;
            Closing += OnClosing;

            // Enable drag-and-drop
            AllowDrop = true;
            DragEnter += OnDragEnter;
            DragOver += OnDragOver;
            Drop += OnDrop;

            // ???????????????????????????????????????????????????????????????????????????????
            // DESIGN-TIME SAFE: Defer service subscriptions to Loaded event
            // This prevents Designer errors when services are not available at design-time
            // ???????????????????????????????????????????????????????????????????????????????
            // Service subscriptions now happen in OnLoaded() instead of constructor
            // This ensures the window can be designed/previewed without runtime services
        }

        /// <summary>
        /// Custom trace listener to capture XAML binding errors and log them for debugging.
        /// </summary>
        private class BindingErrorTraceListener : System.Diagnostics.TraceListener
        {
            private static int _bindingErrorCount = 0;

            public override void Write(string? message)
            {
                // Ignore
            }

            public override void WriteLine(string? message)
            {
                if (!string.IsNullOrEmpty(message))
                {
                    _bindingErrorCount++;
                    System.Diagnostics.Debug.WriteLine($"[BINDING ERROR #{_bindingErrorCount}] {message}");

                    // Log to file as well
                    try
                    {
                        var logPath = Path.Combine(App.AppDataDirectory, "binding_errors.log");
                        File.AppendAllText(logPath, 
                            $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [BINDING ERROR #{_bindingErrorCount}] {message}\n");
                    }
                    catch
                    {
                        // Ignore logging failures
                    }
                }
            }
        }

        /// <summary>
        /// Initializes native Windows 11 snap layout support during window initialization.
        /// This replaces the custom WndProc patch with Windows' native snap layout functionality.
        /// </summary>
        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            try
            {
                // Initialize native snap layout service for Windows 11/10
                _snapLayoutService = new NativeSnapLayoutService();
                _snapLayoutService.EnableNativeSnapLayouts(this);

                if (_snapLayoutService.IsSnapLayoutsEnabled)
                {
                    System.Diagnostics.Debug.WriteLine("? Native snap layouts initialized successfully");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"? Failed to initialize native snap layouts: {ex.Message}");
            }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            // ???????????????????????????????????????????????????????????????????????????????
            // DESIGN-TIME SAFE: Service subscriptions deferred from constructor
            // Now that window is fully initialized, subscribe to dynamic services
            // ???????????????????????????????????????????????????????????????????????????????

            // Subscribe to dynamic logo changes for real-time title bar updates
            try
            {
                var logoManager = App.Services?.GetService(typeof(ILogoManager)) as ILogoManager;
                if (logoManager is not null)
                {
                    logoManager.LogoChanged += OnLogoChanged;
                    System.Diagnostics.Debug.WriteLine($"? MainWindow subscribed to LogoManager.LogoChanged");
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine($"? LogoManager not available");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"? Failed to subscribe to logo changes: {ex.Message}");
            }

            // Subscribe to icon changes for live title bar synchronization
            try
            {
                var iconService = Services.AppIconService.Instance;
                if (iconService is not null)
                {
                    iconService.IconChanged += OnAppIconChanged;
                    System.Diagnostics.Debug.WriteLine($"? MainWindow subscribed to AppIconService.IconChanged");
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine($"? AppIconService not available");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"? Failed to subscribe to icon changes: {ex.Message}");
            }

            WindowState = WindowState.Normal;
            Visibility = Visibility.Visible;
            Activate();

            // Register this window with the window manager for focus coordination
             try
            {
                var windowManager = SwiftGrab.App.Services!.GetService(typeof(IWindowManager)) as IWindowManager;
                windowManager?.RegisterWindow(this);
                if (windowManager != null)
                {
                    System.Diagnostics.Debug.WriteLine("? MainWindow registered with WindowManager");
                }
            }
            catch (Exception wmEx)
            {
                System.Diagnostics.Debug.WriteLine($"? Failed to register MainWindow with WindowManager: {wmEx.Message}");
            }

            // Phase 3: Professional Accessibility & Animation Coordination
            // Initialize accessibility first to ensure WCAG-compliant behavior from startup
            try
            {
                AccessibilityService.Initialize();
                AccessibilityService.ConfigureControl(this, "SwiftGrab Main Window", 
                    "Primary application window for download management and content discovery");
                System.Diagnostics.Debug.WriteLine("? AccessibilityService initialized");
            }
            catch (Exception a11yEx)
            {
                System.Diagnostics.Debug.WriteLine($"? AccessibilityService init failed: {a11yEx.Message}");
            }

            // Initialize animation service with accessibility synchronization
            try
            {
                AnimationService.Initialize();
                System.Diagnostics.Debug.WriteLine("? AnimationService initialized and synced with accessibility");
            }
            catch (Exception animEx)
            {
                System.Diagnostics.Debug.WriteLine($"? AnimationService init failed: {animEx.Message}");
            }

             // Phase 3: UI Enhancement - Apply Acrylic Backdrop (Windows 11 with fallback)
             try
            {
                var acrylicService = SwiftGrab.App.Services!.GetService(typeof(Services.IAcrylicBackdropService)) as Services.IAcrylicBackdropService;

                if (acrylicService != null && acrylicService.TryApplyAcrylicBackdrop(this))
                {
                    System.Diagnostics.Debug.WriteLine("? Acrylic backdrop applied successfully");
                }
                else
                {
                    // Fallback: Use Material Design 3 surface color (already set at App startup)
                    System.Diagnostics.Debug.WriteLine("? Acrylic not supported on this system; using fallback brush");
                }
            }
            catch (Exception acrylicEx)
            {
                System.Diagnostics.Debug.WriteLine($"? Acrylic initialization failed (non-critical): {acrylicEx.Message}");
            }

            // Initialize AI Intelligence Engine � the brain of SwiftGrab
            InitializeAIEngine();

            // Apply the saved app icon style on startup
            try
            {
                var savedStyle = Services.SettingsService.CurrentSettings.AppIcon;
                Icon = Services.AppIconService.Instance.GetIconSource(savedStyle);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to apply saved icon: {ex.Message}");
            }

             // Phase 3: UI Enhancement - Theme already applied synchronously at App startup
             // OnLoaded just subscribes to theme change events for reactive updates
             try
            {
                var themeService = SwiftGrab.App.Services!.GetService(typeof(Services.IThemeService)) as Services.IThemeService
                    ?? Services.ThemeService.Instance;

                if (themeService is not null)
                {
                    // Hook theme change event for reactive updates
                    themeService.ThemeChanged += (s, args) =>
                    {
                        System.Diagnostics.Debug.WriteLine("? Theme changed reactively in MainWindow");
                    };

                    System.Diagnostics.Debug.WriteLine($"? MainWindow subscribed to theme changes (Current: {themeService.CurrentTheme})");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"? Failed to subscribe to theme changes: {ex.Message}");
            }

            // Initialize UI refresh timer for real-time updates of download speed, size, and ETA in the main DataGrid.
            // This ensures that users see live progress updates without having to open the detailed download window.
            try
            {
                _refreshTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(250)  // Match ActiveDownloadWindow refresh rate for consistency
                };
                _refreshTimer.Tick += MainWindow_RefreshTimer_Tick;
                _refreshTimer.Start();
                System.Diagnostics.Debug.WriteLine("? MainWindow refresh timer started (250ms interval)");
            }
            catch (Exception timerEx)
            {
                System.Diagnostics.Debug.WriteLine($"? Failed to initialize refresh timer: {timerEx.Message}");
            }
        }

        /// <summary>
        /// Reacts to app icon changes and updates the title bar brand image in real time.
        /// Phase 3: Enables live synchronization between Settings icon selection and title bar branding.
        /// </summary>
        private void OnAppIconChanged(object? sender, Models.AppIconStyle style)
        {
            try
            {
                if (TitleBarBrandImage is null)
                {
                    System.Diagnostics.Debug.WriteLine("TitleBarBrandImage element not found");
                    return;
                }

                // For now, use the same PNG preview image; this can be extended to style-specific brand images
                // (e.g., /Assets/Images/Brand_Aqua.png, /Assets/Images/Brand_Sunset.png, etc.)
                var previewUri = GetBrandImageUri(style);
                TitleBarBrandImage.Source = new System.Windows.Media.Imaging.BitmapImage(previewUri);
                System.Diagnostics.Debug.WriteLine($"? Title bar brand image updated to style: {style}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to update title bar icon: {ex.Message}");
            }
        }

        /// <summary>
        /// Handles real-time logo changes from the LogoManager.
        /// Updates the title bar logo immediately when user changes it in Settings.
        /// </summary>
        private void OnLogoChanged(object? sender, Services.LogoChangedEventArgs e)
        {
            try
            {
                if (TitleBarBrandImage is null)
                {
                    System.Diagnostics.Debug.WriteLine("? TitleBarBrandImage element not found for logo update");
                    return;
                }

                var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = e.NewLogoUri;
                bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                bitmap.Freeze();

                TitleBarBrandImage.Source = bitmap;
                System.Diagnostics.Debug.WriteLine($"? Title bar logo updated: {e.StyleIdentifier}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"? Failed to update title bar logo: {ex.Message}");
                }
            }

            /// <summary>
        /// Returns the URI for the brand image corresponding to the icon style.
        /// Phase 3: Supports style-specific brand images when available.
        /// </summary>
        private static Uri GetBrandImageUri(Models.AppIconStyle style)
        {
            // Currently uses the standard logo for all styles; can be extended to support style-specific images
            return new Uri("pack://application:,,,/Assets/Images/SwiftGrab-Logo.png", UriKind.Absolute);
        }

        /// <summary>
        /// Restores the window from system tray.
        /// </summary>
        public void RestoreFromTray()
        {
            Show();
            WindowState = WindowState.Normal;
            Visibility = Visibility.Visible;
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
        }

        /// <summary>
        /// Initializes the AI Intelligence Engine and wires UI responsiveness monitoring.
        /// </summary>
        private void InitializeAIEngine()
        {
            try
            {
                var aiEngine = Services.SwiftGrabAIEngine.Instance;

                // Subscribe to UI throttle changes � AI controls how fast we update the UI
                aiEngine.UIThrottleChanged += (_, throttleMs) =>
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[AI] UI throttle adjusted to {throttleMs}ms (health: {aiEngine.SystemHealthScore}%)");
                };

                // Subscribe to AI actions for diagnostics
                aiEngine.ActionTaken += (_, action) =>
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[AI] {action.Severity}: {action.Action} � {action.Reason}");
                };

                // Log health score changes
                aiEngine.HealthScoreChanged += (_, score) =>
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[AI] Health score: {score}% | {aiEngine.GetStatusSummary()}");
                };

                // Initialize bridge orchestrator for extension communication
                _ = Services.AIBridgeOrchestrator.Instance;

                // Initialize torrent strategy
                _ = Services.AITorrentStrategy.Instance;

                System.Diagnostics.Debug.WriteLine("[AI] SwiftGrab AI Engine initialized");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AI] Engine init failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Allows the window to fully close (called on application exit).
        /// </summary>
        public void AllowClose()
        {
            _allowClose = true;
        }

        /// <summary>
        /// Refresh timer tick - periodically updates all visible download items from the underlying model.
        /// This ensures the main DataGrid shows real-time speed, size, ETA, and progress without user interaction.
        /// Interval: 250ms (matches ActiveDownloadWindow for consistency).
        /// </summary>
        private void MainWindow_RefreshTimer_Tick(object? sender, EventArgs e)
        {
            try
            {
                if (DataContext is not MainViewModel vm)
                    return;

                // Refresh all visible download items to reflect model changes made by background threads
                foreach (var item in vm.Downloads)
                {
                    item.RefreshFromModel();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"? RefreshTimer_Tick error: {ex.Message}");
            }
        }

        private async void OnClosing(object? sender, CancelEventArgs e)
        {
            if (!_allowClose && DataContext is MainViewModel closingVm)
            {
                e.Cancel = true;
                if (_closing) return;
                _closing = true;
                IsEnabled = false;
                await Task.Yield();
                await closingVm.ShutdownAsync();
                _allowClose = true;
                Close();
                return;
            }
            // Stop the refresh timer to prevent continued polling after close
            if (_refreshTimer != null)
            {
                _refreshTimer.Stop();
                _refreshTimer = null;
            }

            // Save download history before closing
            if (DataContext is MainViewModel vm)
            {
                vm.SaveDownloadHistory();
            }

            // Unregister this window from the window manager
            try
            {
                var windowManager = SwiftGrab.App.Services.GetService(typeof(IWindowManager)) as IWindowManager;
                if (windowManager != null)
                {
                    windowManager.UnregisterWindow(this);
                    System.Diagnostics.Debug.WriteLine("? MainWindow unregistered from WindowManager");
                }
            }
            catch (Exception wmEx)
            {
                System.Diagnostics.Debug.WriteLine($"? Failed to unregister MainWindow from WindowManager: {wmEx.Message}");
            }

        }

        // ?? Menu / Toolbar handlers ?????????????????????????????????

        private void AddUrl_Click(object sender, RoutedEventArgs e)
        {
            var addUrlDialog = new AddUrlDialog { Owner = this, Title = "Add Video URL" };
            addUrlDialog.ShowDialog();

            if (!addUrlDialog.DialogResultOk || string.IsNullOrWhiteSpace(addUrlDialog.Url))
                return;

            if (DownloadManager.IsTorrentSource(addUrlDialog.Url))
            {
                (DataContext as MainViewModel)?.AddTorrentFile(addUrlDialog.Url, addUrlDialog.SavePath);
                return;
            }

            if (addUrlDialog.IsVideoUrl)
            {
                HandleVideoDownload(addUrlDialog.Url, addUrlDialog.SavePath);
                return;
            }

            var fileInfoDialog = new DownloadFileInfoDialog(addUrlDialog.Url, addUrlDialog.SavePath) { Owner = this };
            fileInfoDialog.ShowDialog();

            if (fileInfoDialog.DialogResultOk && DataContext is MainViewModel vm)
            {
                vm.AddDownloadFromUrl(
                    fileInfoDialog.Url,
                    fileInfoDialog.SavePath,
                    fileInfoDialog.SelectedCategory,
                    fileInfoDialog.Description,
                    fileInfoDialog.StartImmediately,
                    addUrlDialog.Username,
                    addUrlDialog.Password);

                if (fileInfoDialog.StartImmediately && vm.SelectedItem != null)
                {
                    var activeWindow = new ActiveDownloadWindow(vm.SelectedItem) { Owner = this };
                    activeWindow.Show();
                }
            }
        }

        private void AddVideoUrl_Click(object sender, RoutedEventArgs e)
        {
            var addUrlDialog = new AddUrlDialog { Owner = this };
            addUrlDialog.ShowDialog();

            if (!addUrlDialog.DialogResultOk || string.IsNullOrWhiteSpace(addUrlDialog.Url))
                return;

            if (DownloadManager.IsTorrentSource(addUrlDialog.Url))
                (DataContext as MainViewModel)?.AddTorrentFile(addUrlDialog.Url, addUrlDialog.SavePath);
            else
                HandleVideoDownload(addUrlDialog.Url, addUrlDialog.SavePath);
        }

        private void HandleVideoDownload(string videoUrl, string? directory = null)
        {
            var videoDialog = new VideoResolutionDialog(videoUrl, directory) { Owner = this };
            videoDialog.ShowDialog();

            if (videoDialog.DialogResultOk &&
                videoDialog.SelectedVideoFormat != null &&
                videoDialog.VideoInfo != null &&
                DataContext is MainViewModel vm)
            {
                vm.AddVideoDownload(
                    videoDialog.VideoInfo,
                    videoDialog.SelectedVideoFormat,
                    videoDialog.SavePath,
                    videoDialog.AudioFormatId);
            }
        }

        private void BatchDownload_Click(object sender, RoutedEventArgs e)
        {
            var batchDialog = new BatchDownloadDialog { Owner = this };
            batchDialog.ShowDialog();

            if (!batchDialog.DialogResultOk || batchDialog.Urls.Count == 0)
                return;

            if (DataContext is not MainViewModel vm)
                return;

            foreach (var videoUrl in batchDialog.VideoUrls)
            {
                vm.AddVideoDownloadFromUrl(videoUrl, batchDialog.SavePath);
            }

            foreach (var fileUrl in batchDialog.FileUrls)
            {
                vm.AddDownloadFromUrl(fileUrl, batchDialog.SavePath);
            }

            vm.Status = $"Added {batchDialog.Urls.Count} downloads to queue";
        }

        private void AddTorrent_Click(object sender, RoutedEventArgs e)
        {
            var openFileDialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Torrent files (*.torrent)|*.torrent|All files (*.*)|*.*",
                Title = "Select Torrent File"
            };

            if (openFileDialog.ShowDialog() == true && DataContext is MainViewModel vm)
            {
                vm.AddTorrentFile(openFileDialog.FileName);
            }
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            var settingsWindow = new SettingsWindow { Owner = this };
            settingsWindow.ShowDialog();
        }

        private void BrowserIntegration_Click(object sender, RoutedEventArgs e)
        {
            ExtensionManager_Click(sender, e);
        }

        private void About_Click(object sender, RoutedEventArgs e)
        {
            MessageBox.Show(
                "SwiftGrab Download Manager\n" +
                "Version 2.0.0\n\n" +
                "Enterprise-grade download manager with:\n" +
                "� Multi-segment accelerated downloads\n" +
                "� YouTube & video platform support\n" +
                "� Batch downloads\n" +
                "� Browser integration\n" +
                "� Torrent support\n" +
                "� Queue management\n\n" +
                "� 2025 ABDULLAH IMRAN",
                "About SwiftGrab",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void AboutDeveloper_Click(object sender, RoutedEventArgs e)
        {
            var aboutDeveloperDialog = new AboutDeveloperDialog { Owner = this };
            aboutDeveloperDialog.ShowDialog();
        }

        private void ExtensionManager_Click(object sender, RoutedEventArgs e)
        {
            var extensionDialog = new BrowserExtensionDialog { Owner = this };
            extensionDialog.ShowDialog();
        }

        private void Innovations_Click(object sender, RoutedEventArgs e)
        {
            var innovationsDialog = new InnovationsDialog { Owner = this };
            innovationsDialog.ShowDialog();
        }

        private void ShowActiveDownload_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel vm && vm.SelectedItem != null)
            {
                var activeWindow = new ActiveDownloadWindow(vm.SelectedItem) { Owner = this };
                activeWindow.Show();
            }
        }

        private void StartQueue_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel vm)
            {
                vm.StartQueueCommand.Execute(null);
            }
        }

        private void StopQueue_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel vm)
            {
                vm.StopQueueCommand.Execute(null);
            }
        }

        private void Exit_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void CategoryListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ListBox listBox &&
                listBox.SelectedItem is ListBoxItem item &&
                DataContext is MainViewModel vm)
            {
                var category = item.Tag?.ToString() ?? "All";
                vm.FilterByCategory(category);
            }
        }

        /// <summary>
        /// Handles search box text changes in the title bar � filters the downloads list in real-time.
        /// </summary>
        private void TitleBarSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (DataContext is MainViewModel vm && sender is System.Windows.Controls.TextBox textBox)
            {
                vm.FilterBySearchText(textBox.Text);
            }
        }

        /// <summary>
        /// Opens the context menu for title bar menu buttons on left-click (Windows 11 flyout style).
        /// </summary>
        private void OpenTitleBarMenu(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button button && button.ContextMenu != null)
            {
                button.ContextMenu.PlacementTarget = button;
                button.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                button.ContextMenu.IsOpen = true;
            }
        }

        private void DownloadsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (DataContext is MainViewModel vm && vm.SelectedItem != null)
            {
                var activeWindow = new ActiveDownloadWindow(vm.SelectedItem) { Owner = this };
                activeWindow.Show();
            }
        }

        // ?? Notification Action Button ?????????????????????????????????????

        private void NotificationAction_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is ToastAction action)
            {
                if (action.Parent is ToastNotification notification)
                {
                    NotificationService.Instance.PerformAction(notification, action.ActionName);
                }
            }
        }

        // ?? Download Action Buttons ??????????????????????????????????????

        private void PauseDownload_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is DownloadItemViewModel vm)
            {
                var mainVm = DataContext as MainViewModel;
                if (mainVm != null)
                {
                    mainVm.SelectedItem = vm;
                    mainVm.PauseSelectedCommand.Execute(null);
                }
            }
        }

        private void ResumeDownload_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is DownloadItemViewModel vm)
            {
                var mainVm = DataContext as MainViewModel;
                if (mainVm != null)
                {
                    mainVm.SelectedItem = vm;
                    mainVm.StartDownloadCommand.Execute(null);
                }
            }
        }

        private void CancelDownload_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is DownloadItemViewModel vm)
            {
                var mainVm = DataContext as MainViewModel;
                if (mainVm != null)
                {
                    mainVm.SelectedItem = vm;
                    _ = mainVm.CancelAsync(vm);
                }
            }
        }

        private void OpenDownload_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is DownloadItemViewModel vm)
            {
                if (!string.IsNullOrEmpty(vm.FilePath) && System.IO.File.Exists(vm.FilePath))
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo { FileName = vm.FilePath, UseShellExecute = true });
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Failed to open file: {ex.Message}");
                    }
                }
            }
        }

        private void OpenDownloadFolder_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is DownloadItemViewModel vm)
            {
                if (!string.IsNullOrEmpty(vm.FilePath))
                {
                    try
                    {
                        var dir = Path.GetDirectoryName(vm.FilePath);
                        if (!string.IsNullOrEmpty(dir))
                        {
                            Process.Start("explorer.exe", $"/select,\"{vm.FilePath}\"");
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Failed to open folder: {ex.Message}");
                    }
                }
            }
        }

        private void RemoveDownload_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is DownloadItemViewModel vm)
            {
                var mainVm = DataContext as MainViewModel;
                if (mainVm != null && mainVm.Downloads.Remove(vm))
                {
                    _ = mainVm.CancelAsync(vm);
                    mainVm.Status = $"Removed: {vm.FileName}";
                }
            }
        }

        // ?? Drag & Drop Support ??????????????????????????????????????

        private void OnDragEnter(object sender, System.Windows.DragEventArgs e)
        {
            e.Effects = GetDropEffect(e);
            e.Handled = true;
        }

        private void OnDragOver(object sender, System.Windows.DragEventArgs e)
        {
            e.Effects = GetDropEffect(e);
            e.Handled = true;
        }

        private static System.Windows.DragDropEffects GetDropEffect(System.Windows.DragEventArgs e)
        {
            if (e.Data.GetDataPresent(System.Windows.DataFormats.Text) || e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
                return System.Windows.DragDropEffects.Copy;
            return System.Windows.DragDropEffects.None;
        }

        private void OnDrop(object sender, System.Windows.DragEventArgs e)
        {
            if (DataContext is not MainViewModel vm)
                return;

            // Handle dropped text (URLs)
            if (e.Data.GetDataPresent(System.Windows.DataFormats.Text))
            {
                var text = e.Data.GetData(System.Windows.DataFormats.Text) as string;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    foreach (var line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        HandleActivation(line.Trim());
                    }
                }
            }

            // Handle dropped files (.torrent files)
            if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
            {
                var files = e.Data.GetData(System.Windows.DataFormats.FileDrop) as string[];
                if (files != null)
                {
                    foreach (var file in files)
                    {
                        if (file.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
                        {
                            vm.AddTorrentFile(file);
                        }
                    }
                }
            }

            e.Handled = true;
        }

        internal void HandleActivation(string source)
        {
            if (DataContext is not MainViewModel vm) return;
            if (BrowserJob.TryParseProtocol(source, out var job))
            {
                vm.AcceptBrowserJob(job);
                return;
            }
            if (source.StartsWith("swiftgrab:", StringComparison.OrdinalIgnoreCase))
                source = ProtocolHandler.ParseProtocolUrl(source)?.Url ?? string.Empty;

            if (DownloadManager.IsTorrentSource(source) &&
                (File.Exists(source) || Uri.TryCreate(source, UriKind.Absolute, out var torrentUri) &&
                    torrentUri.Scheme is "magnet" or "https" or "http"))
            {
                vm.AddTorrentFile(source);
                return;
            }
            if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
            if (AddUrlDialog.IsVideoLink(source))
                HandleVideoDownload(source);
            else
            {
                var directory = SettingsService.CurrentSettings.DefaultDownloadFolder;
                Directory.CreateDirectory(directory);
                vm.AddDownloadFromUrl(source, directory);
            }
        }
    }
}

