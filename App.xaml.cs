using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SwiftGrab.Services;
using SwiftGrab.Services.StreamCapture;
using SwiftGrab.ViewModels;
using SwiftGrab.Views;
using System;
using System.IO;
using System.Windows;

namespace SwiftGrab
{
    public partial class App : System.Windows.Application
    {
        public static IServiceProvider Services { get; private set; } = null!;
        private static readonly bool CheckUi = Environment.GetCommandLineArgs().Skip(1).SequenceEqual(["--check-ui"]);
        public static string AppDataDirectory { get; } = CheckUi
            ? Directory.CreateTempSubdirectory("SwiftGrab-check-").FullName
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SwiftGrab");

        public static new App Current => (App)System.Windows.Application.Current;

        public MainViewModel MainViewModel { get; private set; } = null!;

        protected override void OnStartup(StartupEventArgs e)
        {
            try
            {
                System.IO.Directory.CreateDirectory(AppDataDirectory);

                var services = new ServiceCollection();
                ConfigureServices(services);
                Services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

                MainViewModel = Services.GetRequiredService<MainViewModel>();

                base.OnStartup(e);

                Services.GetRequiredService<IThemeService>();
                var window = Services.GetRequiredService<MainWindow>();
                MainWindow = window;
                if (CheckUi)
                {
                    // Construct the dialogs without showing them or starting network operations.
                    _ = new AddUrlDialog();
                    _ = new DownloadFileInfoDialog();
                    _ = new VideoResolutionDialog("https://example.invalid/video");
                    _ = new ActiveDownloadWindow();
                    _ = new BatchDownloadDialog();
                    _ = new SettingsWindow();
                    new BrowserExtensionDialog().CheckCardAnimation();
                    window.ContentRendered += (_, _) => window.Close();
                }
                void Reveal() => window.RestoreFromTray();
                if (!CheckUi && SettingsService.CurrentSettings.EnableBrowserIntegration)
                {
                    var bridge = Services.GetRequiredService<NativeHostBridgeService>();
                    bridge.Accept = job => Dispatcher.Invoke(() =>
                        {
                            if (!MainViewModel.AcceptBrowserJob(job)) return false;
                            // Show the download, but never pull focus from an open SwiftGrab dialog.
                            if (window.OwnedWindows.Count == 0) Dispatcher.InvokeAsync(Reveal);
                            return true;
                        },
                        System.Windows.Threading.DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(3));
                    bridge.Recent = () => Dispatcher.Invoke(() => new
                    {
                        status = "ok",
                        downloads = MainViewModel.Downloads.Take(5).Select(d => new
                        {
                            fileName = d.Model.FileName, size = d.Model.TotalBytes,
                            progress = d.Model.Progress, status = d.Model.Status.ToString()
                        }).ToArray()
                    });
                    bridge.GetActiveDownloadCount = () => Services.GetRequiredService<DownloadManager>().ActiveDownloadCount;
                    bridge.GetCompletedDownloadCount = () => Dispatcher.Invoke(() =>
                        MainViewModel.Downloads.Count(d => d.Status == Models.DownloadStatus.Completed));
                    bridge.OpenAppRequested += (_, _) => Dispatcher.InvokeAsync(Reveal);
                    bridge.OpenHistoryRequested += (_, _) => Dispatcher.InvokeAsync(Reveal);
                    bridge.Start();
                    if (!bridge.IsRunning) MainViewModel.Status = "Browser connection unavailable. Check port 19615 or close the program that uses it.";
                }
                window.Show();
                if (CheckUi) return;
                SingleInstance.Activated = args => Dispatcher.InvokeAsync(() =>
                {
                    Reveal();
                    foreach (var source in args) window.HandleActivation(source);
                });
                PrepareInBackground();
                foreach (var source in e.Args)
                    window.HandleActivation(source);
            }
            catch (Exception ex)
            {
                var detail = ex.ToString();
                try
                {
                    System.IO.File.WriteAllText(
                        Path.Combine(Path.GetTempPath(), "SwiftGrab_crash.log"),
                        $"Time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{detail}");
                }
                catch { }
                if (!CheckUi)
                    System.Windows.MessageBox.Show(
                        $"SwiftGrab encountered a critical error during startup and cannot continue:\n\n{ex.Message}",
                        "SwiftGrab - Startup Error",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                Shutdown(-1);
            }
        }

        /// <summary>Installs missing tools and repairs the browser connection without delaying the window.</summary>
        private void PrepareInBackground() => Task.Run(async () =>
        {
            if (SettingsService.CurrentSettings.EnableBrowserIntegration) BrowserRegistration.Register();
            try { Services.GetRequiredService<BrowserExtensionManagerService>().RefreshInstalledExtension(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine($"Extension refresh failed: {ex.Message}");
            }
            var missing = await Services.GetRequiredService<ToolsManager>().PrepareAllAsync();
            if (missing.Count > 0)
                MainViewModel.Status = $"Not installed: {string.Join(", ", missing)}. SwiftGrab tries again when they are needed.";
        });

        protected override void OnExit(ExitEventArgs e)
        {
            SingleInstance.Activated = null;
            if (Services is IAsyncDisposable container)
                Task.Run(async () => await container.DisposeAsync()).GetAwaiter().GetResult();
            if (CheckUi)
            {
                try { Directory.Delete(AppDataDirectory, recursive: true); }
                catch (IOException) { /* A delayed settings write may still be finishing. */ }
            }
            base.OnExit(e);
        }

        internal static void ConfigureServices(IServiceCollection services)
        {
            services.AddLogging(builder => builder.AddDebug());

            services.AddHttpClient();

            // Process execution is behind an interface so YtDlpService and ToolsManager
            // are unit-testable without yt-dlp/ffmpeg installed. Tests substitute a fake.
            services.AddSingleton<IProcessRunner>(ProcessRunner.Default);

            services.AddSingleton<MainWindow>();
            services.AddSingleton<MainViewModel>();
            services.AddSingleton<SettingsService>();
            services.AddSingleton<Services.Engines.ExternalEngines>();
            services.AddSingleton<DownloadManager>();
            services.AddSingleton(_ => DownloadHistoryService.Instance);
            services.AddSingleton<ToolsManager>();
            services.AddTransient<YtDlpService>();
            services.AddSingleton<Func<YtDlpService>>(sp => () => sp.GetRequiredService<YtDlpService>());
            services.AddSingleton<VideoDownloadService>();
            services.AddSingleton(sp => new Lazy<TorrentDownloadService>(() => sp.GetRequiredService<TorrentDownloadService>()));
            services.AddSingleton(sp =>
            {
                var settings = sp.GetRequiredService<SettingsService>().Settings;
                return new TorrentDownloadService(new Models.TorrentSettings
                {
                    DefaultSavePath = settings.DefaultDownloadFolder,
                    ListenPort = settings.TorrentListenPort,
                    EnableDht = settings.EnableDht,
                    EnableUpnp = settings.EnableUpnp,
                    EnableNatPmp = settings.EnableNatPmp,
                    MaxConnections = settings.MaxTorrentConnections,
                    AutoStartDownloads = false
                });
            });
            services.AddSingleton<IAcrylicBackdropService, AcrylicBackdropService>();
            services.AddSingleton<BrowserIntegrationService>();
            services.AddSingleton<BrowserExtensionManagerService>();
            services.AddSingleton<NativeHostBridgeService>();
            services.AddSingleton<ThemeService>();
            services.AddSingleton<ThemeSettingsManager>();
            services.AddSingleton<WindowManager>();
            services.AddSingleton<WindowFocusCoordinator>();
            services.AddSingleton(_ => NotificationService.Instance);
            services.AddSingleton<AppDiagnostics>();
            services.AddSingleton(_ => AppIconService.Instance);
            services.AddSingleton(_ => DownloadHealthMonitor.Instance);

            services.AddSingleton<IThemeService>(sp => sp.GetRequiredService<ThemeService>());
            services.AddSingleton<IWindowManager>(sp => sp.GetRequiredService<WindowManager>());
            services.AddSingleton<IWindowFocusCoordinator>(sp => sp.GetRequiredService<WindowFocusCoordinator>());
            services.AddSingleton<ILogoManager, LogoManager>();

            services.AddSingleton<ISettingsService>(sp => sp.GetRequiredService<SettingsService>());
            services.AddSingleton<IDownloadHistoryService>(sp => sp.GetRequiredService<DownloadHistoryService>());
            services.AddSingleton<FFmpegService>();
            services.AddSingleton<IStreamCaptureService, StreamCaptureService>();
            services.AddSingleton<SwiftGrab.Services.StreamCapture.NativeMessagingHost>();

            services.AddTransient<SettingsWindow>();
        }
    }
}
