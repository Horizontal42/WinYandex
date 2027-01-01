#nullable enable

using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Velopack;
using Velopack.Locators;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI;

public static class Program
{
    private const string InstanceKey = "YMusic_WinUI_SingleInstance_AppKey";
    private const string DefaultAppUserModelId = "velopack.WinYandex";
    private const string LegacyInnoUninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{D418A7C5-F3B0-4A3C-9A52-2A16976F5E3E}_is1";
    private static int _legacyCleanupStarted;

    [DllImport("shell32.dll", SetLastError = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] string AppID);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    private const int ASFW_ANY = -1;

    [STAThread]
    static void Main(string[] args)
    {
        // Velopack MUST run first before WinUI / SingleInstance redirection so install/update/uninstall hooks execute cleanly.
        // Do not override SetAppUserModelId here: Velopack Setup.exe / Update.exe stamp shortcuts (including pinned taskbar
        // shortcuts) with the manifest's shortcutAumid (default "velopack.WinYandex"), so the process AUMID must match.
        VelopackApp.Build()
            // Only apply the specific release approved by UpdateService on exit or restart.
            .SetAutoApplyOnStartup(false)
            .OnFirstRun(_ => TryRunLegacyInnoCleanupInBackground())
            .Run();

        string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YMusic", "startup.log");
        void Log(string msg)
        {
            try
            {
                var logDir = Path.GetDirectoryName(logPath);
                if (!string.IsNullOrEmpty(logDir)) Directory.CreateDirectory(logDir);
                File.AppendAllText(logPath, $"[{DateTime.Now:HH:mm:ss.fff}] [PID:{Process.GetCurrentProcess().Id}] {msg}\n");
            }
            catch { }
        }

        Log("Main entered.");

        try
        {
            string? aumid = VelopackLocator.IsCurrentSet ? VelopackLocator.Current.AppUserModelId : null;
            SetCurrentProcessExplicitAppUserModelID(string.IsNullOrWhiteSpace(aumid) ? DefaultAppUserModelId : aumid);
        }
        catch (Exception ex) { Log($"SetAppID failed: {ex.Message}"); }

        WinRT.ComWrappersSupport.InitializeComWrappers();

        bool isRedirect = DecideRedirection();
        Log($"DecideRedirection returned: {isRedirect}");
        if (isRedirect)
        {
            Log("Exiting due to isRedirect == true.");
            return;
        }

        Log("Calling Application.Start...");
        try
        {
            Application.Start((p) =>
            {
                Log("Application.Start callback invoked.");
                var context = new DispatcherQueueSynchronizationContext(
                    DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                _ = new App();
            });
            Log("Application.Start returned.");
        }
        catch (Exception ex)
        {
            Log($"Application.Start exception: {ex}");
        }
    }

    public static void TryRunLegacyInnoCleanupInBackground()
    {
        if (Interlocked.Exchange(ref _legacyCleanupStarted, 1) != 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YMusic", "startup.log");
            void Log(string msg)
            {
                try { File.AppendAllText(logPath, $"[{DateTime.Now:HH:mm:ss.fff}] [InnoCleanup] {msg}\n"); } catch { }
            }

            try
            {
                await Task.Delay(3000).ConfigureAwait(false);

                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(LegacyInnoUninstallKey);
                if (key == null)
                {
                    return;
                }

                string? rawUninstall = key.GetValue("UninstallString") as string;
                string? installLocation = key.GetValue("InstallLocation") as string;
                if (string.IsNullOrWhiteSpace(rawUninstall))
                {
                    return;
                }

                string uninstallExe = rawUninstall.Trim().Trim('"');
                string? processPath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(processPath))
                {
                    return;
                }

                // Never uninstall ourselves if running from the legacy Inno Setup directory.
                if (!string.IsNullOrWhiteSpace(installLocation))
                {
                    string normalizedInstall = Path.GetFullPath(installLocation.Trim()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    string normalizedProcess = Path.GetFullPath(processPath);
                    if (normalizedProcess.StartsWith(normalizedInstall, StringComparison.OrdinalIgnoreCase))
                    {
                        Log("Skipped: current process is running from legacy Inno Setup install location.");
                        return;
                    }
                }

                if (!File.Exists(uninstallExe))
                {
                    Log($"Skipped: uninstaller not found at {uninstallExe}");
                    return;
                }

                string desktopShortcutPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    "WinYandex.lnk");
                bool hadDesktopShortcut = File.Exists(desktopShortcutPath);

                Log($"Starting silent legacy uninstall: {uninstallExe}");
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = uninstallExe,
                    Arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });

                if (proc != null)
                {
                    bool exited = proc.WaitForExit(30000);
                    Log(exited ? $"Legacy uninstaller exited with code {proc.ExitCode}." : "Legacy uninstaller timed out after 30s.");
                }

                // Inno Setup spawns a detached worker in %TEMP% and exits early; wait for the uninstall key to disappear.
                for (int i = 0; i < 10; i++)
                {
                    using var checkKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(LegacyInnoUninstallKey);
                    if (checkKey == null)
                    {
                        break;
                    }
                    await Task.Delay(500).ConfigureAwait(false);
                }

                // Immediately recreate Velopack shortcuts in case unins000.exe removed the shared WinYandex.lnk.
                var locations = Velopack.Windows.ShortcutLocation.StartMenuRoot;
                if (hadDesktopShortcut)
                {
                    locations |= Velopack.Windows.ShortcutLocation.Desktop;
                }
#pragma warning disable CS0618
                new Velopack.Windows.Shortcuts().CreateShortcutForThisExe(locations);
#pragma warning restore CS0618
                Log($"Recreated Velopack shortcuts ({locations}).");
            }
            catch (Exception ex)
            {
                Log($"Error during legacy Inno cleanup: {ex.Message}");
            }
        });
    }

    private static bool DecideRedirection()
    {
        List<Process>? existingProcesses = null;
        try
        {
            using var currentProcess = Process.GetCurrentProcess();
            existingProcesses = Process.GetProcessesByName(currentProcess.ProcessName)
                .Where(p => p.Id != currentProcess.Id)
                .ToList();

            // 1. Clean up any dead/hung zombie processes if they are not responding
            if (existingProcesses.Count > 0)
            {
                var aliveProcesses = new List<Process>(existingProcesses.Count);
                foreach (var proc in existingProcesses)
                {
                    try
                    {
                        if (!proc.Responding && (DateTime.Now - proc.StartTime) > TimeSpan.FromSeconds(30))
                        {
                            Debug.WriteLine($"[Program] Killing hung zombie process {proc.Id}...");
                            proc.Kill();
                            proc.WaitForExit(1000);
                            proc.Dispose();
                        }
                        else
                        {
                            aliveProcesses.Add(proc);
                        }
                    }
                    catch
                    {
                        proc.Dispose();
                    }
                }
                existingProcesses = aliveProcesses;
            }

            // If no other process of this app is running, any existing AppInstance registration is stale.
            // Reset and become the main instance immediately without attempting a false redirect.
            if (existingProcesses.Count == 0)
            {
                try
                {
                    AppInstance.GetCurrent().UnregisterKey();
                }
                catch { }

                var reg = AppInstance.FindOrRegisterForKey(InstanceKey);
                if (reg.IsCurrent)
                {
                    reg.Activated += OnAppActivated;
                }
                return false;
            }

            AppActivationArguments args = AppInstance.GetCurrent().GetActivatedEventArgs();
            AppInstance mainInstance = AppInstance.FindOrRegisterForKey(InstanceKey);

            if (mainInstance.IsCurrent)
            {
                mainInstance.Activated += OnAppActivated;
                return false;
            }

            // An instance is already running. Allow foreground activation and redirect.
            AllowSetForegroundWindow(ASFW_ANY);
            var redirectTask = mainInstance.RedirectActivationToAsync(args).AsTask();
            bool completed = redirectTask.Wait(2500);

            if (completed)
            {
                return true;
            }

            Debug.WriteLine("[Program] RedirectActivation timed out after 2500ms. Exiting secondary instance without killing main.");
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Program] DecideRedirection error: {ex}");
            return false;
        }
        finally
        {
            if (existingProcesses != null)
            {
                foreach (var proc in existingProcesses)
                {
                    try { proc.Dispose(); } catch { }
                }
            }
        }
    }

    private static void OnAppActivated(object? sender, AppActivationArguments args)
    {
        Task.Run(async () =>
        {
            for (int i = 0; i < 50 && App.MainDispatcherQueue == null; i++)
            {
                await Task.Delay(100);
            }

            App.MainDispatcherQueue?.TryEnqueue(() =>
            {
                try
                {
                    var trayService = App.GetService<ITrayNotificationService>();
                    trayService?.RestoreWindow();
                    App.HandleAppActivation(args);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[Program] Failed to restore window on activation: {ex}");
                }
            });
        });
    }
}
