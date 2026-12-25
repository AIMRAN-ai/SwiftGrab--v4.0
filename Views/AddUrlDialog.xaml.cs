using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using MahApps.Metro.Controls;

using MessageBox = System.Windows.MessageBox;

namespace SwiftGrab.Views
{
    public partial class AddUrlDialog : MetroWindow
    {
        public string Url { get; set; } = string.Empty;
        public string SavePath { get; set; }
        public string Username { get; set; } = string.Empty;
        public string Password => PasswordBox.Password;
        public bool DialogResultOk { get; private set; }

        /// <summary>
        /// Indicates if the URL is a video URL that should open the video dialog.
        /// </summary>
        public bool IsVideoUrl { get; private set; }

        // Video URL patterns for popular platforms
        private static readonly Regex[] VideoUrlPatterns = new[]
        {
            // YouTube
            new Regex(@"(?:youtube\.com/watch\?v=|youtu\.be/|youtube\.com/embed/|youtube\.com/v/|youtube\.com/shorts/)([a-zA-Z0-9_-]{11})", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            // Vimeo
            new Regex(@"vimeo\.com/(?:video/)?(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            // Twitter/X
            new Regex(@"(?:twitter\.com|x\.com)/\w+/status/(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            // Facebook
            new Regex(@"facebook\.com/.*/videos/", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            // Instagram
            new Regex(@"instagram\.com/(?:p|reel|tv)/", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            // TikTok
            new Regex(@"tiktok\.com/@[\w.-]+/video/", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            // Dailymotion
            new Regex(@"dailymotion\.com/video/", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            // Twitch clips
            new Regex(@"clips\.twitch\.tv/", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            // Reddit videos
            new Regex(@"reddit\.com/r/\w+/comments/\w+/", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        };

        public AddUrlDialog()
        {
            InitializeComponent();
            SavePath = SwiftGrab.Services.SettingsService.CurrentSettings.DefaultDownloadFolder;
            DataContext = this;

            UrlTextBox.Focus();
        }

        private void BrowseFolder_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Select download folder",
                SelectedPath = SavePath,
                ShowNewFolderButton = true
            };

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                SavePath = dialog.SelectedPath;
                SavePathTextBox.Text = SavePath;
            }
        }

        private void Download_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(Url))
            {
                MessageBox.Show("Please enter a valid URL.", "SwiftGrab", MessageBoxButton.OK, MessageBoxImage.Warning);
                UrlTextBox.Focus();
                return;
            }

            if (!Path.IsPathFullyQualified(SavePath) || SavePath.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            {
                MessageBox.Show("Choose a full download folder path.", "SwiftGrab", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            Url = Url.Trim();
            if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "magnet"))
            {
                MessageBox.Show("Please enter a valid HTTP, HTTPS, or magnet URL.", "SwiftGrab", MessageBoxButton.OK, MessageBoxImage.Warning);
                UrlTextBox.Focus();
                return;
            }

            // Check if this is a video URL
            IsVideoUrl = IsVideoLink(Url);

            DialogResultOk = true;
            Close();
        }

        /// <summary>
        /// Checks if the URL matches known video platform patterns.
        /// </summary>
        internal static bool IsVideoLink(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) return false;
            var host = uri.IdnHost.ToLowerInvariant();
            if (host is "youtu.be" or "youtube.com" or "youtube-nocookie.com" ||
                host.EndsWith(".youtube.com") || host.EndsWith(".youtube-nocookie.com")) return true;

            foreach (var pattern in VideoUrlPatterns)
            {
                if (pattern.IsMatch(url))
                    return true;
            }

            return Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() is ".m3u8" or ".mpd";
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResultOk = false;
            Close();
        }
    }
}
