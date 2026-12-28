using System.IO;
using System.Threading;
using SwiftGrab.Services;

namespace SwiftGrab;

/// <summary>
/// Entry point. Decides before any window exists whether this process is the application,
/// a helper started by the browser, or a second launch that belongs to the running copy.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Chrome and Edge pass the calling extension's origin as the first argument.
        if (args.Any(a => a.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase)))
            return BrowserLaunchHost.Run(args, Console.OpenStandardInput(), Console.OpenStandardOutput(), SingleInstance.StartApplication);
        if (args is ["--register-browser"]) return BrowserRegistration.Register() ? 0 : 1;
        if (args is ["--unregister-browser"]) { BrowserRegistration.Unregister(); return 0; }
        if (args is ["--check-ui"]) return RunApplication();

        using var instance = SingleInstance.Claim(args.Select(a => File.Exists(a) ? Path.GetFullPath(a) : a).ToArray());
        return instance == null ? 0 : RunApplication();
    }

    private static int RunApplication()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
