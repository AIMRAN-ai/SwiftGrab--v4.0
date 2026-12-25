using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using MahApps.Metro.Controls;
using Microsoft.Win32;

namespace SwiftGrab.Views
{
    /// <summary>
    /// Dialog for batch downloading multiple URLs at once.
    /// </summary>
    public partial class BatchDownloadDialog : MetroWindow
    {
        private static readonly Regex UrlPattern = new(
            @"(?:https?://|magnet:\?)[^\s<>""']+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);


        public List<string> Urls { get; private set; } = new();
        public List<string> VideoUrls { get; private set; } = new();
        public List<string> FileUrls { get; private set; } = new();
        public string SavePath { get; private set; }
        public bool DialogResultOk { get; private set; }

        public BatchDownloadDialog()
        {
            InitializeComponent();

            // Default save path
            SavePath = Services.SettingsService.CurrentSettings.DefaultDownloadFolder;

            SavePathTextBox.Text = SavePath;
        }

        private void UrlsTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            ParseUrls();
        }

        private void ParseUrls()
        {
            var text = UrlsTextBox.Text;
            Urls.Clear();
            VideoUrls.Clear();
            FileUrls.Clear();

            if (string.IsNullOrWhiteSpace(text))
            {
                UpdateCounts();
                return;
            }

            // Extract all URLs from text
            var matches = UrlPattern.Matches(text);
            foreach (Match match in matches)
            {
                var url = match.Value.TrimEnd('.', ',', ';', ')', ']');
                
                if (!Urls.Contains(url))
                {
                    Urls.Add(url);

                    // Categorize URL
                    if (IsVideoUrl(url))
                        VideoUrls.Add(url);
                    else
                        FileUrls.Add(url);
                }
            }

            // Also check for plain URLs (one per line)
            var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
                    uri.Scheme is "http" or "https" or "magnet" &&
                    !Urls.Contains(trimmed))
                {
                    Urls.Add(trimmed);

                    if (IsVideoUrl(trimmed))
                        VideoUrls.Add(trimmed);
                    else
                        FileUrls.Add(trimmed);
                }
            }

            UpdateCounts();
        }

        private static bool IsVideoUrl(string url)
        {
            return AddUrlDialog.IsVideoLink(url);
        }

        private void UpdateCounts()
        {
            UrlCountText.Text = Urls.Count switch
            {
                0 => "No URLs detected",
                1 => "1 URL detected",
                _ => $"{Urls.Count} URLs detected"
            };

            if (VideoUrls.Count > 0)
            {
                VideoCountText.Text = $"({VideoUrls.Count} video{(VideoUrls.Count > 1 ? "s" : "")})";
            }
            else
            {
                VideoCountText.Text = "";
            }

            DownloadButton.IsEnabled = Urls.Count > 0;
        }

        private void PasteClipboard_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (System.Windows.Clipboard.ContainsText())
                {
                    var text = System.Windows.Clipboard.GetText();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        if (!string.IsNullOrWhiteSpace(UrlsTextBox.Text))
                        {
                            UrlsTextBox.Text += Environment.NewLine;
                        }
                        UrlsTextBox.Text += text;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Failed to paste from clipboard: {ex.Message}", 
                    "SwiftGrab", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ImportFile_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Import URLs from File",
                Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*",
                Multiselect = false
            };

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    var content = File.ReadAllText(dialog.FileName);
                    if (!string.IsNullOrWhiteSpace(UrlsTextBox.Text))
                    {
                        UrlsTextBox.Text += Environment.NewLine;
                    }
                    UrlsTextBox.Text += content;
                }
                catch (Exception ex)
                {
                    System.Windows.MessageBox.Show($"Failed to import file: {ex.Message}",
                        "SwiftGrab", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void ClearAll_Click(object sender, RoutedEventArgs e)
        {
            UrlsTextBox.Clear();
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

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResultOk = false;
            Close();
        }

        private void Download_Click(object sender, RoutedEventArgs e)
        {
            if (Urls.Count == 0)
            {
                System.Windows.MessageBox.Show("Please enter at least one URL.",
                    "SwiftGrab", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SavePath = SavePathTextBox.Text;

            // Ensure directory exists
            if (!string.IsNullOrEmpty(SavePath))
            {
                Directory.CreateDirectory(SavePath);
            }

            DialogResultOk = true;
            Close();
        }
    }
}
