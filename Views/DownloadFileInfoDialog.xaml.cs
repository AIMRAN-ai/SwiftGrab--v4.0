using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using MahApps.Metro.Controls;

using HorizontalAlignment = System.Windows.HorizontalAlignment;
using CharacterCasing = System.Windows.Controls.CharacterCasing;

namespace SwiftGrab.Views
{
    /// <summary>
    /// Download File Info Dialog - Shows file details and allows configuration before downloading.
    /// </summary>
    public partial class DownloadFileInfoDialog : MetroWindow, INotifyPropertyChanged
    {
        private readonly HttpClient _httpClient = Helpers.HttpHelper.SharedClient;
        
        private string _url = string.Empty;
        private string _savePath = string.Empty;
        private string _selectedCategory = "General";
        private string _description = string.Empty;
        private bool _rememberPath;
        private long _fileSize;
        private bool _isLoading;
        private string _rememberedPath = string.Empty;

        public event PropertyChangedEventHandler? PropertyChanged;

        #region Properties

        public string Url
        {
            get => _url;
            set { _url = value; OnPropertyChanged(); UpdateFileNameFromUrl(); }
        }

        public string SavePath
        {
            get => _savePath;
            set { _savePath = value; OnPropertyChanged(); }
        }

        public string SelectedCategory
        {
            get => _selectedCategory;
            set 
            { 
                _selectedCategory = value; 
                OnPropertyChanged();
                OnPropertyChanged(nameof(RememberedPath));
                OnPropertyChanged(nameof(RememberedPathVisibility));
                UpdatePathFromCategory();
            }
        }

        public string Description
        {
            get => _description;
            set { _description = value; OnPropertyChanged(); }
        }

        public bool RememberPath
        {
            get => _rememberPath;
            set { _rememberPath = value; OnPropertyChanged(); }
        }

        public long FileSize
        {
            get => _fileSize;
            set { _fileSize = value; OnPropertyChanged(); OnPropertyChanged(nameof(FileSizeDisplay)); }
        }

        public string FileSizeDisplay
        {
            get
            {
                if (_isLoading) return "Loading...";
                if (_fileSize <= 0) return "Unknown";
                return FormatFileSize(_fileSize);
            }
        }

        public bool IsLoading
        {
            get => _isLoading;
            set 
            { 
                _isLoading = value; 
                OnPropertyChanged();
                OnPropertyChanged(nameof(LoadingVisibility));
                OnPropertyChanged(nameof(FileSizeDisplay));
            }
        }

        public Visibility LoadingVisibility => IsLoading ? Visibility.Visible : Visibility.Collapsed;

        public string RememberedPath
        {
            get => CategoryPaths.TryGetValue(SelectedCategory, out var path) ? path : string.Empty;
        }

        public Visibility RememberedPathVisibility
        {
            get => !string.IsNullOrEmpty(RememberedPath) ? Visibility.Visible : Visibility.Collapsed;
        }

        public ObservableCollection<string> Categories { get; } = new()
        {
            "General",
            "Compressed",
            "Documents",
            "Music",
            "Videos",
            "Programs",
            "APK"
        };

        public ObservableCollection<string> RecentPaths { get; } = new();

        // Static storage for category paths
        public static System.Collections.Generic.Dictionary<string, string> CategoryPaths { get; } = new();

        #endregion

        #region Dialog Results

        public bool StartImmediately { get; private set; }
        public bool DialogResultOk { get; private set; }

        #endregion

        public DownloadFileInfoDialog()
        {
            InitializeComponent();
            DataContext = this;

            InitializeDefaultPath();
        }

        public DownloadFileInfoDialog(string url, string? directory = null) : this()
        {
            if (!string.IsNullOrWhiteSpace(directory))
                SavePath = Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar;
            Url = url;
            Loaded += async (s, e) => await FetchFileInfoAsync();
        }

        private void InitializeDefaultPath()
        {
            var downloadsFolder = SwiftGrab.Services.SettingsService.CurrentSettings.DefaultDownloadFolder;
            
            SavePath = Path.TrimEndingDirectorySeparator(downloadsFolder) + Path.DirectorySeparatorChar;
            
            // Add recent paths
            RecentPaths.Add(downloadsFolder);
            RecentPaths.Add(Path.Combine(downloadsFolder, "Videos"));
            RecentPaths.Add(Path.Combine(downloadsFolder, "Music"));
            RecentPaths.Add(Path.Combine(downloadsFolder, "Documents"));
        }

        private void UpdateFileNameFromUrl()
        {
            if (string.IsNullOrWhiteSpace(Url)) return;

            try
            {
                string? fileName = null;

                if (Uri.TryCreate(Url, UriKind.Absolute, out var uri))
                {
                    fileName = Path.GetFileName(uri.LocalPath);
                }

                // Fallback: generate a filename if the URL path didn't yield one
                if (string.IsNullOrWhiteSpace(fileName))
                {
                    fileName = $"download_{DateTime.Now:yyyyMMdd_HHmmss}";
                }

                // Ensure SavePath is a full file path, not just a directory
                var directory = Path.GetDirectoryName(SavePath);
                if (string.IsNullOrEmpty(directory))
                {
                    directory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                }

                // If SavePath currently looks like a directory (no extension and exists as dir),
                // treat it as the parent directory
                if (Directory.Exists(SavePath))
                {
                    directory = SavePath;
                }

                SavePath = Path.Combine(directory, fileName);

                // Auto-detect category from extension
                AutoDetectCategory(fileName);
            }
            catch
            {
                // Ignore URL parsing errors — keep existing SavePath
            }
        }

        private void AutoDetectCategory(string fileName)
        {
            var ext = Path.GetExtension(fileName).ToLowerInvariant();
            
            string category = ext switch
            {
                ".zip" or ".rar" or ".7z" or ".tar" or ".gz" => "Compressed",
                ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt" => "Documents",
                ".mp3" or ".flac" or ".wav" or ".aac" or ".ogg" or ".wma" or ".m4a" => "Music",
                ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".flv" or ".webm" => "Videos",
                ".exe" or ".msi" or ".dmg" or ".pkg" or ".deb" or ".rpm" => "Programs",
                ".apk" or ".xapk" => "APK",
                _ => "General"
            };
            
            SelectedCategory = category;
        }

        private void UpdatePathFromCategory()
        {
            if (CategoryPaths.TryGetValue(SelectedCategory, out var rememberedPath))
            {
                var fileName = Path.GetFileName(SavePath);
                if (!string.IsNullOrEmpty(fileName))
                {
                    SavePath = Path.Combine(rememberedPath, fileName);
                }
            }
        }

        private async Task FetchFileInfoAsync()
        {
            if (string.IsNullOrWhiteSpace(Url)) return;

            IsLoading = true;

            try
            {
                // First try HEAD request (fast, no data transfer)
                using var request = new HttpRequestMessage(HttpMethod.Head, Url);
                using var timeoutCts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);

                if (response.IsSuccessStatusCode)
                {
                    FileSize = response.Content.Headers.ContentLength ?? 0;

                    // Try to get filename from Content-Disposition header
                    if (response.Content.Headers.ContentDisposition?.FileName is { } headerFileName)
                    {
                        var cleanFileName = Path.GetFileName(headerFileName.Trim('"', ' '));
                        if (!string.IsNullOrEmpty(cleanFileName) && cleanFileName is not "." and not ".." &&
                            cleanFileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                        {
                            var directory = Path.GetDirectoryName(SavePath);
                            if (!string.IsNullOrEmpty(directory))
                            {
                                SavePath = Path.Combine(directory, cleanFileName);
                            }
                        }
                    }
                }

                // If HEAD didn't return size, try a range GET for the first byte
                // Many CDNs don't support HEAD but respond to Range requests with Content-Range
                if (FileSize <= 0)
                {
                    using var rangeRequest = new HttpRequestMessage(HttpMethod.Get, Url);
                    rangeRequest.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 0);
                    using var rangeCts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
                    using var rangeResponse = await _httpClient.SendAsync(rangeRequest, HttpCompletionOption.ResponseHeadersRead, rangeCts.Token);

                    if (rangeResponse.Content.Headers.ContentRange?.Length is > 0)
                    {
                        FileSize = rangeResponse.Content.Headers.ContentRange.Length.Value;
                    }
                    else if (rangeResponse.Content.Headers.ContentLength is > 0)
                    {
                        FileSize = rangeResponse.Content.Headers.ContentLength.Value;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to fetch file info: {ex.Message}");
            }
            finally
            {
                IsLoading = false;
            }
        }

        private static string FormatFileSize(long bytes)
        {
            string[] sizes = { "B", "KB", "MB", "GB", "TB" };
            int order = 0;
            double size = bytes;
            
            while (size >= 1024 && order < sizes.Length - 1)
            {
                order++;
                size /= 1024;
            }
            
            return $"{size:0.##} {sizes[order]}";
        }

        #region Event Handlers

        private void AddCategory_Click(object sender, RoutedEventArgs e)
        {
            var inputDialog = new InputDialog("New Category", "Enter category name:");
            inputDialog.Owner = this;
            
            if (inputDialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(inputDialog.ResponseText))
            {
                var newCategory = inputDialog.ResponseText.Trim();
                if (!Categories.Contains(newCategory))
                {
                    Categories.Add(newCategory);
                    SelectedCategory = newCategory;
                }
            }
        }

        private void BrowsePath_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save Download As",
                FileName = Path.GetFileName(SavePath),
                InitialDirectory = Path.GetDirectoryName(SavePath) ?? 
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Filter = "All Files (*.*)|*.*"
            };

            if (dialog.ShowDialog() == true)
            {
                SavePath = dialog.FileName;
                
                var directory = Path.GetDirectoryName(SavePath);
                if (!string.IsNullOrEmpty(directory) && !RecentPaths.Contains(directory))
                {
                    RecentPaths.Insert(0, directory);
                    if (RecentPaths.Count > 10)
                    {
                        RecentPaths.RemoveAt(RecentPaths.Count - 1);
                    }
                }
            }
        }

        private void DownloadLater_Click(object sender, RoutedEventArgs e)
        {
            if (!ValidateInputs()) return;
            
            SaveCategoryPath();
            StartImmediately = false;
            DialogResultOk = true;
            Close();
        }

        private void StartDownload_Click(object sender, RoutedEventArgs e)
        {
            if (!ValidateInputs()) return;
            
            SaveCategoryPath();
            StartImmediately = true;
            DialogResultOk = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResultOk = false;
            Close();
        }

        #endregion

        private bool ValidateInputs()
        {
            if (string.IsNullOrWhiteSpace(Url))
            {
                System.Windows.MessageBox.Show("Please enter a valid URL.", "SwiftGrab", 
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            if (string.IsNullOrWhiteSpace(SavePath))
            {
                System.Windows.MessageBox.Show("Please select a save location.", "SwiftGrab", 
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            // Ensure SavePath has a filename, not just a directory
            var fileName = Path.GetFileName(SavePath);
            if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrEmpty(Path.GetExtension(fileName)))
            {
                // SavePath is a directory — append a generated filename
                var fallbackName = $"download_{DateTime.Now:yyyyMMdd_HHmmss}";
                SavePath = Path.Combine(SavePath, fallbackName);
            }

            // Ensure directory exists
            var directory = Path.GetDirectoryName(SavePath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                try
                {
                    Directory.CreateDirectory(directory);
                }
                catch (Exception ex)
                {
                    System.Windows.MessageBox.Show($"Cannot create directory: {ex.Message}", "SwiftGrab", 
                        MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }
            }

            return true;
        }

        private void SaveCategoryPath()
        {
            if (RememberPath && !string.IsNullOrWhiteSpace(SelectedCategory))
            {
                var directory = Path.GetDirectoryName(SavePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    CategoryPaths[SelectedCategory] = directory;
                }
            }
        }

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    /// <summary>
    /// Simple input dialog for adding new categories.
    /// </summary>
    public class InputDialog : MetroWindow
    {
        private readonly System.Windows.Controls.TextBox _textBox;

        public string ResponseText => _textBox.Text;

        public InputDialog(string title, string prompt)
        {
            Title = title;
            Width = 350;
            Height = 160;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            TitleCharacterCasing = CharacterCasing.Normal;

            var grid = new System.Windows.Controls.Grid { Margin = new Thickness(16) };
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = System.Windows.GridLength.Auto });
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = System.Windows.GridLength.Auto });
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) });
            grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = System.Windows.GridLength.Auto });

            var label = new System.Windows.Controls.TextBlock 
            { 
                Text = prompt, 
                Margin = new Thickness(0, 0, 0, 8),
                FontSize = 13
            };
            System.Windows.Controls.Grid.SetRow(label, 0);
            grid.Children.Add(label);

            _textBox = new System.Windows.Controls.TextBox 
            { 
                Height = 28,
                FontSize = 13
            };
            System.Windows.Controls.Grid.SetRow(_textBox, 1);
            grid.Children.Add(_textBox);

            var buttonPanel = new System.Windows.Controls.StackPanel 
            { 
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0)
            };
            System.Windows.Controls.Grid.SetRow(buttonPanel, 3);

            var okButton = new System.Windows.Controls.Button 
            { 
                Content = "OK", 
                Width = 80,
                Height = 28,
                IsDefault = true,
                Margin = new Thickness(0, 0, 8, 0)
            };
            okButton.Click += (s, e) => { DialogResult = true; Close(); };
            buttonPanel.Children.Add(okButton);

            var cancelButton = new System.Windows.Controls.Button 
            { 
                Content = "Cancel", 
                Width = 80,
                Height = 28,
                IsCancel = true
            };
            cancelButton.Click += (s, e) => { DialogResult = false; Close(); };
            buttonPanel.Children.Add(cancelButton);

            grid.Children.Add(buttonPanel);
            Content = grid;

            Loaded += (s, e) => _textBox.Focus();
        }
    }
}
