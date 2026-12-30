#nullable enable

using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Implementations;
using YMusic.WinUI.Services.Interfaces;
using YMusic.WinUI.ViewModels;
using YMusic.WinUI.Views;

namespace YMusic.WinUI;

public partial class App : Application
{
    public static ShellWindow? MainWindow { get; private set; }
    private Window? _window;

    public static Microsoft.UI.Dispatching.DispatcherQueue? MainDispatcherQueue { get; set; }

    public static IServiceProvider Services { get; private set; } = null!;

    public static ILocalizationService Loc => Services.GetRequiredService<ILocalizationService>();
    public static IDialogService Dialogs => Services.GetRequiredService<IDialogService>();

    public static T GetService<T>() where T : class
    {
        return Services.GetRequiredService<T>();
    }

    private static int _shutdownStarted;

    private static void LogStartup(string msg)
    {
        try
        {
            string logDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YMusic");
            System.IO.Directory.CreateDirectory(logDir);
            string logPath = System.IO.Path.Combine(logDir, "startup.log");
            if (System.IO.File.Exists(logPath) && new System.IO.FileInfo(logPath).Length > 512 * 1024)
            {
                System.IO.File.WriteAllText(logPath, string.Empty);
            }
            System.IO.File.AppendAllText(logPath, $"[{DateTime.Now:HH:mm:ss.fff}] {msg}\n");
        }
        catch { }
    }

    public static void ShutdownServices()
    {
        if (System.Threading.Interlocked.Exchange(ref _shutdownStarted, 1) != 0)
        {
            return;
        }

        try { Services?.GetService<ISettingsService>()?.Flush(); } catch { }
        try { Services?.GetService<IAudioPlayerService>()?.SaveCurrentState(); } catch { }

        if (MainDispatcherQueue?.HasThreadAccess == true)
        {
            try { Services?.GetService<ITrayNotificationService>()?.Dispose(); } catch { }
            try { Services?.GetService<IGameOverlayService>()?.Dispose(); } catch { }
            try { (Services?.GetService<ICustomThemeService>() as IDisposable)?.Dispose(); } catch { }
        }

        try
        {
            var cleanupTask = System.Threading.Tasks.Task.Run(() =>
            {
                try { Services?.GetService<IPlaybackStatisticsService>()?.Dispose(); } catch { }
                try { Services?.GetService<IDiscordRpcService>()?.Dispose(); } catch { }
                try { Services?.GetService<IObsOverlayService>()?.Dispose(); } catch { }
                try { Services?.GetService<IAudioPlayerService>()?.Dispose(); } catch { }
                try { (Services?.GetService<IAudioCacheService>() as IDisposable)?.Dispose(); } catch { }
                try { (Services?.GetService<IEqualizerService>() as IDisposable)?.Dispose(); } catch { }
                try { (Services?.GetService<IFckCensorService>() as IDisposable)?.Dispose(); } catch { }
                try { (Services?.GetService<ISloplessService>() as IDisposable)?.Dispose(); } catch { }
            });
            System.Threading.Tasks.Task.WhenAny(cleanupTask, System.Threading.Tasks.Task.Delay(500)).GetAwaiter().GetResult();
        }
        catch { }
    }

    public App()
    {
        LogStartup("App ctor start.");
        try
        {
            InitializeComponent();
            LogStartup("App InitializeComponent finished.");
            MainDispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            Services = ConfigureServices();
            LogStartup("App ConfigureServices finished.");
        }
        catch (Exception ex)
        {
            LogStartup($"App ctor EXCEPTION: {ex}");
            throw;
        }

        UnhandledException += (sender, e) =>
        {
            string msg = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [CRITICAL UnhandledException]: {e.Message}\n{e.Exception}\nStackTrace:\n{e.Exception?.StackTrace}\n";
            LogStartup(msg);
            System.Diagnostics.Debug.WriteLine(msg);
            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string dir = System.IO.Path.Combine(appData, "YMusic");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "app_debug.log"), msg);
            }
            catch { }
            e.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
        {
            string msg = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [CRITICAL AppDomain.UnhandledException]: {e.ExceptionObject}\n";
            System.Diagnostics.Debug.WriteLine(msg);
            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string dir = System.IO.Path.Combine(appData, "YMusic");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "app_debug.log"), msg);
            }
            catch { }
        };

        TaskScheduler.UnobservedTaskException += (sender, e) =>
        {
            string msg = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [CRITICAL UnobservedTaskException]: {e.Exception?.Message}\n{e.Exception}\n";
            System.Diagnostics.Debug.WriteLine(msg);
            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string dir = System.IO.Path.Combine(appData, "YMusic");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "app_debug.log"), msg);
            }
            catch { }
            e.SetObserved();
        };
    }

    private static IServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        // Core services
        services.AddSingleton<IFlacStreamProxy, FlacStreamProxy>();
        services.AddSingleton<ICredentialStorageService, CredentialStorageService>();
        services.AddSingleton<IPlaybackStateStorageService, PlaybackStateStorageService>();
        services.AddSingleton<IYandexMusicService, YandexMusicService>();
        services.AddSingleton<ILyricsOffsetService, LyricsOffsetService>();
        services.AddSingleton<IFckCensorService, FckCensorService>();
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<ISloplessService, SloplessService>();
        services.AddSingleton<ILocalizationService, LocalizationService>();
        services.AddSingleton<IAudioCacheService, AudioCacheService>();
        services.AddSingleton<IPlaybackStatisticsService, PlaybackStatisticsService>();
        services.AddSingleton<IAudioPlayerService, AudioPlayerService>();
        services.AddSingleton<IEqualizerService, EqualizerService>();
        services.AddSingleton<ITrackPlaybackCoordinator, TrackPlaybackCoordinator>();
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IPinnedItemsService, PinnedItemsService>();
        services.AddSingleton<ITrayNotificationService, TrayNotificationService>();
        services.AddSingleton<IDiscordRpcService, DiscordRpcService>();
        services.AddSingleton<IObsOverlayService, ObsOverlayService>();
        services.AddSingleton<IUpdateService, UpdateService>();
        services.AddSingleton<ISpotifyImportService, SpotifyImportService>();
        services.AddSingleton<IGameOverlayService, GameOverlayService>();
        services.AddSingleton<ICustomThemeService, CustomThemeService>();
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<IDialogService, DialogService>();

        // ViewModels
        services.AddSingleton<PlayerBarViewModel>();
        services.AddSingleton<ShellViewModel>();
        services.AddSingleton<LoginViewModel>();
        services.AddSingleton<WaveViewModel>();
        services.AddSingleton<ExploreViewModel>();
        services.AddSingleton<LikedTracksViewModel>();
        services.AddSingleton<PlaylistsViewModel>();
        services.AddSingleton<SearchViewModel>();
        services.AddSingleton<ArtistViewModel>();
        services.AddSingleton<ProfileViewModel>();

        var provider = services.BuildServiceProvider();
        var fckCensor = provider.GetRequiredService<IFckCensorService>();
        var audioCache = provider.GetRequiredService<IAudioCacheService>();
        var loc = provider.GetRequiredService<ILocalizationService>();
        var settings = provider.GetRequiredService<ISettingsService>();

        // Apply saved language setting
        if (!string.IsNullOrWhiteSpace(settings.Language))
        {
            loc.CurrentLanguage = settings.Language;
        }

        settings.SettingChanged += (s, propName) =>
        {
            if (propName == nameof(ISettingsService.Language) && loc.CurrentLanguage != settings.Language)
            {
                loc.CurrentLanguage = settings.Language;
            }
        };

        loc.LanguageChanged += (s, newLang) =>
        {
            if (settings.Language != newLang)
            {
                settings.Language = newLang;
            }
        };

        Track.IsTrackReplacedChecker = id => fckCensor.IsReplaced(id);
        Track.TrackSpoofGetter = id => fckCensor.GetTrackSpoof(id);
        Track.IsTrackCachedChecker = id => audioCache.IsTrackCached(id);
        Album.AlbumSpoofGetter = id => fckCensor.GetAlbumSpoof(id);

        AppDomain.CurrentDomain.ProcessExit += (s, e) =>
        {
            LogStartup("AppDomain.ProcessExit fired!");
            ShutdownServices();
        };

        return provider;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        LogStartup("OnLaunched entered.");
        try
        {
            var customThemeService = GetService<ICustomThemeService>();
            customThemeService?.Initialize();
            LogStartup("customThemeService initialized.");

            var themeService = GetService<IThemeService>();
            themeService?.PreInitializeResources();
            LogStartup("themeService PreInitializeResources finished.");

            MainWindow = new ShellWindow();
            LogStartup("MainWindow ShellWindow instantiated.");
            _window = MainWindow;
            MainDispatcherQueue = _window.DispatcherQueue;
            themeService?.Initialize();
            LogStartup("themeService initialized.");
            _window.Activate();
            LogStartup("MainWindow activated!");
            MainDispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try { GetService<ITrayNotificationService>()?.InitializeThumbnailButtons(); } catch { }
                try { GetService<IDiscordRpcService>()?.Initialize(); } catch { }
                try { GetService<IObsOverlayService>()?.Initialize(); } catch { }
                try { GetService<IGameOverlayService>()?.Initialize(); } catch { }
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    try { UpdateService.CleanOldUpdates(); } catch { }
                });
                LogStartup("Background services initialized.");
            });
        }
        catch (Exception ex)
        {
            LogStartup($"OnLaunched EXCEPTION: {ex}");
            throw;
        }

        try
        {
            var appArgs = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs();
            HandleAppActivation(appArgs);
        }
        catch { }
    }

    public static void HandleAppActivation(Microsoft.Windows.AppLifecycle.AppActivationArguments args)
    {
        try
        {
            var customThemeService = GetService<ICustomThemeService>();

            if (args.Kind == Microsoft.Windows.AppLifecycle.ExtendedActivationKind.Protocol)
            {
                if (args.Data is Windows.ApplicationModel.Activation.IProtocolActivatedEventArgs proto)
                {
                    customThemeService?.HandleActivation(proto.Uri.AbsoluteUri);
                    return;
                }
            }
            else if (args.Kind == Microsoft.Windows.AppLifecycle.ExtendedActivationKind.File)
            {
                if (args.Data is Windows.ApplicationModel.Activation.IFileActivatedEventArgs fileArgs && fileArgs.Files.Count > 0)
                {
                    customThemeService?.HandleActivation(fileArgs.Files[0].Path);
                    return;
                }
            }
            else if (args.Kind.ToString() == "CommandLineLaunch")
            {
                if (args.Data != null)
                {
                    var opProp = args.Data.GetType().GetProperty("Operation");
                    var op = opProp?.GetValue(args.Data);
                    var argsProp = op?.GetType().GetProperty("Arguments");
                    string? rawArgs = argsProp?.GetValue(op) as string;
                    if (!string.IsNullOrWhiteSpace(rawArgs))
                    {
                        string[] parts = ParseCommandLine(rawArgs);
                        foreach (var part in parts)
                        {
                            if (part.StartsWith("winyandex://", StringComparison.OrdinalIgnoreCase) ||
                                part.EndsWith(".wytheme", StringComparison.OrdinalIgnoreCase) ||
                                part.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                            {
                                customThemeService?.HandleActivation(part);
                                return;
                            }
                        }
                        customThemeService?.HandleActivation(rawArgs);
                        return;
                    }
                }
            }
            else if (args.Kind == Microsoft.Windows.AppLifecycle.ExtendedActivationKind.Launch)
            {
                if (args.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launchArgs && !string.IsNullOrWhiteSpace(launchArgs.Arguments))
                {
                    customThemeService?.HandleActivation(launchArgs.Arguments);
                    return;
                }
            }

            // Fallback: check Environment.GetCommandLineArgs
            var envArgs = Environment.GetCommandLineArgs();
            for (int i = 1; i < envArgs.Length; i++)
            {
                string arg = envArgs[i];
                if (arg.StartsWith("winyandex://", StringComparison.OrdinalIgnoreCase) ||
                    arg.EndsWith(".wytheme", StringComparison.OrdinalIgnoreCase) ||
                    arg.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    customThemeService?.HandleActivation(arg);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[App] HandleAppActivation error: {ex.Message}");
        }
    }

    private static string[] ParseCommandLine(string cmdLine)
    {
        if (string.IsNullOrWhiteSpace(cmdLine)) return Array.Empty<string>();
        var matches = System.Text.RegularExpressions.Regex.Matches(cmdLine, @"[\""].+?[\""]|[^ ]+");
        var list = new List<string>();
        foreach (System.Text.RegularExpressions.Match m in matches)
        {
            list.Add(m.Value.Trim('"'));
        }
        return list.ToArray();
    }
}
