using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using SwiftGrab.Services;

using WpfApplication = System.Windows.Application;
using WpfMessageBox = System.Windows.MessageBox;

namespace SwiftGrab.Helpers
{
    public static class ProcessHelper
    {
        public static void ShowPostDownloadPopup(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return;

            WpfApplication.Current.Dispatcher.Invoke(() =>
            {
                var result = WpfMessageBox.Show(
                    $"Download of '{Path.GetFileName(filePath)}' is complete.\n\nWould you like to open the file now?",
                    "Download Complete",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Information);

                if (result == MessageBoxResult.Yes)
                {
                    OpenFile(filePath);
                }
                else if (result == MessageBoxResult.No)
                {
                    OpenFolder(filePath);
                }
            });
        }

        public static void OpenFile(string filePath)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = filePath,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                NotificationService.Instance.ShowError("Error Opening File", ex.Message);
            }
        }

        public static void OpenFolder(string filePath)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{filePath}\"",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                NotificationService.Instance.ShowError("Error Opening Folder", ex.Message);
            }
        }
    }
}
