using System;
using System.Collections.ObjectModel;
using System.Windows.Threading;

using WpfApp = System.Windows.Application;

namespace SwiftGrab.Services
{
    /// <summary>
    /// In-app toast notification service. Displays non-intrusive notifications
    /// for download completions, failures, and system events.
    /// </summary>
    public class NotificationService
    {
        private static readonly Lazy<NotificationService> _instance = new(() => new NotificationService());
        public static NotificationService Instance => _instance.Value;

        /// <summary>
        /// Active notifications to display. Bind this to a UI control.
        /// </summary>
        public ObservableCollection<ToastNotification> Notifications { get; } = new();

        /// <summary>
        /// Shows a success toast notification.
        /// </summary>
        public void ShowSuccess(string title, string message, TimeSpan? duration = null)
        {
            Show(new ToastNotification
            {
                Title = title,
                Message = message,
                Type = NotificationType.Success,
                Duration = duration ?? TimeSpan.FromSeconds(5)
            });
        }

        /// <summary>
        /// Shows an error toast notification.
        /// </summary>
        public void ShowError(string title, string message, TimeSpan? duration = null)
        {
            Show(new ToastNotification
            {
                Title = title,
                Message = message,
                Type = NotificationType.Error,
                Duration = duration ?? TimeSpan.FromSeconds(8)
            });
        }

        /// <summary>
        /// Shows an informational toast notification.
        /// </summary>
        public void ShowInfo(string title, string message, TimeSpan? duration = null)
        {
            Show(new ToastNotification
            {
                Title = title,
                Message = message,
                Type = NotificationType.Info,
                Duration = duration ?? TimeSpan.FromSeconds(4)
            });
        }

        /// <summary>
        /// Shows a warning toast notification.
        /// </summary>
        public void ShowWarning(string title, string message, TimeSpan? duration = null)
        {
            Show(new ToastNotification
            {
                Title = title,
                Message = message,
                Type = NotificationType.Warning,
                Duration = duration ?? TimeSpan.FromSeconds(6)
            });
        }

        /// <summary>
        /// Shows a completion notification with action buttons.
        /// </summary>
        public void ShowCompletion(string title, string message, string? filePath)
        {
            var notification = new ToastNotification
            {
                Title = title,
                Message = message,
                Type = NotificationType.Success,
                Duration = TimeSpan.FromSeconds(10),
                FilePath = filePath
            };

            if (!string.IsNullOrEmpty(filePath))
            {
                notification.Actions.Add(new ToastAction
                {
                    Text = "Open File",
                    Glyph = "\uE8A7",
                    ActionName = "OpenFile",
                    Parent = notification
                });
                notification.Actions.Add(new ToastAction
                {
                    Text = "Open Folder",
                    Glyph = "\uE838",
                    ActionName = "OpenFolder",
                    Parent = notification
                });
            }

            notification.Actions.Add(new ToastAction
            {
                Text = "Dismiss",
                Glyph = "\uE711",
                ActionName = "Dismiss",
                Parent = notification
            });

            Show(notification);
        }

        private void Show(ToastNotification notification)
        {
            if (!SettingsService.CurrentSettings.ShowNotifications)
                return;

            WpfApp.Current?.Dispatcher?.Invoke(() =>
            {
                Notifications.Add(notification);

                // Auto-remove after duration
                var timer = new DispatcherTimer { Interval = notification.Duration };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    Notifications.Remove(notification);
                };
                timer.Start();

                // Keep max 5 notifications visible
                while (Notifications.Count > 5)
                {
                    Notifications.RemoveAt(0);
                }
            });
        }

        /// <summary>
        /// Dismisses a specific notification.
        /// </summary>
        public void Dismiss(ToastNotification notification)
        {
            WpfApp.Current?.Dispatcher?.Invoke(() =>
            {
                Notifications.Remove(notification);
            });
        }

        /// <summary>
        /// Performs a named action on a notification (e.g. "OpenFile", "OpenFolder", "Dismiss").
        /// </summary>
        public void PerformAction(ToastNotification notification, string actionName)
        {
            switch (actionName)
            {
                case "OpenFile":
                    if (!string.IsNullOrEmpty(notification.FilePath) && System.IO.File.Exists(notification.FilePath))
                    {
                        try
                        {
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                            {
                                FileName = notification.FilePath,
                                UseShellExecute = true
                            });
                        }
                        catch { }
                    }
                    Dismiss(notification);
                    break;

                case "OpenFolder":
                    if (!string.IsNullOrEmpty(notification.FilePath))
                    {
                        try
                        {
                            var dir = System.IO.Path.GetDirectoryName(notification.FilePath);
                            if (!string.IsNullOrEmpty(dir))
                            {
                                System.Diagnostics.Process.Start("explorer.exe",
                                    $"/select,\"{notification.FilePath}\"");
                            }
                        }
                        catch { }
                    }
                    Dismiss(notification);
                    break;

                case "Dismiss":
                    Dismiss(notification);
                    break;
            }
        }
    }

    /// <summary>
    /// Represents an action that can be taken on a notification.
    /// </summary>
    public class ToastAction
    {
        public string Text { get; set; } = string.Empty;
        public string Glyph { get; set; } = string.Empty;
        public string ActionName { get; set; } = string.Empty;
        public ToastNotification? Parent { get; set; }
    }

    /// <summary>
    /// Represents a single toast notification.
    /// </summary>
    public class ToastNotification
    {
        public string Title { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public NotificationType Type { get; set; } = NotificationType.Info;
        public TimeSpan Duration { get; set; } = TimeSpan.FromSeconds(5);
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        /// <summary>
        /// Optional file path for Open/OpenFolder actions.
        /// </summary>
        public string? FilePath { get; set; }

        /// <summary>
        /// Action buttons shown on the notification.
        /// </summary>
        public List<ToastAction> Actions { get; set; } = new();

        /// <summary>
        /// Whether this notification has action buttons.
        /// </summary>
        public bool HasActions => Actions.Count > 0;

        /// <summary>
        /// Icon glyph from Segoe MDL2 Assets based on notification type.
        /// </summary>
        public string IconGlyph => Type switch
        {
            NotificationType.Success => "\uE73E",  // Checkmark
            NotificationType.Error => "\uEA39",     // Error badge
            NotificationType.Warning => "\uE7BA",   // Warning
            NotificationType.Info => "\uE946",      // Info
            _ => "\uE946"
        };

        /// <summary>
        /// Accent color based on notification type.
        /// </summary>
        public string AccentHex => Type switch
        {
            NotificationType.Success => "#FF00D4AA",
            NotificationType.Error => "#FFFF6B6B",
            NotificationType.Warning => "#FFFF9F43",
            NotificationType.Info => "#FF3B82F6",
            _ => "#FF3B82F6"
        };
    }

    public enum NotificationType
    {
        Info,
        Success,
        Warning,
        Error
    }
}
