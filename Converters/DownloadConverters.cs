using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using SwiftGrab.Models;

namespace SwiftGrab.Converters
{
    [ValueConversion(typeof(string), typeof(string))]
    public class FileTypeToIconConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not string fileName || string.IsNullOrEmpty(fileName))
                return "\uE8A5";

            var ext = Path.GetExtension(fileName).ToLowerInvariant();
            return ext switch
            {
                ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".bz2" or ".xz" => "\uF012",
                ".pdf" => "\uEA90",
                ".doc" or ".docx" => "\uE8A5",
                ".xls" or ".xlsx" => "\uE8A5",
                ".ppt" or ".pptx" => "\uE8A5",
                ".txt" or ".rtf" => "\uE8A5",
                ".mp3" or ".flac" or ".wav" or ".aac" or ".ogg" or ".wma" or ".m4a" => "\uE8D6",
                ".exe" or ".msi" => "\uE74C",
                ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".flv" or ".webm" or ".m4v" => "\uE714",
                ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" => "\uEB9F",
                ".iso" or ".img" => "\uE7C3",
                _ => "\uE8A5"
            };
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    [ValueConversion(typeof(DownloadStatus), typeof(WpfBrush))]
    public class StatusToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is DownloadStatus status)
            {
                return status switch
                {
                    DownloadStatus.Downloading => new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(0, 212, 170)),
                    DownloadStatus.Completed => new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(34, 197, 94)),
                    DownloadStatus.Paused => new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(255, 159, 67)),
                    DownloadStatus.Failed => new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(255, 107, 107)),
                    DownloadStatus.Canceled => new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(170, 170, 204)),
                    _ => new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(170, 170, 204))
                };
            }
            return new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(170, 170, 204));
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    [ValueConversion(typeof(DownloadStatus), typeof(string))]
    public class StatusToDisplayConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is DownloadStatus status)
            {
                return status switch
                {
                    DownloadStatus.Pending => "Pending",
                    DownloadStatus.Downloading => "Downloading",
                    DownloadStatus.Paused => "Paused",
                    DownloadStatus.Completed => "Completed",
                    DownloadStatus.Failed => "Failed",
                    DownloadStatus.Canceled => "Canceled",
                    _ => "Unknown"
                };
            }
            return "Unknown";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    [ValueConversion(typeof(DownloadStatus), typeof(Visibility))]
    public class StatusToActionVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is DownloadStatus status)
            {
                var param = parameter as string;
                return param switch
                {
                    "Pause" => status == DownloadStatus.Downloading ? Visibility.Visible : Visibility.Collapsed,
                    "Resume" => status == DownloadStatus.Paused ? Visibility.Visible : Visibility.Collapsed,
                    "Cancel" => status is DownloadStatus.Downloading or DownloadStatus.Paused or DownloadStatus.Pending
                        ? Visibility.Visible : Visibility.Collapsed,
                    "Open" => status == DownloadStatus.Completed ? Visibility.Visible : Visibility.Collapsed,
                    "OpenFolder" => status == DownloadStatus.Completed ? Visibility.Visible : Visibility.Collapsed,
                    "Remove" => status == DownloadStatus.Completed ? Visibility.Visible : Visibility.Collapsed,
                    _ => Visibility.Visible
                };
            }
            return Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}

namespace SwiftGrab.Converters
{
    /// <summary>
    /// Shows an element only when the bound <see cref="DownloadStatus"/> is
    /// <see cref="DownloadStatus.Failed"/>.
    /// </summary>
    /// <remarks>
    /// Added so a failed download can display its ErrorMessage in the list. That property
    /// existed on DownloadItemViewModel but was bound in no XAML file, which is why the UI
    /// never explained why a download stopped.
    /// </remarks>
    [ValueConversion(typeof(DownloadStatus), typeof(Visibility))]
    public class FailedStatusToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is DownloadStatus.Failed ? Visibility.Visible : Visibility.Collapsed;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
