using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using SwiftGrab.Services;
using Clipboard = System.Windows.Clipboard;

namespace SwiftGrab.Views;

/// <summary>
/// One entry in the "Browser Cookies" dropdown.
/// </summary>
/// <param name="DisplayName">Text shown to the user.</param>
/// <param name="Value">
/// The value yt-dlp expects for --cookies-from-browser, or null for "None".
/// </param>
public sealed record CookieBrowserOption(string DisplayName, string? Value)
{
    /// <summary>The "do not use cookies" entry.</summary>
    public static readonly CookieBrowserOption None = new("None", null);

    /// <summary>Every option, in display order.</summary>
    public static IReadOnlyList<CookieBrowserOption> All { get; } = new[]
    {
        None,
        new CookieBrowserOption("Chrome", "chrome"),
        new CookieBrowserOption("Edge", "edge"),
        new CookieBrowserOption("Firefox", "firefox"),
        new CookieBrowserOption("Brave", "brave"),
        new CookieBrowserOption("Opera", "opera"),
        new CookieBrowserOption("Vivaldi", "vivaldi"),
        new CookieBrowserOption("Chromium", "chromium")
    };

    public override string ToString() => DisplayName;
}

public partial class SettingsWindow
{
    private ToolsManager? _toolsManager;
    private ToolHealthReport? _lastToolReport;

    private ToolsManager Tools =>
        _toolsManager ??= (ToolsManager)App.Services.GetRequiredService(typeof(ToolsManager));

    private YtDlpService YtDlp =>
        (YtDlpService)App.Services.GetRequiredService(typeof(YtDlpService));

    /// <summary>
    /// Fills the cookie dropdown, preserving the saved selection when possible.
    /// </summary>
    private void PopulateCookieBrowsers(string? savedBrowser)
    {
        CookieBrowserCombo.ItemsSource = CookieBrowserOption.All;

        var selected = CookieBrowserOption.All.FirstOrDefault(o =>
            string.Equals(o.Value, savedBrowser, StringComparison.OrdinalIgnoreCase));

        CookieBrowserCombo.SelectedItem = selected ?? CookieBrowserOption.None;
    }

    // ------------------------------------------------------------------ Tools tab

    private async void RefreshTools_Click(object sender, RoutedEventArgs e)
    {
        await RefreshToolStatusAsync().ConfigureAwait(true);
    }

    private async Task RefreshToolStatusAsync()
    {
        ToolsActionText.Text = "Checking tools...";

        try
        {
            _lastToolReport = await Tools.DiagnoseAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ToolsActionText.Text = $"Diagnostics failed: {ex.Message}";
            return;
        }

        var report = _lastToolReport;

        YtDlpStatusText.Text = $"{DescribeStatus(report.YtDlpStatus)} — {report.YtDlpPath}";
        YtDlpVersionText.Text = report.YtDlpVersion is null
            ? string.Empty
            : $"Version {report.YtDlpVersion} ({report.YtDlpSizeBytes:N0} bytes)";

        FFmpegStatusText.Text = $"{DescribeStatus(report.FFmpegStatus)} — {report.FFmpegPath}";
        FFmpegVersionText.Text = report.FFmpegVersion is null
            ? string.Empty
            : $"{report.FFmpegVersion} ({report.FFmpegSizeBytes:N0} bytes)";

        HelperStatusText.Text = $"aria2: {DescribeStatus(report.Aria2Status)}\nDeno: {DescribeStatus(report.DenoStatus)}";
        HelperVersionText.Text = string.Join("\n", new[] { report.Aria2Version, report.DenoVersion }.OfType<string>());

        ToolsActionText.Text = report.AllReady
            ? string.Empty
            : "One or more tools are unusable. Reinstall the affected tool, then press Refresh.";
    }

    private static string DescribeStatus(ToolStatus status) => status switch
    {
        ToolStatus.Ready => "Ready",
        ToolStatus.Missing => "Not installed",
        ToolStatus.Corrupt => "Installed but empty (corrupt download)",
        ToolStatus.NotExecutable => "Installed but will not run",
        _ => "Unknown"
    };

    private async void UpdateYtDlp_Click(object sender, RoutedEventArgs e)
    {
        ToolsActionText.Text = "Updating yt-dlp...";

        var ytdlp = YtDlp;
        var ok = await ytdlp.TryUpdateYtDlpAsync().ConfigureAwait(true);

        ToolsActionText.Text = ok ? "yt-dlp updated." : "yt-dlp update failed.";
        await RefreshToolStatusAsync().ConfigureAwait(true);
    }

    private async void RepairYtDlp_Click(object sender, RoutedEventArgs e)
    {
        ToolsActionText.Text = "Downloading yt-dlp...";

        try
        {
            await Tools.DownloadYtDlpAsync().ConfigureAwait(true);
            ToolsActionText.Text = "yt-dlp reinstalled.";
        }
        catch (Exception ex)
        {
            ToolsActionText.Text = $"yt-dlp reinstall failed: {ex.Message}";
        }

        await RefreshToolStatusAsync().ConfigureAwait(true);
    }

    private async void RepairFFmpeg_Click(object sender, RoutedEventArgs e)
    {
        ToolsActionText.Text = "Downloading FFmpeg...";

        try
        {
            await Tools.DownloadFFmpegAsync().ConfigureAwait(true);
            ToolsActionText.Text = "FFmpeg reinstalled.";
        }
        catch (Exception ex)
        {
            ToolsActionText.Text = $"FFmpeg reinstall failed: {ex.Message}";
        }

        await RefreshToolStatusAsync().ConfigureAwait(true);
    }

    private async void RepairHelpers_Click(object sender, RoutedEventArgs e)
    {
        ToolsActionText.Text = "Downloading aria2 and Deno...";
        string result;
        try
        {
            await Tools.ReinstallHelpersAsync().ConfigureAwait(true);
            result = "aria2 and Deno reinstalled.";
        }
        catch (Exception ex) { result = $"Reinstall failed: {ex.Message}"; }
        await RefreshToolStatusAsync().ConfigureAwait(true);
        ToolsActionText.Text = result;
    }

    private async void InstallMissing_Click(object sender, RoutedEventArgs e)
    {
        ToolsActionText.Text = "Installing missing tools...";
        var missing = await Task.Run(() => Tools.PrepareAllAsync()).ConfigureAwait(true);
        await RefreshToolStatusAsync().ConfigureAwait(true);
        ToolsActionText.Text = missing.Count == 0 ? "All tools are installed."
            : $"Could not install {string.Join(", ", missing)}. Check your connection and try again.";
    }

    private void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var text = _lastToolReport?.ToDisplayString() ?? "No diagnostics have been collected yet. Press Refresh first.";
        Clipboard.SetText(text);
        ToolsActionText.Text = "Diagnostics copied to clipboard.";
    }
}