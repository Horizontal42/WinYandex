#nullable enable

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Xml.Linq;
using Windows.Globalization;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI.Services.Implementations;

public sealed class LocalizationService : ILocalizationService
{
    private readonly Dictionary<string, string> _ruStrings = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _enStrings = new(StringComparer.OrdinalIgnoreCase);
    private string _currentLanguage = "ru";

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler<string>? LanguageChanged;

    public LocalizationService()
    {
        LoadAllStrings();
    }

    public string CurrentLanguage
    {
        get => _currentLanguage;
        set
        {
            string normalized = NormalizeLanguageCode(value);
            if (!string.Equals(_currentLanguage, normalized, StringComparison.OrdinalIgnoreCase))
            {
                _currentLanguage = normalized;
                ApplySystemLanguageOverride(normalized);
                NotifyLanguageChanged();
            }
        }
    }

    public string this[string key] => GetString(key);

    public string GetString(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return string.Empty;
        }

        var primary = _currentLanguage == "en" ? _enStrings : _ruStrings;
        var fallback = _currentLanguage == "en" ? _ruStrings : _enStrings;

        if (primary.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value))
        {
            return value;
        }

        if (fallback.TryGetValue(key, out var fallbackValue) && !string.IsNullOrEmpty(fallbackValue))
        {
            return fallbackValue;
        }

        if (s_builtInFallbacks.TryGetValue(key, out var builtIn))
        {
            return _currentLanguage == "en" ? builtIn.En : builtIn.Ru;
        }

        return key;
    }

    private static readonly Dictionary<string, (string Ru, string En)> s_builtInFallbacks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Profile_LikedTracks"] = ("Любимые треки", "Liked Tracks"),
        ["Profile_Playlists"] = ("Плейлисты", "Playlists"),
        ["Profile_Refresh"] = ("Обновить", "Refresh"),
        ["Profile_Logout"] = ("Выйти из аккаунта", "Sign Out"),
        ["Profile_Title"] = ("Профиль и настройки", "Profile & Settings"),
        ["Profile_Section_Audio"] = ("Аудио и воспроизведение", "Audio & Playback"),
        ["Profile_Section_System"] = ("Система и интеграции", "System & Integrations"),
        ["Profile_Section_Appearance"] = ("Внешний вид и язык", "Appearance & Language"),
        ["Profile_Section_Storage"] = ("Хранилище и кэш", "Storage & Cache"),
        ["Playlists_Pinned"] = ("Закрепленные", "Pinned Items"),
        ["Settings_Language"] = ("Язык интерфейса", "Interface Language"),
        ["Settings_Theme"] = ("Тема оформления", "Application Theme"),
        ["Settings_PreferredQuality"] = ("Предпочитаемое качество", "Preferred Audio Quality"),
        ["Settings_PreferredQuality_Lossless"] = ("Lossless (FLAC) • Без потерь", "Lossless (FLAC) • Uncompressed"),
        ["Settings_PreferredQuality_Aac"] = ("AAC (192–256 кбит/с) • Рекомендуется", "AAC (192–256 kbps) • Recommended"),
        ["Settings_PreferredQuality_Mp3"] = ("MP3 (320 кбит/с) • Постоянный битрейт", "MP3 (320 kbps) • Constant Bitrate"),
        ["Settings_PreferredQuality_High"] = ("Наивысший HQ (MP3 / AAC)", "Best HQ (MP3 / AAC)"),
        ["Settings_PreferredQuality_Low"] = ("Экономия трафика (LQ, 64–128 кбит/с)", "Data Saver (LQ, 64–128 kbps)"),
        ["Player_QualityLossless"] = ("Lossless (FLAC)", "Lossless (FLAC)"),
        ["Player_QualityAacMenu"] = ("AAC (Высокое, 192–256 кбит/с)", "AAC (High, 192–256 kbps)"),
        ["Player_QualityMp3Menu"] = ("MP3 (Высокое, 320 кбит/с)", "MP3 (High, 320 kbps)"),
        ["Player_QualityBest"] = ("Максимальный HQ (MP3 / AAC)", "Best HQ (MP3 / AAC)"),
        ["Player_QualityLow"] = ("Экономия трафика (LQ)", "Data Saver (LQ)"),
        ["Quality_Pref_Lossless"] = ("Lossless (FLAC)", "Lossless (FLAC)"),
        ["Quality_Pref_Aac"] = ("AAC (HQ)", "AAC (HQ)"),
        ["Quality_Pref_Mp3"] = ("MP3 (320 кбит/с)", "MP3 (320 kbps)"),
        ["Quality_Pref_Best"] = ("Максимальный HQ", "Best HQ"),
        ["Quality_Pref_Low"] = ("Экономия трафика (LQ)", "Data Saver (LQ)"),
        ["Quality_FallbackNote"] = ("FLAC недоступен для этого трека — воспроизводится HQ", "FLAC unavailable for this track — playing HQ"),
        ["Settings_Gapless"] = ("Бесшовное воспроизведение и предзагрузка", "Gapless Playback & Preloading"),
        ["Settings_GaplessDesc"] = ("Предзагрузка трека на 80% для устранения пауз", "Preload track at 80% to eliminate pauses"),
        ["Settings_Equalizer"] = ("10-полосный эквалайзер", "10-Band Equalizer"),
        ["Settings_EqualizerDesc"] = ("Тонкая настройка частот звука и пресеты", "Fine audio frequency adjustment and presets"),
        ["Settings_DiscordRpc"] = ("Discord Rich Presence", "Discord Rich Presence"),
        ["Settings_DiscordRpcDesc"] = ("Отображение текущего трека в Discord", "Display current track in Discord"),
        ["Settings_MinimizeToTray"] = ("Сворачивать в системный трей", "Minimize to Windows System Tray"),
        ["Settings_MinimizeToTrayDesc"] = ("Плеер продолжит играть в фоне при закрытии окна", "Keep player running in background when closed"),
        ["Settings_TrackNotifications"] = ("Уведомления Windows Toast", "Windows Toast Notifications"),
        ["Settings_TrackNotificationsDesc"] = ("Показывать уведомление при смене трека", "Show notification when track changes"),
        ["Settings_AudioCache"] = ("Дисковый аудио-кэш", "Audio Disk Cache"),
        ["Settings_AudioCacheLocation"] = ("Расположение кэша", "Audio Cache Location"),
        ["Settings_AudioCacheLocationDesc"] = ("Папка на диске для хранения кэшированных треков", "Disk folder for storing cached audio tracks"),
        ["Settings_CacheLimit"] = ("Лимит кэша", "Cache Storage Limit"),
        ["Settings_ClearCache"] = ("Очистить кэш", "Clear Cache"),
        ["Settings_OpenAppData"] = ("Папка данных приложения", "Application Data Folder"),
        ["Search_History"] = ("История поиска", "Search History"),
        ["Search_ClearHistory"] = ("Очистить историю", "Clear History"),
        ["Explore_UpcomingReleases"] = ("Скоро выйдут · Пресейвы", "Coming Soon · Pre-saves"),
        ["Track_CachedTooltip"] = ("В офлайн-кэше", "Saved in offline cache"),
        ["Track_MoreOptions"] = ("Ещё действия", "More options"),
        ["Fck_RestoreTrack"] = ("Восстановить через FckCensor...", "Restore via FckCensor..."),
        ["Fck_EditReplacement"] = ("Редактировать подмену (FckCensor)...", "Edit replacement (FckCensor)..."),
        ["Fck_ReplaceTrack"] = ("Подменить трек (FckCensor)...", "Replace track (FckCensor)..."),
        ["Fck_RemoveReplacement"] = ("Удалить замену (FckCensor)", "Remove replacement (FckCensor)"),
        ["Fck_Stats_Remote"] = ("В базе (list_v2)", "Remote database"),
        ["Fck_Stats_Local"] = ("Локальные подмены", "Local overrides"),
        ["Fck_Stats_Exceptions"] = ("Исключения", "Exceptions"),
        ["Fck_RefreshDb"] = ("Обновить базу", "Refresh database"),
        ["Fck_ClearLocalDb"] = ("Очистить локальную базу", "Clear local database"),
        ["Nav_Explore"] = ("Главное", "Home"),
        ["Nav_Search"] = ("Поиск", "Search"),
        ["Nav_Wave"] = ("Моя волна", "My Wave"),
        ["Nav_Likes"] = ("Любимые треки", "Liked Tracks"),
        ["Nav_Playlists"] = ("Плейлисты и альбомы", "Playlists & Albums"),
        ["Explore_Subtitle"] = ("Персональные миксы, плейлисты редакции, свежие релизы и чарты Яндекса", "Personal mixes, curated playlists, fresh albums & charts from Yandex"),
        ["Explore_PickedForYou"] = ("Собрано для вас", "Picked for you"),
        ["Explore_NewReleases"] = ("Новые релизы и альбомы", "New Releases & Albums"),
        ["Explore_PopularPlaylists"] = ("Популярные плейлисты", "Popular Playlists"),
        ["Explore_TopChart"] = ("Чарт", "Top Chart"),
        ["Wave_Title"] = ("Моя волна", "My Wave"),
        ["Wave_Subtitle"] = ("Бесконечный персональный поток музыки", "Endless personalized music stream"),
        ["Common_RemoveFavorite"] = ("Удалить из избранного", "Remove from favorites"),
        ["Common_AddFavorite"] = ("В избранное (Обучать волну)", "Add to favorites (Train Wave)"),
    };

    public string GetString(string key, params object[] args)
    {
        string template = GetString(key);
        if (args == null || args.Length == 0)
        {
            return template;
        }

        try
        {
            var culture = _currentLanguage == "en" ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo("ru-RU");
            return string.Format(culture, template, args);
        }
        catch (FormatException ex)
        {
            Debug.WriteLine($"[LocalizationService] Format error for key '{key}': {ex.Message}");
            return template;
        }
    }

    private void NotifyLanguageChanged()
    {
        void Raise()
        {
            LanguageChanged?.Invoke(this, _currentLanguage);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }

        var dq = App.MainDispatcherQueue;
        if (dq != null && !dq.HasThreadAccess)
        {
            dq.TryEnqueue(Raise);
        }
        else
        {
            Raise();
        }
    }

    private static string NormalizeLanguageCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return "ru";
        }

        code = code.Trim().ToLowerInvariant();
        if (code.StartsWith("en"))
        {
            return "en";
        }

        return "ru";
    }

    private void ApplySystemLanguageOverride(string lang)
    {
        try
        {
            string bcp47 = lang == "en" ? "en-US" : "ru-RU";
            ApplicationLanguages.PrimaryLanguageOverride = bcp47;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[LocalizationService] PrimaryLanguageOverride failed: {ex.Message}");
        }
    }

    private void LoadAllStrings()
    {
        LoadLanguage("ru", "ru-RU", _ruStrings);
        LoadLanguage("en", "en-US", _enStrings);

        Debug.WriteLine($"[LocalizationService] Loaded {_ruStrings.Count} RU strings, {_enStrings.Count} EN strings.");
    }

    private void LoadLanguage(string shortCode, string cultureCode, Dictionary<string, string> targetDict)
    {
        // 1. Try file on disk (output dir or project root)
        var searchPaths = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Strings", cultureCode, "Resources.resw"),
            Path.Combine(AppContext.BaseDirectory, "AppX", "Strings", cultureCode, "Resources.resw"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Strings", cultureCode, "Resources.resw"),
            Path.Combine(Directory.GetCurrentDirectory(), "Strings", cultureCode, "Resources.resw")
        };

        foreach (var path in searchPaths)
        {
            try
            {
                if (File.Exists(path))
                {
                    ParseReswFile(path, targetDict);
                    if (targetDict.Count > 0)
                    {
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LocalizationService] Error loading resw from '{path}': {ex.Message}");
            }
        }

        // 2. Try embedded resource in assembly
        try
        {
            var assembly = typeof(LocalizationService).Assembly;
            var resNames = assembly.GetManifestResourceNames();
            var matched = resNames.FirstOrDefault(n =>
                (n.Contains(cultureCode, StringComparison.OrdinalIgnoreCase) ||
                 n.Contains(cultureCode.Replace('-', '_'), StringComparison.OrdinalIgnoreCase)) &&
                n.EndsWith(".resw", StringComparison.OrdinalIgnoreCase));
            if (matched != null)
            {
                using var stream = assembly.GetManifestResourceStream(matched);
                if (stream != null)
                {
                    ParseReswStream(stream, targetDict);
                    if (targetDict.Count > 0)
                    {
                        return;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[LocalizationService] Error loading embedded resw for {cultureCode}: {ex.Message}");
        }

        // 3. Try Windows.ApplicationModel.Resources.ResourceManager
        try
        {
            var rm = new Microsoft.Windows.ApplicationModel.Resources.ResourceManager();
            var map = rm.MainResourceMap.GetSubtree("Resources");
            if (map != null)
            {
                var ctx = rm.CreateResourceContext();
                ctx.QualifierValues["Language"] = cultureCode;
                // Pre-populate known keys from the other dictionary if available
                var knownKeys = _ruStrings.Keys.Concat(_enStrings.Keys).Distinct().ToList();
                foreach (var k in knownKeys)
                {
                    var cand = map.TryGetValue(k, ctx);
                    if (cand != null && !string.IsNullOrEmpty(cand.ValueAsString))
                    {
                        targetDict[k] = cand.ValueAsString;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[LocalizationService] ResourceManager lookup failed for {cultureCode}: {ex.Message}");
        }
    }

    private static void ParseReswFile(string filePath, Dictionary<string, string> target)
    {
        using var stream = File.OpenRead(filePath);
        ParseReswStream(stream, target);
    }

    private static void ParseReswStream(Stream stream, Dictionary<string, string> target)
    {
        var doc = XDocument.Load(stream);
        var dataElements = doc.Root?.Elements("data");
        if (dataElements == null)
        {
            return;
        }

        foreach (var elem in dataElements)
        {
            var name = elem.Attribute("name")?.Value;
            var val = elem.Element("value")?.Value;
            if (!string.IsNullOrEmpty(name) && val != null)
            {
                target[name] = val;
                if (name.Contains('_'))
                {
                    target[name.Replace("_", string.Empty)] = val;
                }
            }
        }
    }
}
