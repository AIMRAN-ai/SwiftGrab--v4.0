using System;
using System.Collections.ObjectModel;
using Microsoft.Extensions.Logging;

namespace SwiftGrab.Services
{
    public enum DiagnosticSeverity
    {
        Info,
        Warning,
        Error
    }

    public sealed record DiagnosticMessage(
        DiagnosticSeverity Severity,
        string Title,
        string Message,
        DateTimeOffset Timestamp,
        Exception? Exception = null);

    /// <summary>
    /// Centralized diagnostics service so all parts of the app report errors consistently.
    /// </summary>
    public sealed class AppDiagnostics
    {
        private readonly ILogger<AppDiagnostics> _logger;

        public ObservableCollection<DiagnosticMessage> Messages { get; } = new();

        public event EventHandler<DiagnosticMessage>? MessageReported;

        public AppDiagnostics(ILogger<AppDiagnostics> logger)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public void ReportInfo(string title, string message) => Report(DiagnosticSeverity.Info, title, message, null);

        public void ReportWarning(string title, string message) => Report(DiagnosticSeverity.Warning, title, message, null);

        public void ReportError(string title, string message, Exception? exception = null) =>
            Report(DiagnosticSeverity.Error, title, message, exception);

        public void ReportException(string title, Exception exception, string? message = null)
        {
            ArgumentNullException.ThrowIfNull(exception);
            Report(DiagnosticSeverity.Error, title, message ?? exception.Message, exception);
        }

        private void Report(DiagnosticSeverity severity, string title, string message, Exception? exception)
        {
            if (string.IsNullOrWhiteSpace(title))
                title = "SwiftGrab";

            if (string.IsNullOrWhiteSpace(message))
                message = "An unexpected error occurred.";

            var entry = new DiagnosticMessage(severity, title, message, DateTimeOffset.Now, exception);

            try
            {
                Messages.Insert(0, entry);
            }
            catch
            {
            }

            try
            {
                switch (severity)
                {
                    case DiagnosticSeverity.Info:
                        _logger.LogInformation(exception, "{Title}: {Message}", title, message);
                        break;
                    case DiagnosticSeverity.Warning:
                        _logger.LogWarning(exception, "{Title}: {Message}", title, message);
                        break;
                    case DiagnosticSeverity.Error:
                        _logger.LogError(exception, "{Title}: {Message}", title, message);
                        break;
                }
            }
            catch
            {
            }

            try
            {
                MessageReported?.Invoke(this, entry);
            }
            catch
            {
            }
        }
    }
}
