using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace SwiftGrab.Services;

/// <summary>
/// Tells browsers and Windows how to start SwiftGrab. Everything is stored for the current user,
/// so no administrator rights are needed.
/// </summary>
internal static class BrowserRegistration
{
    private const string HostName = "com.swiftgrab.downloader";

    private static readonly string[] BrowserKeys =
    [
        @"Software\Google\Chrome", @"Software\Microsoft\Edge", @"Software\Chromium",
        @"Software\BraveSoftware\Brave-Browser", @"Software\Vivaldi"
    ];

    private static string ManifestPath => Path.Combine(App.AppDataDirectory, HostName + ".json");

    /// <summary>Safe to call on every start. It also repairs the paths after SwiftGrab was moved.</summary>
    public static bool Register(string? executable = null)
    {
        // Windows hides registry changes made by a Store package from other programs.
        if (IsPackaged()) return false;
        executable ??= Environment.ProcessPath!;
        try
        {
            Directory.CreateDirectory(App.AppDataDirectory);
            File.WriteAllText(ManifestPath, CreateManifest(executable));
            foreach (var browser in BrowserKeys)
            {
                using var key = Registry.CurrentUser.CreateSubKey($@"{browser}\NativeMessagingHosts\{HostName}");
                key.SetValue("", ManifestPath);
            }
            return ProtocolHandler.RegisterProtocol(executable);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            System.Diagnostics.Debug.WriteLine($"Browser registration failed: {ex.Message}");
            return false;
        }
    }

    public static void Unregister()
    {
        try
        {
            foreach (var browser in BrowserKeys)
                Registry.CurrentUser.DeleteSubKeyTree($@"{browser}\NativeMessagingHosts\{HostName}", throwOnMissingSubKey: false);
            ProtocolHandler.UnregisterProtocol();
            File.Delete(ManifestPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            System.Diagnostics.Debug.WriteLine($"Browser registration was not fully removed: {ex.Message}");
        }
    }

    internal static string CreateManifest(string executable) => JsonSerializer.Serialize(new
    {
        name = HostName,
        description = "Starts SwiftGrab for the SwiftGrab browser extension",
        path = executable,
        type = "stdio",
        allowed_origins = new[] { NativeHostBridgeService.ExtensionOrigin + "/" }
    }, new JsonSerializerOptions { WriteIndented = true });

    private static bool IsPackaged()
    {
        const int noPackage = 15700;
        var length = 0;
        return GetCurrentPackageFullName(ref length, null) != noPackage;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int length, char[]? name);
}
