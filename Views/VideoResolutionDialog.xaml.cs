using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using MahApps.Metro.Controls;
using Microsoft.Extensions.DependencyInjection;
using SwiftGrab.Models;
using SwiftGrab.Services;

namespace SwiftGrab.Views
{
    /// <summary>
    /// Enterprise-grade video resolution selection dialog for YouTube and other video platforms.
    /// </summary>
    public partial class VideoResolutionDialog : MetroWindow, INotifyPropertyChanged
    {
        private readonly VideoDownloadService _videoService;
        private CancellationTokenSource? _cts;

        private VideoInfo? _videoInfo;
        private VideoFormatViewModel? _selectedFormat;
        private bool _isLoading = true;
        private string _errorMessage = string.Empty;
        private DownloadType _currentDownloadType = DownloadType.VideoWithAudio;

        public event PropertyChangedEventHandler? PropertyChanged;

        public ObservableCollection<VideoFormatViewModel> AvailableFormats { get; } = new();

        public string VideoUrl { get; }
        public string SavePath { get; private set; }
        public bool DialogResultOk { get; private set; }
        public VideoFormat? SelectedVideoFormat => _selectedFormat?.Format;
        public string? AudioFormatId => _selectedFormat?.RequiresMerge == true
            ? _selectedFormat.AudioFormat?.FormatId ?? "bestaudio" : null;
        public VideoInfo? VideoInfo => _videoInfo;

        public bool IsLoading
        {
            get => _isLoading;
            set { _isLoading = value; OnPropertyChanged(); UpdateVisibility(); }
        }

        public bool HasViewCount => _videoInfo?.ViewCount > 0;

        public VideoResolutionDialog(string url, string? directory = null)
        {
            InitializeComponent();
            DataContext = this;

            VideoUrl = url;
            _videoService = App.Services.GetRequiredService<VideoDownloadService>();

            // Default save path
            SavePath = Path.Combine(directory ?? SettingsService.CurrentSettings.DefaultDownloadFolder, "video.mp4");

            SavePathTextBox.Text = SavePath;

            Loaded += OnLoaded;
            Closed += OnClosed;
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            _videoService.StatusChanged += OnStatus;
            try { await ExtractVideoInfoAsync(); }
            finally { _videoService.StatusChanged -= OnStatus; }
        }

        private void OnStatus(object? sender, string status) =>
            Dispatcher.InvokeAsync(() => { if (IsLoading) VideoTitleText.Text = status; });

        private void OnClosed(object? sender, EventArgs e)
        {
            _cts?.Cancel();
            _cts?.Dispose();
        }

        private async Task ExtractVideoInfoAsync()
        {
            _cts?.Cancel();
            _cts = new CancellationTokenSource();

            IsLoading = true;
            ErrorPanel.Visibility = Visibility.Collapsed;
            FormatListBox.Visibility = Visibility.Collapsed;
            LoadingPanel.Visibility = Visibility.Visible;

            try
            {
                _videoInfo = await _videoService.ExtractAsync(VideoUrl, _cts.Token);

                if (_videoInfo == null || !_videoInfo.IsValid)
                {
                    ShowError(_videoInfo?.ErrorMessage ?? "Failed to extract video information");
                    return;
                }

                // Update UI with video info
                await Dispatcher.InvokeAsync(() => UpdateVideoInfo());

                // An unreachable thumbnail host must not block the format picker.
                _ = LoadThumbnailAsync(_cts.Token);

                // Populate format list
                if (_videoInfo.CombinedFormats.Count == 0 &&
                    (_videoInfo.VideoOnlyFormats.Count == 0 || _videoInfo.AudioFormats.Count == 0))
                {
                    if (_videoInfo.VideoOnlyFormats.Count > 0) VideoOnlyTabBtn.IsChecked = true;
                    else AudioOnlyTabBtn.IsChecked = true;
                }
                PopulateFormats();

                IsLoading = false;
                LoadingPanel.Visibility = Visibility.Collapsed;
                FormatListBox.Visibility = Visibility.Visible;
            }
            catch (OperationCanceledException)
            {
                // Cancelled, do nothing
            }
            catch (Exception ex)
            {
                ShowError($"Error: {ex.Message}");
            }
        }

        private async Task LoadThumbnailAsync(CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(_videoInfo?.ThumbnailUrl)) return;

            try
            {
                // Use shared HttpClient — never create per-instance clients
                var httpClient = Helpers.HttpHelper.SharedClient;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                using var response = await httpClient.GetAsync(_videoInfo.ThumbnailUrl, timeout.Token);
                if (response.IsSuccessStatusCode)
                {
                    var imageData = await response.Content.ReadAsByteArrayAsync();
                    await Dispatcher.InvokeAsync(() =>
                    {
                        var bitmap = new BitmapImage();
                        bitmap.BeginInit();
                        bitmap.StreamSource = new MemoryStream(imageData);
                        bitmap.CacheOption = BitmapCacheOption.OnLoad;
                        bitmap.EndInit();
                        bitmap.Freeze();
                        ThumbnailImage.Source = bitmap;
                    });
                }
            }
            catch
            {
                // Ignore thumbnail errors — non-critical
            }
        }

        private void UpdateVideoInfo()
        {
            if (_videoInfo == null) return;

            VideoTitleText.Text = _videoInfo.Title;
            ChannelText.Text = _videoInfo.Author ?? "Unknown channel";
            DurationText.Text = _videoInfo.Duration;

            if (_videoInfo.ViewCount > 0)
            {
                ViewsText.Text = FormatViewCount(_videoInfo.ViewCount.Value);
            }

            // Set platform badge
            PlatformBadge.Text = _videoInfo.Platform.ToUpperInvariant();

            // Check for HD/4K/8K availability
            var maxHeight = _videoInfo.Formats.Max(f => f.Height) ?? 0;
            if (maxHeight >= 4320)
            {
                UHD8KBadge.Visibility = Visibility.Visible;
                UHDBadge.Visibility = Visibility.Visible;
                HDBadge.Visibility = Visibility.Visible;
            }
            else if (maxHeight >= 2160)
            {
                UHDBadge.Visibility = Visibility.Visible;
                HDBadge.Visibility = Visibility.Visible;
            }
            else if (maxHeight >= 1080)
            {
                HDBadge.Visibility = Visibility.Visible;
            }

            // Update save path with video title
            var safeTitle = MakeSafeFileName(_videoInfo.Title);
            SavePath = Path.Combine(
                Path.GetDirectoryName(SavePath) ?? SavePath,
                $"{safeTitle}.mp4");
            SavePathTextBox.Text = SavePath;
        }

        private void PopulateFormats()
        {
            _selectedFormat = null;
            AvailableFormats.Clear();

            if (_videoInfo == null) return;

            var formats = _currentDownloadType switch
            {
                DownloadType.VideoWithAudio => GetCombinedFormats(),
                DownloadType.VideoOnly => GetVideoOnlyFormats(),
                DownloadType.AudioOnly => GetAudioOnlyFormats(),
                _ => GetCombinedFormats()
            };

            foreach (var format in formats)
            {
                AvailableFormats.Add(format);
            }

            FormatListBox.ItemsSource = AvailableFormats;

            // Auto-select best quality
            if (AvailableFormats.Count > 0)
            {
                FormatListBox.SelectedIndex = 0;
            }
        }

        private ObservableCollection<VideoFormatViewModel> GetCombinedFormats()
        {
            var result = new ObservableCollection<VideoFormatViewModel>();
            if (_videoInfo == null) return result;

            // Get combined formats first
            var combined = _videoInfo.CombinedFormats
                .Where(f => f.HasVideo && f.HasAudio)
                .OrderByDescending(f => f.Height ?? 0)
                .ThenByDescending(f => f.Bitrate ?? 0);

            foreach (var format in combined)
            {
                result.Add(new VideoFormatViewModel(format, false));
            }

            // Then add video-only formats that can be merged with audio
            var videoOnly = _videoInfo.VideoOnlyFormats
                .OrderByDescending(f => f.Height ?? 0)
                .ThenByDescending(f => f.Bitrate ?? 0)
                .Take(10);

            var bestAudio = _videoInfo.GetBestAudioFormat();

            if (bestAudio != null)
                foreach (var format in videoOnly)
                    result.Add(new VideoFormatViewModel(format, true, bestAudio));

            return new ObservableCollection<VideoFormatViewModel>(result.OrderByDescending(f => f.Height ?? 0));
        }

        private ObservableCollection<VideoFormatViewModel> GetVideoOnlyFormats()
        {
            var result = new ObservableCollection<VideoFormatViewModel>();
            if (_videoInfo == null) return result;

            var formats = _videoInfo.Formats
                .Where(f => f.IsVideoOnly)
                .OrderByDescending(f => f.Height ?? 0)
                .ThenByDescending(f => f.Bitrate ?? 0);

            foreach (var format in formats)
            {
                result.Add(new VideoFormatViewModel(format, false));
            }

            return result;
        }

        private ObservableCollection<VideoFormatViewModel> GetAudioOnlyFormats()
        {
            var result = new ObservableCollection<VideoFormatViewModel>();
            if (_videoInfo == null) return result;

            var formats = _videoInfo.AudioFormats
                .OrderByDescending(f => f.AudioBitrate ?? f.Bitrate ?? 0);

            foreach (var format in formats)
            {
                result.Add(new VideoFormatViewModel(format, false));
            }

            return result;
        }

        private void ShowError(string message)
        {
            IsLoading = false;
            LoadingPanel.Visibility = Visibility.Collapsed;
            FormatListBox.Visibility = Visibility.Collapsed;
            ErrorPanel.Visibility = Visibility.Visible;
            ErrorText.Text = message;
        }

        private void UpdateVisibility()
        {
            if (IsLoading)
            {
                LoadingPanel.Visibility = Visibility.Visible;
                FormatListBox.Visibility = Visibility.Collapsed;
                ErrorPanel.Visibility = Visibility.Collapsed;
            }
        }

        private void DownloadType_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            if (VideoTabBtn?.IsChecked == true)
                _currentDownloadType = DownloadType.VideoWithAudio;
            else if (VideoOnlyTabBtn?.IsChecked == true)
                _currentDownloadType = DownloadType.VideoOnly;
            else if (AudioOnlyTabBtn?.IsChecked == true)
                _currentDownloadType = DownloadType.AudioOnly;

            // Update extension based on type
            if (_currentDownloadType == DownloadType.AudioOnly)
            {
                SavePath = Path.ChangeExtension(SavePath, ".mp3");
            }
            else
            {
                SavePath = Path.ChangeExtension(SavePath, ".mp4");
            }
            SavePathTextBox.Text = SavePath;

            PopulateFormats();
        }

        private void QuickSelect_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not System.Windows.Controls.Button button || button.Tag is not string tag) return;

            VideoFormatViewModel? targetFormat = tag switch
            {
                "best" => AvailableFormats.FirstOrDefault(),
                "8k" => AvailableFormats.FirstOrDefault(f => f.Height >= 4320) ??
                         AvailableFormats.FirstOrDefault(f => f.Height >= 2160) ??
                         AvailableFormats.FirstOrDefault(),
                "4k" => AvailableFormats.FirstOrDefault(f => f.Height >= 2160 && f.Height < 4320) ??
                         AvailableFormats.FirstOrDefault(f => f.Height >= 2160) ??
                         AvailableFormats.FirstOrDefault(f => f.Height >= 1440),
                "1080" => AvailableFormats.FirstOrDefault(f => f.Height == 1080) ?? 
                          AvailableFormats.FirstOrDefault(f => f.Height > 1080),
                "720" => AvailableFormats.FirstOrDefault(f => f.Height == 720) ??
                         AvailableFormats.FirstOrDefault(f => f.Height >= 720),
                "480" => AvailableFormats.FirstOrDefault(f => f.Height == 480) ??
                         AvailableFormats.FirstOrDefault(f => f.Height <= 480),
                _ => null
            };

            if (targetFormat != null)
            {
                FormatListBox.SelectedItem = targetFormat;
                FormatListBox.ScrollIntoView(targetFormat);
            }
        }

        private void FormatListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            _selectedFormat = FormatListBox.SelectedItem as VideoFormatViewModel;
            
            if (_selectedFormat != null)
            {
                DownloadButton.IsEnabled = true;
                SelectedFormatText.Text = $"Selected: {_selectedFormat.QualityLabel} • {_selectedFormat.FileSizeFormatted}";
            }
            else
            {
                DownloadButton.IsEnabled = false;
                SelectedFormatText.Text = "Select a format to download";
            }
        }

        private void Browse_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save Video As",
                FileName = Path.GetFileName(SavePath),
                DefaultExt = _currentDownloadType == DownloadType.AudioOnly ? ".mp3" : ".mp4",
                Filter = _currentDownloadType == DownloadType.AudioOnly
                    ? "Audio files (*.mp3;*.m4a)|*.mp3;*.m4a|All files (*.*)|*.*"
                    : "Video files (*.mp4;*.mkv;*.webm)|*.mp4;*.mkv;*.webm|All files (*.*)|*.*",
                InitialDirectory = Path.GetDirectoryName(SavePath)
            };

            if (dialog.ShowDialog() == true)
            {
                SavePath = dialog.FileName;
                SavePathTextBox.Text = SavePath;
            }
        }

        private async void Retry_Click(object sender, RoutedEventArgs e)
        {
            await ExtractVideoInfoAsync();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResultOk = false;
            Close();
        }

        private void Download_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedFormat == null) return;

            SavePath = SavePathTextBox.Text.Trim();
            if (!Path.IsPathFullyQualified(SavePath) || string.IsNullOrWhiteSpace(Path.GetFileName(SavePath)))
            {
                System.Windows.MessageBox.Show("Choose a full output file path.", "SwiftGrab");
                return;
            }

            DialogResultOk = true;
            Close();
        }

        private static string FormatViewCount(long views)
        {
            return views switch
            {
                >= 1_000_000_000 => $"{views / 1_000_000_000.0:F1}B views",
                >= 1_000_000 => $"{views / 1_000_000.0:F1}M views",
                >= 1_000 => $"{views / 1_000.0:F1}K views",
                _ => $"{views} views"
            };
        }

        private static string MakeSafeFileName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var safeName = new string(name.Where(c => !invalid.Contains(c)).ToArray());
            return safeName.Length > 100 ? safeName[..100] : safeName;
        }

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public enum DownloadType
    {
        VideoWithAudio,
        VideoOnly,
        AudioOnly
    }

    /// <summary>
    /// ViewModel wrapper for VideoFormat with display properties.
    /// </summary>
    public class VideoFormatViewModel : INotifyPropertyChanged
    {
        public VideoFormat Format { get; }
        public bool RequiresMerge { get; }
        public VideoFormat? AudioFormat { get; }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set { _isSelected = value; OnPropertyChanged(); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public VideoFormatViewModel(VideoFormat format, bool requiresMerge, VideoFormat? audioFormat = null)
        {
            Format = format;
            RequiresMerge = requiresMerge;
            AudioFormat = audioFormat;
        }

        public int? Height => Format.Height;

        public string QualityLabel
        {
            get
            {
                if (Format.IsAudioOnly)
                {
                    var bitrate = Format.AudioBitrate ?? Format.Bitrate ?? 0;
                    return $"{bitrate / 1000}kbps";
                }

                var height = Format.Height ?? 0;
                var fps = Format.Fps ?? 30;
                
                var label = height switch
                {
                    >= 4320 => "8K",
                    >= 2160 => "4K",
                    >= 1440 => "1440p",
                    >= 1080 => "1080p",
                    >= 720 => "720p",
                    >= 480 => "480p",
                    >= 360 => "360p",
                    >= 240 => "240p",
                    _ => $"{height}p"
                };

                if (fps > 30) label += $" {(int)fps}fps";
                
                return label;
            }
        }

        public string QualityColor
        {
            get
            {
                if (Format.IsAudioOnly) return "#FF8B5CF6"; // Purple for audio

                return (Format.Height ?? 0) switch
                {
                    >= 4320 => "#FFEF4444", // Red for 8K
                    >= 2160 => "#FFFF9F43", // Orange for 4K
                    >= 1080 => "#FF00D4AA", // Teal for HD
                    >= 720 => "#FF3B82F6",  // Blue for 720p
                    _ => "#FF6B7280"         // Gray for SD
                };
            }
        }

        public string FormatDescription
        {
            get
            {
                if (Format.IsAudioOnly)
                {
                    var codec = Format.AudioCodec?.ToUpperInvariant() ?? "AUDIO";
                    return $"{codec} Audio";
                }

                var container = Format.Container?.ToUpperInvariant() ?? "MP4";
                var videoCodec = Format.VideoCodec?.ToUpperInvariant() ?? "";
                
                var desc = $"{container}";
                if (!string.IsNullOrEmpty(videoCodec))
                {
                    desc += $" • {videoCodec}";
                }

                if (RequiresMerge)
                {
                    desc += " • Will merge audio";
                }
                else if (Format.HasAudio)
                {
                    desc += $" • {Format.AudioCodec?.ToUpperInvariant() ?? "AAC"}";
                }

                return desc;
            }
        }

        public string TechnicalInfo
        {
            get
            {
                var parts = new System.Collections.Generic.List<string>();

                if (Format.Width > 0 && Format.Height > 0)
                {
                    parts.Add($"{Format.Width}x{Format.Height}");
                }

                if (Format.Bitrate > 0)
                {
                    parts.Add($"{Format.Bitrate / 1000}kbps");
                }

                if (Format.AudioSampleRate > 0)
                {
                    parts.Add($"{Format.AudioSampleRate / 1000}kHz");
                }

                return string.Join(" • ", parts);
            }
        }

        public bool Has60fps => Format.Fps >= 60;
        public bool IsHDR => Format.VideoCodec?.Contains("hdr", StringComparison.OrdinalIgnoreCase) == true ||
                            Format.VideoCodec?.Contains("hev", StringComparison.OrdinalIgnoreCase) == true;

        public string FileSizeFormatted
        {
            get
            {
                var size = Format.FileSize ?? 0;
                if (RequiresMerge && AudioFormat?.FileSize > 0)
                {
                    size += AudioFormat.FileSize.Value;
                }

                return size switch
                {
                    0 => "Unknown",
                    < 1024 => $"{size} B",
                    < 1024 * 1024 => $"{size / 1024.0:F1} KB",
                    < 1024 * 1024 * 1024 => $"{size / (1024.0 * 1024):F1} MB",
                    _ => $"{size / (1024.0 * 1024 * 1024):F2} GB"
                };
            }
        }

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
