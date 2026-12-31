#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;
using YMusic.WinUI.ViewModels;

namespace YMusic.WinUI.Services.Implementations;

public sealed class CustomThemeService : ICustomThemeService, IDisposable
{
    private static readonly HttpClient s_httpClient = new() { Timeout = TimeSpan.FromSeconds(20) };
    private const string CommunityThemesCatalogUrl = "https://raw.githubusercontent.com/pixiemays/winyandex-themes/main/community_themes.json";

    private readonly ISettingsService _settingsService;
    private readonly List<CustomTheme> _themes = new();
    private readonly object _lock = new();

    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;

    public string ThemesDirectory { get; }

    public IReadOnlyList<CustomTheme> Themes
    {
        get
        {
            lock (_lock)
            {
                return _themes.ToList();
            }
        }
    }

    public CustomTheme? ActiveCustomTheme
    {
        get
        {
            string themeKey = _settingsService.AppTheme;
            return GetThemeById(themeKey);
        }
    }

    public event EventHandler? ThemesChanged;
    public event EventHandler<CustomTheme>? ActiveThemeReloaded;

    public CustomThemeService(ISettingsService settingsService)
    {
        _settingsService = settingsService;

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        ThemesDirectory = Path.Combine(appData, "WinYandex", "Themes");
    }

    private bool _isInitialized;

    public void Initialize()
    {
        lock (_lock)
        {
            if (_isInitialized || _disposed) return;
            _isInitialized = true;
        }
        string themeKey = _settingsService.AppTheme;
        bool isBuiltIn = string.IsNullOrWhiteSpace(themeKey) ||
                         themeKey.Equals("dark", StringComparison.OrdinalIgnoreCase) ||
                         themeKey.Equals("light", StringComparison.OrdinalIgnoreCase) ||
                         themeKey.Equals("system", StringComparison.OrdinalIgnoreCase);

        void InitCore()
        {
            try
            {
                Directory.CreateDirectory(ThemesDirectory);
                EnsureDefaultTemplates();
                ReloadThemesInternal();
                StartDirectoryWatcher();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CustomThemeService] Initialize error: {ex.Message}");
            }
        }

        if (isBuiltIn)
        {
            _ = Task.Run(() =>
            {
                InitCore();
                RegisterProtocolAndAssociations();
            });
        }
        else
        {
            InitCore();
            _ = Task.Run(RegisterProtocolAndAssociations);
        }
    }

    private void EnsureDefaultTemplates()
    {
        try
        {
            if (!Directory.Exists(ThemesDirectory))
            {
                Directory.CreateDirectory(ThemesDirectory);
            }

            // Readme helper
            string readmePath = Path.Combine(ThemesDirectory, "README.txt");
            if (!File.Exists(readmePath))
            {
                File.WriteAllText(readmePath,
                    "Папка пользовательских тем WinYandex.\r\n" +
                    "Вы можете добавлять темы в формате .json или архивы .wytheme (.zip).\r\n" +
                    "Изменения в файлах тем подхватываются на лету при сохранении (Ctrl+S)!\r\n");
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CustomThemeService] EnsureDefaultTemplates error: {ex.Message}");
        }
    }

    private static string? TryReadFileWithRetry(string filePath, int maxRetries = 6, int delayMs = 60)
    {
        for (int i = 0; i < maxRetries; i++)
        {
            try
            {
                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(fs);
                return reader.ReadToEnd();
            }
            catch (IOException)
            {
                if (i == maxRetries - 1) return null;
                Thread.Sleep(delayMs);
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    private void ReloadThemesInternal()
    {
        lock (_lock)
        {
            _themes.Clear();

            if (!Directory.Exists(ThemesDirectory)) return;

            var jsonFiles = Directory.GetFiles(ThemesDirectory, "*.json", SearchOption.AllDirectories);
            foreach (var file in jsonFiles)
            {
                try
                {
                    string? content = TryReadFileWithRetry(file);
                    if (string.IsNullOrWhiteSpace(content)) continue;

                    var theme = JsonSerializer.Deserialize<CustomTheme>(content);
                    if (theme != null)
                    {
                        theme.FilePath = file;
                        if (string.IsNullOrWhiteSpace(theme.Id))
                        {
                            theme.Id = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
                        }
                        if (string.IsNullOrWhiteSpace(theme.Name))
                        {
                            theme.Name = Path.GetFileNameWithoutExtension(file);
                        }
                        _themes.Add(theme);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[CustomThemeService] Failed to parse theme '{file}': {ex.Message}");
                }
            }
        }

        App.MainDispatcherQueue?.TryEnqueue(() =>
        {
            ThemesChanged?.Invoke(this, EventArgs.Empty);

            var active = ActiveCustomTheme;
            if (active != null)
            {
                ActiveThemeReloaded?.Invoke(this, active);
            }
        });
    }

    private void StartDirectoryWatcher()
    {
        try
        {
            _watcher = new FileSystemWatcher(ThemesDirectory)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName,
                Filter = "*.json",
                EnableRaisingEvents = true
            };

            _watcher.Changed += OnFileSystemChanged;
            _watcher.Created += OnFileSystemChanged;
            _watcher.Deleted += OnFileSystemChanged;
            _watcher.Renamed += OnFileSystemChanged;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CustomThemeService] FileSystemWatcher error: {ex.Message}");
        }
    }

    private bool _disposed;

    private void OnFileSystemChanged(object sender, FileSystemEventArgs e)
    {
        lock (_lock)
        {
            if (_disposed) return;
            if (_debounceTimer == null)
            {
                _debounceTimer = new Timer(_ =>
                {
                    if (!_disposed) ReloadThemesInternal();
                }, null, 250, Timeout.Infinite);
            }
            else
            {
                _debounceTimer.Change(250, Timeout.Infinite);
            }
        }
    }

    public CustomTheme? GetThemeById(string idOrKey)
    {
        if (string.IsNullOrWhiteSpace(idOrKey)) return null;

        string clean = idOrKey.Trim();
        if (clean.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
        {
            clean = clean.Substring("custom:".Length).Trim();
        }

        lock (_lock)
        {
            return _themes.FirstOrDefault(t =>
                t.Id.Equals(clean, StringComparison.OrdinalIgnoreCase) ||
                t.Name.Equals(clean, StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileNameWithoutExtension(t.FilePath).Equals(clean, StringComparison.OrdinalIgnoreCase));
        }
    }

    public void OpenThemesFolder()
    {
        try
        {
            Directory.CreateDirectory(ThemesDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = ThemesDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CustomThemeService] OpenThemesFolder error: {ex.Message}");
        }
    }

    public async Task<CustomTheme?> ImportThemeFileAsync(string sourceFilePath)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
        {
            return null;
        }

        return await Task.Run(() =>
        {
            try
            {
                string ext = Path.GetExtension(sourceFilePath).ToLowerInvariant();
                string fileName = Path.GetFileNameWithoutExtension(sourceFilePath);

                if (ext is ".wytheme" or ".zip")
                {
                    string safeName = SanitizeFileName(fileName);
                    string themesRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ThemesDirectory)) + Path.DirectorySeparatorChar;
                    string targetDir = Path.GetFullPath(Path.Combine(ThemesDirectory, safeName));
                    if (!targetDir.StartsWith(themesRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }

                    string tempDir = Path.Combine(ThemesDirectory, $".import_{Guid.NewGuid():N}");
                    string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(tempDir)) + Path.DirectorySeparatorChar;
                    try
                    {
                        Directory.CreateDirectory(tempDir);
                        using (var archive = ZipFile.OpenRead(sourceFilePath))
                        {
                            foreach (var entry in archive.Entries)
                            {
                                string destPath = Path.GetFullPath(Path.Combine(tempDir, entry.FullName));
                                if (!destPath.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase))
                                {
                                    throw new InvalidOperationException($"Zip Slip entry blocked: {entry.FullName}");
                                }
                                if (string.IsNullOrEmpty(entry.Name))
                                {
                                    Directory.CreateDirectory(destPath);
                                    continue;
                                }
                                var entryDir = Path.GetDirectoryName(destPath);
                                if (!string.IsNullOrEmpty(entryDir)) Directory.CreateDirectory(entryDir);
                                entry.ExtractToFile(destPath, overwrite: true);
                            }
                        }
                        if (Directory.Exists(targetDir))
                        {
                            Directory.Delete(targetDir, true);
                        }
                        Directory.Move(tempDir, targetDir);
                    }
                    finally
                    {
                        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
                    }

                    ReloadThemesInternal();

                    // Find extracted theme
                    var jsonFiles = Directory.GetFiles(targetDir, "*.json", SearchOption.AllDirectories);
                    if (jsonFiles.Length > 0)
                    {
                        return GetThemeById(Path.GetFileNameWithoutExtension(jsonFiles[0])) ?? Themes.FirstOrDefault(t => t.FilePath == jsonFiles[0]);
                    }
                }
                else if (ext is ".json")
                {
                    string targetFile = Path.Combine(ThemesDirectory, Path.GetFileName(sourceFilePath));
                    File.Copy(sourceFilePath, targetFile, overwrite: true);

                    ReloadThemesInternal();
                    return GetThemeById(fileName);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CustomThemeService] ImportThemeFile error: {ex.Message}");
            }
            return null;
        });
    }

    public async Task<string> ExportThemeAsync(CustomTheme theme, string targetZipPath)
    {
        return await Task.Run(() =>
        {
            if (File.Exists(targetZipPath))
            {
                File.Delete(targetZipPath);
            }

            if (!string.IsNullOrEmpty(theme.DirectoryPath) &&
                !theme.DirectoryPath.Equals(ThemesDirectory, StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(theme.DirectoryPath))
            {
                ZipFile.CreateFromDirectory(theme.DirectoryPath, targetZipPath);
            }
            else
            {
                using var zip = ZipFile.Open(targetZipPath, ZipArchiveMode.Create);
                if (File.Exists(theme.FilePath))
                {
                    zip.CreateEntryFromFile(theme.FilePath, "theme.json");
                }
                if (!string.IsNullOrEmpty(theme.ResolvedBackgroundImagePath) && File.Exists(theme.ResolvedBackgroundImagePath))
                {
                    zip.CreateEntryFromFile(theme.ResolvedBackgroundImagePath, Path.GetFileName(theme.ResolvedBackgroundImagePath));
                }
            }

            return targetZipPath;
        });
    }

    public async Task<CustomTheme?> InstallFromUrlAsync(string url)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(url)) return null;

            byte[] data = await s_httpClient.GetByteArrayAsync(url);
            string tempFile = Path.Combine(Path.GetTempPath(), $"theme_{Guid.NewGuid():N}" + (url.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? ".json" : ".wytheme"));
            await File.WriteAllBytesAsync(tempFile, data);

            var imported = await ImportThemeFileAsync(tempFile);
            try { File.Delete(tempFile); } catch { }

            return imported;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CustomThemeService] InstallFromUrl error: {ex.Message}");
            return null;
        }
    }

    public async Task<IReadOnlyList<CommunityThemeItem>> FetchCommunityThemesAsync()
    {
        var result = new List<CommunityThemeItem>();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var response = await s_httpClient.GetAsync(CommunityThemesCatalogUrl, cts.Token);
            if (response.IsSuccessStatusCode)
            {
                string json = await response.Content.ReadAsStringAsync(cts.Token);
                var items = JsonSerializer.Deserialize<List<CommunityThemeItem>>(json);
                if (items != null)
                {
                    result.AddRange(items);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CustomThemeService] FetchCommunityThemes online error: {ex.Message}");
        }

        // Update installed status
        lock (_lock)
        {
            foreach (var item in result)
            {
                item.IsInstalled = _themes.Any(t => t.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase));
            }
        }

        return result;
    }

    public async Task<bool> InstallCommunityThemeAsync(CommunityThemeItem item)
    {
        try
        {
            var existing = GetThemeById(item.Id);
            if (existing != null)
            {
                item.IsInstalled = true;
                App.MainDispatcherQueue?.TryEnqueue(() =>
                {
                    var themeService = App.GetService<IThemeService>();
                    themeService?.ApplyTheme($"custom:{existing.Id}");

                    bool isEn = App.Loc?.CurrentLanguage == "en";
                    var playerBar = App.GetService<PlayerBarViewModel>();
                    playerBar?.ShowToast(isEn
                        ? $"Theme \"{existing.Name}\" applied!"
                        : $"Тема «{existing.Name}» применена!");
                });
                return true;
            }

            item.IsInstalling = true;

            CustomTheme? installed = null;
            if (!string.IsNullOrWhiteSpace(item.DownloadUrl))
            {
                installed = await InstallFromUrlAsync(item.DownloadUrl);
            }

            item.IsInstalling = false;
            item.IsInstalled = installed != null;

            if (installed != null)
            {
                App.MainDispatcherQueue?.TryEnqueue(() =>
                {
                    var themeService = App.GetService<IThemeService>();
                    themeService?.ApplyTheme($"custom:{installed.Id}");

                    bool isEn = App.Loc?.CurrentLanguage == "en";
                    var playerBar = App.GetService<PlayerBarViewModel>();
                    playerBar?.ShowToast(isEn
                        ? $"Theme \"{installed.Name}\" installed and applied!"
                        : $"Тема «{installed.Name}» успешно установлена и применена!");
                });
                return true;
            }
            else
            {
                App.MainDispatcherQueue?.TryEnqueue(() =>
                {
                    bool isEn = App.Loc?.CurrentLanguage == "en";
                    var playerBar = App.GetService<PlayerBarViewModel>();
                    playerBar?.ShowToast(isEn
                        ? "Failed to download theme: link unavailable or file corrupted"
                        : "Не удалось загрузить тему: ссылка недоступна или файл поврежден");
                });
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CustomThemeService] InstallCommunityTheme error: {ex.Message}");
            item.IsInstalling = false;
        }
        return false;
    }

    public void HandleActivation(string uriOrFilePath)
    {
        if (string.IsNullOrWhiteSpace(uriOrFilePath)) return;

        Task.Run(async () =>
        {
            try
            {
                string trimmed = uriOrFilePath.Trim().Trim('"', '\'');

                // 1. OAuth auto-login: winyandex://auth?token=... or winyandex://login?token=...
                if (trimmed.StartsWith("winyandex://auth", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("winyandex://login", StringComparison.OrdinalIgnoreCase))
                {
                    string? token = ExtractTokenFromUri(trimmed);
                    if (!string.IsNullOrWhiteSpace(token))
                    {
                        App.MainDispatcherQueue?.TryEnqueue(async () =>
                        {
                            try
                            {
                                var loginVm = App.GetService<LoginViewModel>();
                                if (loginVm != null)
                                {
                                    bool ok = await loginVm.LoginWithOAuthTokenAsync(token);
                                    bool isEn = App.Loc?.CurrentLanguage == "en";
                                    var playerBar = App.GetService<PlayerBarViewModel>();
                                    if (ok)
                                    {
                                        playerBar?.ShowToast(isEn ? "Signed in successfully! Welcome." : "Вход выполнен успешно! Добро пожаловать.");
                                    }
                                    else
                                    {
                                        playerBar?.ShowToast(isEn ? "Authorization error: invalid token" : "Ошибка авторизации: неверный токен");
                                    }
                                }
                            }
                            catch (Exception authEx)
                            {
                                Debug.WriteLine($"[CustomThemeService] Auth callback error: {authEx.Message}");
                            }
                        });
                        return;
                    }
                }

                // 2. Theme installation via protocol: winyandex://theme/...
                if (trimmed.StartsWith("winyandex://", StringComparison.OrdinalIgnoreCase))
                {
                    var uri = new Uri(trimmed);
                    string query = uri.Query;
                    string? url = null;
                    string? id = null;

                    if (!string.IsNullOrEmpty(query))
                    {
                        var queryParams = System.Web.HttpUtility.ParseQueryString(query);
                        url = queryParams["url"];
                        id = queryParams["id"];
                    }

                    CustomTheme? theme = null;
                    if (!string.IsNullOrWhiteSpace(url))
                    {
                        theme = await InstallFromUrlAsync(url);
                    }
                    else if (!string.IsNullOrWhiteSpace(id))
                    {
                        theme = GetThemeById(id);
                        if (theme == null)
                        {
                            var community = await FetchCommunityThemesAsync();
                            var match = community.FirstOrDefault(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                            if (match != null && !string.IsNullOrWhiteSpace(match.DownloadUrl))
                            {
                                theme = await InstallFromUrlAsync(match.DownloadUrl);
                            }
                        }
                    }

                    bool isEn = App.Loc?.CurrentLanguage == "en";
                    if (theme != null)
                    {
                        App.MainDispatcherQueue?.TryEnqueue(() =>
                        {
                            App.GetService<IThemeService>()?.ApplyTheme($"custom:{theme.Id}");
                            App.GetService<PlayerBarViewModel>()?.ShowToast(isEn
                                ? $"Theme \"{theme.Name}\" installed and applied!"
                                : $"Тема «{theme.Name}» установлена и применена!");
                        });
                    }
                    else
                    {
                        App.MainDispatcherQueue?.TryEnqueue(() =>
                        {
                            App.GetService<PlayerBarViewModel>()?.ShowToast(isEn
                                ? "Failed to load theme: file not found or link unavailable"
                                : "Не удалось загрузить тему: файл не найден или ссылка недоступна");
                        });
                    }
                    return;
                }

                // 3. File installation: .wytheme or .json
                if (trimmed.EndsWith(".wytheme", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    if (File.Exists(trimmed))
                    {
                        var theme = await ImportThemeFileAsync(trimmed);
                        bool isEn = App.Loc?.CurrentLanguage == "en";
                        if (theme != null)
                        {
                            App.MainDispatcherQueue?.TryEnqueue(() =>
                            {
                                App.GetService<IThemeService>()?.ApplyTheme($"custom:{theme.Id}");
                                App.GetService<PlayerBarViewModel>()?.ShowToast(isEn
                                    ? $"Theme \"{theme.Name}\" installed and applied!"
                                    : $"Тема «{theme.Name}» установлена и применена!");
                            });
                        }
                        else
                        {
                            App.MainDispatcherQueue?.TryEnqueue(() =>
                            {
                                App.GetService<PlayerBarViewModel>()?.ShowToast(isEn
                                    ? "Error installing theme file"
                                    : "Ошибка при установке файла темы");
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CustomThemeService] HandleActivation error: {ex.Message}");
                bool isEn = App.Loc?.CurrentLanguage == "en";
                App.MainDispatcherQueue?.TryEnqueue(() =>
                {
                    App.GetService<PlayerBarViewModel>()?.ShowToast(isEn
                        ? $"Link handling error: {ex.Message}"
                        : $"Ошибка обработки ссылки: {ex.Message}");
                });
            }
        });
    }

    private static string? ExtractTokenFromUri(string uriString)
    {
        var match = System.Text.RegularExpressions.Regex.Match(uriString, @"(?:token|access_token)=([^&#]+)");
        if (match.Success)
        {
            return Uri.UnescapeDataString(match.Groups[1].Value);
        }
        return null;
    }

    private static string ExtractThemeIdFromUri(string uriString)
    {
        string clean = uriString.ToLowerInvariant();
        if (clean.Contains("catppuccin")) return "catppuccin-mocha";
        if (clean.Contains("tokyo")) return "tokyo-night";
        if (clean.Contains("nordic")) return "nordic-aurora";
        if (clean.Contains("sunset")) return "sunset-vibes";
        if (clean.Contains("cyberpunk")) return "cyberpunk-neon";
        return Path.GetFileNameWithoutExtension(uriString);
    }

    private static void RegisterProtocolAndAssociations()
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) return;

            string expectedCmd = $"\"{exePath}\" \"%1\"";
            string expectedIcon = $"\"{exePath}\",0";

            // 1. winyandex:// protocol
            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\winyandex"))
            {
                if (!string.Equals(key.GetValue("") as string, "URL:WinYandex Protocol", StringComparison.Ordinal))
                    key.SetValue("", "URL:WinYandex Protocol");
                if (key.GetValue("URL Protocol") == null)
                    key.SetValue("URL Protocol", "");
                using var cmdKey = key.CreateSubKey(@"shell\open\command");
                if (!string.Equals(cmdKey.GetValue("") as string, expectedCmd, StringComparison.Ordinal))
                    cmdKey.SetValue("", expectedCmd);
            }

            // 2. .wytheme extension
            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.wytheme"))
            {
                if (!string.Equals(key.GetValue("") as string, "WinYandex.Theme", StringComparison.Ordinal))
                    key.SetValue("", "WinYandex.Theme");
            }

            // 3. WinYandex.Theme ProgID
            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\WinYandex.Theme"))
            {
                if (!string.Equals(key.GetValue("") as string, "WinYandex Theme Package", StringComparison.Ordinal))
                    key.SetValue("", "WinYandex Theme Package");
                using (var iconKey = key.CreateSubKey("DefaultIcon"))
                {
                    if (!string.Equals(iconKey.GetValue("") as string, expectedIcon, StringComparison.Ordinal))
                        iconKey.SetValue("", expectedIcon);
                }
                using (var cmdKey = key.CreateSubKey(@"shell\open\command"))
                {
                    if (!string.Equals(cmdKey.GetValue("") as string, expectedCmd, StringComparison.Ordinal))
                        cmdKey.SetValue("", expectedCmd);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CustomThemeService] RegisterProtocolAndAssociations error: {ex.Message}");
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string cleaned = new string((name ?? string.Empty).Where(c => !invalid.Contains(c)).ToArray()).Trim().TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
        {
            return $"theme_{Guid.NewGuid():N}";
        }
        return cleaned;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _watcher?.Dispose();
            _watcher = null;
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }
    }
}
