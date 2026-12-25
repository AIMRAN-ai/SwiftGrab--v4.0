using MahApps.Metro.Controls;
using SwiftGrab.Services;
using System;
using System.Windows;
using System.Windows.Media.Animation;
using static SwiftGrab.Services.BrowserExtensionManagerService;

namespace SwiftGrab.Views
{
    /// <summary>
    /// Interaction logic for BrowserExtensionDialog.xaml
    /// Provides drag-and-drop extension installation and auto-install features.
    /// </summary>
    public partial class BrowserExtensionDialog : MetroWindow
    {
        private readonly BrowserExtensionManagerService _extensionManager;
        private System.Windows.Point _dragStartPoint;
        private bool _isDragging;

        public BrowserExtensionDialog()
        {
            InitializeComponent();

            _extensionManager = new BrowserExtensionManagerService();
            _extensionManager.StatusChanged += OnStatusChanged;

            Loaded += OnLoaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            // Detect and display installed browsers
            RefreshBrowserList();

            // Ensure extension package exists
            EnsureExtensionPackage();
        }

        /// <summary>
        /// Refreshes the list of detected browsers.
        /// </summary>
        private void RefreshBrowserList()
        {
            var browsers = _extensionManager.DetectInstalledBrowsers();
            DetectedBrowsersList.ItemsSource = browsers;
            BrowserCardsPanel.ItemsSource = browsers;

            UpdateStatus($"Detected {browsers.Count} browser(s)", true);
        }

        /// <summary>
        /// Ensures the extension package is created.
        /// </summary>
        private async void EnsureExtensionPackage()
        {
            try
            {
                await _extensionManager.CreateExtensionPackageAsync();
            }
            catch (Exception ex)
            {
                UpdateStatus($"Warning: Could not create package - {ex.Message}", false);
            }
        }

        /// <summary>
        /// Handles status change events from the extension manager.
        /// </summary>
        private void OnStatusChanged(object? sender, string status)
        {
            Dispatcher.Invoke(() =>
            {
                ProgressText.Text = status;
            });
        }

        /// <summary>
        /// Updates the status indicator.
        /// </summary>
        private void UpdateStatus(string text, bool isSuccess)
        {
            StatusText.Text = text;
            StatusDot.Fill = isSuccess 
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 212, 170))
                : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 159, 67));
        }

        #region Drag and Drop

        /// <summary>
        /// Initiates drag operation when mouse button is pressed on the drag box.
        /// </summary>
        private void DragBox_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            _dragStartPoint = e.GetPosition(null);
            _isDragging = false;
        }

        /// <summary>
        /// Handles mouse movement for drag operation.
        /// </summary>
        private void DragBox_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (e.LeftButton != System.Windows.Input.MouseButtonState.Pressed)
                return;

            System.Windows.Point currentPos = e.GetPosition(null);
            System.Windows.Vector diff = _dragStartPoint - currentPos;

            // Check if we've moved enough to start dragging
            if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
            {
                if (!_isDragging)
                {
                    _isDragging = true;
                    StartDragDrop();
                }
            }
        }

        /// <summary>
        /// Starts the drag-drop operation with the extension folder.
        /// </summary>
        private async void StartDragDrop()
        {
            try
            {
                string extensionPath = _extensionManager.UnpackedExtensionPath;

                // Ensure package exists — await to avoid .Wait() deadlock on UI thread
                if (!System.IO.Directory.Exists(extensionPath))
                {
                    UpdateStatus("Preparing extension package...", true);
                    await _extensionManager.CreateExtensionPackageAsync().ConfigureAwait(true);
                }

                // Create data object with file drop
                var dataObject = new System.Windows.DataObject();
                dataObject.SetData(System.Windows.DataFormats.FileDrop, new[] { extensionPath });

                // Visual feedback - scale animation
                AnimateDragStart();

                // Perform drag drop (synchronous, runs its own message loop)
                System.Windows.DragDrop.DoDragDrop(DragBox, dataObject, System.Windows.DragDropEffects.Copy);

                // Reset visual
                AnimateDragEnd();

                UpdateStatus("Extension ready to drop in browser", true);
                ProgressText.Text = "Drag the extension box to your browser's extension page";
            }
            catch (Exception ex)
            {
                UpdateStatus($"Drag failed: {ex.Message}", false);
            }
            finally
            {
                _isDragging = false;
            }
        }

        /// <summary>
        /// Animates the drag box when drag starts.
        /// </summary>
        private void AnimateDragStart()
        {
            var transformGroup = DragBox.RenderTransform as System.Windows.Media.TransformGroup;
            if (transformGroup != null && transformGroup.Children.Count > 0)
            {
                var scaleTransform = transformGroup.Children[0] as System.Windows.Media.ScaleTransform;
                if (scaleTransform != null)
                {
                    var animation = new DoubleAnimation(1.1, TimeSpan.FromMilliseconds(150));
                    scaleTransform.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, animation);
                    scaleTransform.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, animation);
                }
            }
        }

        /// <summary>
        /// Animates the drag box when drag ends.
        /// </summary>
        private void AnimateDragEnd()
        {
            var transformGroup = DragBox.RenderTransform as System.Windows.Media.TransformGroup;
            if (transformGroup != null && transformGroup.Children.Count > 0)
            {
                var scaleTransform = transformGroup.Children[0] as System.Windows.Media.ScaleTransform;
                if (scaleTransform != null)
                {
                    var animation = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(150));
                    scaleTransform.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, animation);
                    scaleTransform.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, animation);
                }
            }
        }

        #endregion

        #region Button Click Handlers

        /// <summary>
        /// Opens extension pages in all detected browsers.
        /// </summary>
        private async void OpenAllBrowsers_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                UpdateStatus("Opening browsers...", true);
                ProgressText.Text = "Launching extension pages in all browsers...";

                int count = await _extensionManager.OpenExtensionInAllBrowsersAsync();

                UpdateStatus($"Opened {count} browser(s)", true);
                ProgressText.Text = "Enable Developer Mode in each browser and load the extension";

                // Show success message
                System.Windows.MessageBox.Show(
                    $"Successfully opened extension pages in {count} browser(s).\n\n" +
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
                UpdateStatus("Failed to open browsers", false);
                System.Windows.MessageBox.Show($"Error: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Opens the extension folder in File Explorer.
        /// </summary>
        private void OpenExtensionFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _extensionManager.OpenExtensionFolder();
                ProgressText.Text = "Extension folder opened in File Explorer";
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Could not open folder: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Opens extension page for a specific browser.
        /// </summary>
        private void OpenBrowser_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button button && button.Tag is BrowserInfo browser)
            {
                try
                {
                    bool success = _extensionManager.OpenExtensionInBrowser(browser);
                    if (success)
                    {
                        UpdateStatus($"Opened {browser.Name}", true);
                        ProgressText.Text = $"Extension page opened in {browser.Name}. Enable Developer Mode to install.";
                    }
                    else
                    {
                        UpdateStatus($"Failed to open {browser.Name}", false);
                    }
                }
                catch (Exception ex)
                {
                    System.Windows.MessageBox.Show($"Could not open {browser.Name}: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        /// <summary>
        /// Creates the extension package (ZIP file).
        /// </summary>
        private async void CreatePackage_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                UpdateStatus("Creating package...", true);
                ProgressText.Text = "Building extension package...";

                string packagePath = await _extensionManager.CreateExtensionPackageAsync();

                UpdateStatus("Package created", true);
                ProgressText.Text = $"Package created: {packagePath}";

                // Ask if user wants to open the folder
                var result = System.Windows.MessageBox.Show(
                    "Extension package created successfully!\n\n" +
                    "Would you like to open the folder containing the extension?",
                    "Package Created",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);

                if (result == MessageBoxResult.Yes)
                {
                    _extensionManager.OpenExtensionFolder();
                }
            }
            catch (Exception ex)
            {
                UpdateStatus("Package creation failed", false);
                System.Windows.MessageBox.Show($"Error creating package: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Closes the dialog.
        /// </summary>
        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        #endregion

        #region Browser Card Animations

        /// <summary>
        /// Animates browser card on mouse enter.
        /// </summary>
        private void BrowserCard_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (sender is System.Windows.Controls.Border card)
            {
                var transform = GetCardTransform(card);
                if (transform != null && transform.Children.Count >= 2)
                {
                    var scaleTransform = transform.Children[0] as System.Windows.Media.ScaleTransform;
                    var translateTransform = transform.Children[1] as System.Windows.Media.TranslateTransform;

                    if (scaleTransform != null)
                    {
                        var scaleAnim = new DoubleAnimation(1.05, TimeSpan.FromMilliseconds(150));
                        scaleTransform.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, scaleAnim);
                        scaleTransform.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, scaleAnim);
                    }

                    if (translateTransform != null)
                    {
                        var liftAnim = new DoubleAnimation(-5, TimeSpan.FromMilliseconds(150));
                        translateTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, liftAnim);
                    }
                }

                // Glow effect
                card.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = System.Windows.Media.Color.FromRgb(0, 212, 170),
                    BlurRadius = 20,
                    ShadowDepth = 0,
                    Opacity = 0.5
                };
            }
        }

        /// <summary>
        /// Animates browser card on mouse leave.
        /// </summary>
        private void BrowserCard_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (sender is System.Windows.Controls.Border card)
            {
                var transform = GetCardTransform(card);
                if (transform != null && transform.Children.Count >= 2)
                {
                    var scaleTransform = transform.Children[0] as System.Windows.Media.ScaleTransform;
                    var translateTransform = transform.Children[1] as System.Windows.Media.TranslateTransform;

                    if (scaleTransform != null)
                    {
                        var scaleAnim = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(150));
                        scaleTransform.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, scaleAnim);
                        scaleTransform.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, scaleAnim);
                    }

                    if (translateTransform != null)
                    {
                        var liftAnim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(150));
                        translateTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, liftAnim);
                    }
                }

                // Reset shadow
                card.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = System.Windows.Media.Colors.Black,
                    BlurRadius = 15,
                    ShadowDepth = 5,
                    Opacity = 0.3
                };
            }
        }

        private static System.Windows.Media.TransformGroup? GetCardTransform(System.Windows.Controls.Border card)
        {
            if (card.RenderTransform is not System.Windows.Media.TransformGroup group) return null;
            // WPF freezes transforms from shared styles. Animate a per-card copy.
            if (group.IsFrozen || group.Children.Any(child => child.IsFrozen))
                card.RenderTransform = group = group.Clone();
            return group;
        }

        internal void CheckCardAnimation()
        {
            var card = new System.Windows.Controls.Border
            {
                Style = (Style)FindResource("Extension.BrowserCard")
            };
            BrowserCard_MouseEnter(card, null!);
            BrowserCard_MouseLeave(card, null!);
        }

        #endregion
    }
}
