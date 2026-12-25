using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using MahApps.Metro.Controls;
using SwiftGrab.Services.StreamCapture;
using SwiftGrab.Models.StreamCapture;

namespace SwiftGrab.Views
{
    /// <summary>
    /// Interaction logic for InnovationsDialog.xaml
    /// </summary>
    public partial class InnovationsDialog : MetroWindow
    {
        private readonly IStreamCaptureService? _streamCaptureService;
        private readonly DispatcherTimer _refreshTimer;

        public ObservableCollection<StreamDownloadItem> StreamDownloads { get; }

        public InnovationsDialog()
        {
            InitializeComponent();
            this.Owner = global::System.Windows.Application.Current.MainWindow;
            this.WindowStartupLocation = WindowStartupLocation.CenterOwner;

            StreamDownloads = new ObservableCollection<StreamDownloadItem>();

            // Try to resolve the stream capture service from DI
            try
            {
                _streamCaptureService = App.Services?.GetService(typeof(IStreamCaptureService)) as IStreamCaptureService;
            }
            catch
            {
                // Service resolution failed, stream capture features will be disabled
                _streamCaptureService = null;
            }

            // Setup timer to refresh active downloads
            _refreshTimer = new DispatcherTimer();
            _refreshTimer.Interval = TimeSpan.FromSeconds(1);
            _refreshTimer.Tick += RefreshDownloads_Tick;

            this.Loaded += (s, e) => _refreshTimer.Start();
            this.Closing += (s, e) => _refreshTimer.Stop();
        }

        private void RefreshDownloads_Tick(object? sender, EventArgs e)
        {
            if (_streamCaptureService is null) return;

            var activeDownloads = _streamCaptureService.GetAllDownloads();

            // Update collection to reflect current state
            Dispatcher.Invoke(() =>
            {
                // Add new items
                foreach (var download in activeDownloads)
                {
                    if (!StreamDownloads.Contains(download))
                        StreamDownloads.Add(download);
                }

                // Remove completed/cancelled items (optional: keep history)
                // for (int i = StreamDownloads.Count - 1; i >= 0; i--)
                // {
                //     if (StreamDownloads[i].State == DownloadState.Completed ||
                //         StreamDownloads[i].State == DownloadState.Cancelled)
                //         StreamDownloads.RemoveAt(i);
                // }
            });
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = true;
            this.Close();
        }

        private void About_Click(object sender, RoutedEventArgs e)
        {
            global::System.Windows.MessageBox.Show(
                "SwiftGrab Innovations Dialog\n\n" +
                "This window showcases the cutting-edge features and innovations available in SwiftGrab.\n\n" +
                "Primary Innovation: Browser Extension Streaming Capture\n" +
                "- Intercepts HLS/DASH streams from Netflix, Hotstar, Amazon Prime, and other platforms\n" +
                "- Downloads segments in parallel for maximum speed\n" +
                "- Automatically merges segments using FFmpeg\n" +
                "- Legal for personal use\n\n" +
                "For more information, visit SwiftGrab's documentation.",
                "About Innovations",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void CancelDownload_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is StreamDownloadItem item)
            {
                _streamCaptureService?.CancelAsync(item.Id);
            }
        }
    }
}


