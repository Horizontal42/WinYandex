#nullable enable

using System.Diagnostics;
using System.Text.Json;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI.Services.Implementations;

public sealed class SettingsService : ISettingsService, IDisposable
{
    private readonly string _filePath;
    private readonly object _lock = new();
    private readonly IYandexMusicService _musicService;
    private AppSettings _settings = new();
    private System.Threading.Timer? _saveDebounceTimer;
    private bool _isDirty;
    private bool _disposed;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public event EventHandler<string>? SettingChanged;

    public SettingsService(IYandexMusicService musicService)
        : this(musicService, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YMusic"))
    {
    }

    internal SettingsService(IYandexMusicService musicService, string dir)
    {
        _musicService = musicService;
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "settings.json");

        Load();
        ApplyToServices();
    }

    public AudioQualityPreference PreferredQuality
    {
        get => _settings.PreferredQuality;
        set
        {
            if (_settings.PreferredQuality != value)
            {
                _settings.PreferredQuality = value;
                _musicService.PreferredQuality = value;
                Save();
                NotifyChanged(nameof(PreferredQuality));
            }
        }
    }

    public bool NormalizeVolume
    {
        get => _settings.NormalizeVolume;
        set
        {
            if (_settings.NormalizeVolume != value)
            {
                _settings.NormalizeVolume = value;
                Save();
                NotifyChanged(nameof(NormalizeVolume));
            }
        }
    }

    public double LoudnessTargetLufs
    {
        get => _settings.LoudnessTargetLufs;
        set
        {
            double clamped = double.IsFinite(value) ? Math.Clamp(Math.Round(value, 1), -24.0, -6.0) : -14.0;
            if (Math.Abs(_settings.LoudnessTargetLufs - clamped) > 0.05)
            {
                _settings.LoudnessTargetLufs = clamped;
                Save();
                NotifyChanged(nameof(LoudnessTargetLufs));
            }
        }
    }

    public string PreferredAudioOutputDeviceId
    {
        get => _settings.PreferredAudioOutputDeviceId;
        set
        {
            var normalized = value ?? string.Empty;
            if (_settings.PreferredAudioOutputDeviceId == normalized) return;
            _settings.PreferredAudioOutputDeviceId = normalized;
            Save();
            NotifyChanged(nameof(PreferredAudioOutputDeviceId));
        }
    }

    public double PlaybackRate
    {
        get => _settings.PlaybackRate;
        set
        {
            var normalized = double.IsFinite(value) ? Math.Clamp(Math.Round(value * 20) / 20, 0.5, 2.0) : 1.0;
            if (_settings.PlaybackRate == normalized) return;
            _settings.PlaybackRate = normalized;
            Save();
            NotifyChanged(nameof(PlaybackRate));
        }
    }

    public double LyricsFontScale
    {
        get => _settings.LyricsFontScale;
        set
        {
            var normalized = double.IsFinite(value) ? Math.Clamp(Math.Round(value, 1), 0.8, 1.4) : 1.0;
            if (_settings.LyricsFontScale == normalized) return;
            _settings.LyricsFontScale = normalized;
            Save();
            NotifyChanged(nameof(LyricsFontScale));
        }
    }

    public bool GaplessPreloadEnabled
    {
        get => _settings.GaplessPreloadEnabled;
        set
        {
            if (_settings.GaplessPreloadEnabled != value)
            {
                _settings.GaplessPreloadEnabled = value;
                Save();
                NotifyChanged(nameof(GaplessPreloadEnabled));
            }
        }
    }

    public bool DiscordRpcEnabled
    {
        get => _settings.DiscordRpcEnabled;
        set
        {
            if (_settings.DiscordRpcEnabled != value)
            {
                _settings.DiscordRpcEnabled = value;
                Save();
                NotifyChanged(nameof(DiscordRpcEnabled));
            }
        }
    }

    public string DiscordRpcDetailsTemplate
    {
        get => string.IsNullOrWhiteSpace(_settings.DiscordRpcDetailsTemplate) ? "{title}" : _settings.DiscordRpcDetailsTemplate;
        set
        {
            if (_settings.DiscordRpcDetailsTemplate != value)
            {
                _settings.DiscordRpcDetailsTemplate = value;
                Save();
                NotifyChanged(nameof(DiscordRpcDetailsTemplate));
            }
        }
    }

    public string DiscordRpcStateTemplate
    {
        get => string.IsNullOrWhiteSpace(_settings.DiscordRpcStateTemplate) ? "{artist}" : _settings.DiscordRpcStateTemplate;
        set
        {
            if (_settings.DiscordRpcStateTemplate != value)
            {
                _settings.DiscordRpcStateTemplate = value;
                Save();
                NotifyChanged(nameof(DiscordRpcStateTemplate));
            }
        }
    }

    public bool MinimizeToTrayOnClose
    {
        get => _settings.MinimizeToTrayOnClose;
        set
        {
            if (_settings.MinimizeToTrayOnClose != value)
            {
                _settings.MinimizeToTrayOnClose = value;
                Save();
                NotifyChanged(nameof(MinimizeToTrayOnClose));
            }
        }
    }

    public bool TrackNotificationsEnabled
    {
        get => _settings.TrackNotificationsEnabled;
        set
        {
            if (_settings.TrackNotificationsEnabled != value)
            {
                _settings.TrackNotificationsEnabled = value;
                Save();
                NotifyChanged(nameof(TrackNotificationsEnabled));
            }
        }
    }

    public bool FckCensorEnabled
    {
        get => _settings.FckCensorEnabled;
        set
        {
            if (_settings.FckCensorEnabled != value)
            {
                _settings.FckCensorEnabled = value;
                Save();
                NotifyChanged(nameof(FckCensorEnabled));
            }
        }
    }

    public bool SloplessEnabled
    {
        get => _settings.SloplessEnabled;
        set
        {
            if (_settings.SloplessEnabled != value)
            {
                _settings.SloplessEnabled = value;
                Save();
                NotifyChanged(nameof(SloplessEnabled));
            }
        }
    }

    public string SloplessBehavior
    {
        get => _settings.SloplessBehavior;
        set
        {
            if (_settings.SloplessBehavior != value)
            {
                _settings.SloplessBehavior = value;
                Save();
                NotifyChanged(nameof(SloplessBehavior));
            }
        }
    }

    public string SloplessDetectionMode
    {
        get => _settings.SloplessDetectionMode;
        set
        {
            if (_settings.SloplessDetectionMode != value)
            {
                _settings.SloplessDetectionMode = value;
                Save();
                NotifyChanged(nameof(SloplessDetectionMode));
            }
        }
    }

    public int SloplessArtistThreshold
    {
        get => _settings.SloplessArtistThreshold;
        set
        {
            if (_settings.SloplessArtistThreshold != value)
            {
                _settings.SloplessArtistThreshold = value;
                Save();
                NotifyChanged(nameof(SloplessArtistThreshold));
            }
        }
    }

    public bool SloplessShowTrackLabels
    {
        get => _settings.SloplessShowTrackLabels;
        set
        {
            if (_settings.SloplessShowTrackLabels != value)
            {
                _settings.SloplessShowTrackLabels = value;
                Save();
                NotifyChanged(nameof(SloplessShowTrackLabels));
            }
        }
    }

    public bool SloplessShowArtistLabels
    {
        get => _settings.SloplessShowArtistLabels;
        set
        {
            if (_settings.SloplessShowArtistLabels != value)
            {
                _settings.SloplessShowArtistLabels = value;
                Save();
                NotifyChanged(nameof(SloplessShowArtistLabels));
            }
        }
    }

    public string AppTheme
    {
        get => _settings.AppTheme;
        set
        {
            if (_settings.AppTheme != value)
            {
                _settings.AppTheme = value;
                Save();
                NotifyChanged(nameof(AppTheme));
            }
        }
    }

    public bool IsCommunityThemesExpanded
    {
        get => _settings.IsCommunityThemesExpanded;
        set
        {
            if (_settings.IsCommunityThemesExpanded != value)
            {
                _settings.IsCommunityThemesExpanded = value;
                Save();
                NotifyChanged(nameof(IsCommunityThemesExpanded));
            }
        }
    }

    public string AccentColorHex
    {
        get => string.IsNullOrWhiteSpace(_settings.AccentColorHex) ? "#FFEAB308" : _settings.AccentColorHex;
        set
        {
            if (_settings.AccentColorHex != value)
            {
                _settings.AccentColorHex = value;
                Save();
                NotifyChanged(nameof(AccentColorHex));
            }
        }
    }

    public string BackdropKind
    {
        get => string.IsNullOrWhiteSpace(_settings.BackdropKind) ? "Mica" : _settings.BackdropKind;
        set
        {
            if (_settings.BackdropKind != value)
            {
                _settings.BackdropKind = value;
                Save();
                NotifyChanged(nameof(BackdropKind));
            }
        }
    }

    public string AppFont
    {
        get => _settings.AppFont;
        set
        {
            if (_settings.AppFont != value)
            {
                _settings.AppFont = value;
                Save();
                NotifyChanged(nameof(AppFont));
            }
        }
    }

    public string Language
    {
        get => _settings.Language;
        set
        {
            if (_settings.Language != value)
            {
                _settings.Language = value;
                Save();
                NotifyChanged(nameof(Language));
            }
        }
    }

    public bool AudioCacheEnabled
    {
        get => _settings.AudioCacheEnabled;
        set
        {
            if (_settings.AudioCacheEnabled != value)
            {
                _settings.AudioCacheEnabled = value;
                Save();
                NotifyChanged(nameof(AudioCacheEnabled));
            }
        }
    }

    public string AudioCacheLocation
    {
        get => _settings.AudioCacheLocation;
        set
        {
            if (_settings.AudioCacheLocation != value)
            {
                _settings.AudioCacheLocation = value ?? string.Empty;
                Save();
                NotifyChanged(nameof(AudioCacheLocation));
            }
        }
    }

    public int CacheSizeLimitMb
    {
        get => _settings.CacheSizeLimitMb;
        set
        {
            if (_settings.CacheSizeLimitMb != value)
            {
                _settings.CacheSizeLimitMb = value;
                Save();
                NotifyChanged(nameof(CacheSizeLimitMb));
            }
        }
    }

    public bool ObsOverlayEnabled
    {
        get => _settings.ObsOverlayEnabled;
        set
        {
            if (_settings.ObsOverlayEnabled != value)
            {
                _settings.ObsOverlayEnabled = value;
                Save();
                NotifyChanged(nameof(ObsOverlayEnabled));
            }
        }
    }

    public int ObsOverlayPort
    {
        get => _settings.ObsOverlayPort;
        set
        {
            if (_settings.ObsOverlayPort != value)
            {
                _settings.ObsOverlayPort = value;
                Save();
                NotifyChanged(nameof(ObsOverlayPort));
            }
        }
    }

    public string ObsOverlayTheme
    {
        get => _settings.ObsOverlayTheme;
        set
        {
            if (_settings.ObsOverlayTheme != value)
            {
                _settings.ObsOverlayTheme = value;
                Save();
                NotifyChanged(nameof(ObsOverlayTheme));
            }
        }
    }

    public bool ObsOverlayHideOnPause
    {
        get => _settings.ObsOverlayHideOnPause;
        set
        {
            if (_settings.ObsOverlayHideOnPause != value)
            {
                _settings.ObsOverlayHideOnPause = value;
                Save();
                NotifyChanged(nameof(ObsOverlayHideOnPause));
            }
        }
    }

    public bool AutoplayWaveOnAlbumEnd
    {
        get => _settings.AutoplayWaveOnAlbumEnd;
        set
        {
            if (_settings.AutoplayWaveOnAlbumEnd != value)
            {
                _settings.AutoplayWaveOnAlbumEnd = value;
                Save();
                NotifyChanged(nameof(AutoplayWaveOnAlbumEnd));
            }
        }
    }

    public bool AutoBypassProxyForYandex
    {
        get => _settings.AutoBypassProxyForYandex;
        set
        {
            if (_settings.AutoBypassProxyForYandex != value)
            {
                _settings.AutoBypassProxyForYandex = value;
                YandexBypassProxy.Instance.IsEnabled = value;
                Save();
                NotifyChanged(nameof(AutoBypassProxyForYandex));
            }
        }
    }

    public bool CrossfadeEnabled
    {
        get => _settings.CrossfadeEnabled;
        set
        {
            if (_settings.CrossfadeEnabled != value)
            {
                _settings.CrossfadeEnabled = value;
                Save();
                NotifyChanged(nameof(CrossfadeEnabled));
            }
        }
    }

    public int CrossfadeDurationSeconds
    {
        get => _settings.CrossfadeDurationSeconds;
        set
        {
            int clamped = Math.Clamp(value, 1, 10);
            if (_settings.CrossfadeDurationSeconds != clamped)
            {
                _settings.CrossfadeDurationSeconds = clamped;
                Save();
                NotifyChanged(nameof(CrossfadeDurationSeconds));
            }
        }
    }

    public bool GlobalHotkeysEnabled
    {
        get => _settings.GlobalHotkeysEnabled;
        set
        {
            if (_settings.GlobalHotkeysEnabled != value)
            {
                _settings.GlobalHotkeysEnabled = value;
                Save();
                NotifyChanged(nameof(GlobalHotkeysEnabled));
            }
        }
    }

    public bool GameOverlayEnabled
    {
        get => _settings.GameOverlayEnabled;
        set
        {
            if (_settings.GameOverlayEnabled != value)
            {
                _settings.GameOverlayEnabled = value;
                Save();
                NotifyChanged(nameof(GameOverlayEnabled));
            }
        }
    }

    public bool ShowOverlayOnTrackChange
    {
        get => _settings.ShowOverlayOnTrackChange;
        set
        {
            if (_settings.ShowOverlayOnTrackChange != value)
            {
                _settings.ShowOverlayOnTrackChange = value;
                Save();
                NotifyChanged(nameof(ShowOverlayOnTrackChange));
            }
        }
    }

    public int GameOverlayDurationSeconds
    {
        get => _settings.GameOverlayDurationSeconds;
        set
        {
            int clamped = Math.Clamp(value, 1, 10);
            if (_settings.GameOverlayDurationSeconds != clamped)
            {
                _settings.GameOverlayDurationSeconds = clamped;
                Save();
                NotifyChanged(nameof(GameOverlayDurationSeconds));
            }
        }
    }

    public int GameOverlayPosition
    {
        get => _settings.GameOverlayPosition;
        set
        {
            int clamped = Math.Clamp(value, 0, 7);
            if (_settings.GameOverlayPosition != clamped)
            {
                _settings.GameOverlayPosition = clamped;
                Save();
                NotifyChanged(nameof(GameOverlayPosition));
            }
        }
    }

    public bool ShowWaveInNav
    {
        get => _settings.ShowWaveInNav;
        set
        {
            if (_settings.ShowWaveInNav != value)
            {
                _settings.ShowWaveInNav = value;
                Save();
                NotifyChanged(nameof(ShowWaveInNav));
            }
        }
    }

    public bool ShowWaveOnHome
    {
        get => _settings.ShowWaveOnHome;
        set
        {
            if (_settings.ShowWaveOnHome != value)
            {
                _settings.ShowWaveOnHome = value;
                Save();
                NotifyChanged(nameof(ShowWaveOnHome));
            }
        }
    }

    public bool ShowLikesInNav
    {
        get => _settings.ShowLikesInNav;
        set
        {
            if (_settings.ShowLikesInNav != value)
            {
                _settings.ShowLikesInNav = value;
                Save();
                NotifyChanged(nameof(ShowLikesInNav));
            }
        }
    }

    public bool ShowPlaylistsInNav
    {
        get => _settings.ShowPlaylistsInNav;
        set
        {
            if (_settings.ShowPlaylistsInNav != value)
            {
                _settings.ShowPlaylistsInNav = value;
                Save();
                NotifyChanged(nameof(ShowPlaylistsInNav));
            }
        }
    }

    public bool ShowSearchInNav
    {
        get => _settings.ShowSearchInNav;
        set
        {
            if (_settings.ShowSearchInNav != value)
            {
                _settings.ShowSearchInNav = value;
                Save();
                NotifyChanged(nameof(ShowSearchInNav));
            }
        }
    }

    public int WindowWidth
    {
        get => _settings.WindowWidth;
        set
        {
            if (_settings.WindowWidth == value) return;
            _settings.WindowWidth = value;
            Save();
            NotifyChanged(nameof(WindowWidth));
        }
    }

    public int WindowHeight
    {
        get => _settings.WindowHeight;
        set
        {
            if (_settings.WindowHeight == value) return;
            _settings.WindowHeight = value;
            Save();
            NotifyChanged(nameof(WindowHeight));
        }
    }

    public int WindowX
    {
        get => _settings.WindowX;
        set
        {
            if (_settings.WindowX == value) return;
            _settings.WindowX = value;
            Save();
            NotifyChanged(nameof(WindowX));
        }
    }

    public int WindowY
    {
        get => _settings.WindowY;
        set
        {
            if (_settings.WindowY == value) return;
            _settings.WindowY = value;
            Save();
            NotifyChanged(nameof(WindowY));
        }
    }

    public bool IsWindowMaximized
    {
        get => _settings.IsWindowMaximized;
        set
        {
            if (_settings.IsWindowMaximized == value) return;
            _settings.IsWindowMaximized = value;
            Save();
            NotifyChanged(nameof(IsWindowMaximized));
        }
    }

    public bool ShowQueueButton
    {
        get => _settings.ShowQueueButton;
        set
        {
            if (_settings.ShowQueueButton == value) return;
            _settings.ShowQueueButton = value;
            Save();
            NotifyChanged(nameof(ShowQueueButton));
        }
    }

    public bool ShowLyricsButton
    {
        get => _settings.ShowLyricsButton;
        set
        {
            if (_settings.ShowLyricsButton != value)
            {
                _settings.ShowLyricsButton = value;
                Save();
                NotifyChanged(nameof(ShowLyricsButton));
            }
        }
    }

    public bool ShowEqualizerButton
    {
        get => _settings.ShowEqualizerButton;
        set
        {
            if (_settings.ShowEqualizerButton != value)
            {
                _settings.ShowEqualizerButton = value;
                Save();
                NotifyChanged(nameof(ShowEqualizerButton));
            }
        }
    }

    public bool ShowQualityBadge
    {
        get => _settings.ShowQualityBadge;
        set
        {
            if (_settings.ShowQualityBadge != value)
            {
                _settings.ShowQualityBadge = value;
                Save();
                NotifyChanged(nameof(ShowQualityBadge));
            }
        }
    }

    public bool CompactPlayerVolume
    {
        get => _settings.CompactPlayerVolume;
        set
        {
            if (_settings.CompactPlayerVolume != value)
            {
                _settings.CompactPlayerVolume = value;
                Save();
                NotifyChanged(nameof(CompactPlayerVolume));
            }
        }
    }

    public bool ShowPersonalPlaylistsOnHome
    {
        get => _settings.ShowPersonalPlaylistsOnHome;
        set
        {
            if (_settings.ShowPersonalPlaylistsOnHome != value)
            {
                _settings.ShowPersonalPlaylistsOnHome = value;
                Save();
                NotifyChanged(nameof(ShowPersonalPlaylistsOnHome));
            }
        }
    }

    public bool ShowNewReleasesOnHome
    {
        get => _settings.ShowNewReleasesOnHome;
        set
        {
            if (_settings.ShowNewReleasesOnHome != value)
            {
                _settings.ShowNewReleasesOnHome = value;
                Save();
                NotifyChanged(nameof(ShowNewReleasesOnHome));
            }
        }
    }

    public bool ShowEditorialPlaylistsOnHome
    {
        get => _settings.ShowEditorialPlaylistsOnHome;
        set
        {
            if (_settings.ShowEditorialPlaylistsOnHome != value)
            {
                _settings.ShowEditorialPlaylistsOnHome = value;
                Save();
                NotifyChanged(nameof(ShowEditorialPlaylistsOnHome));
            }
        }
    }

    public bool ShowChartOnHome
    {
        get => _settings.ShowChartOnHome;
        set
        {
            if (_settings.ShowChartOnHome != value)
            {
                _settings.ShowChartOnHome = value;
                Save();
                NotifyChanged(nameof(ShowChartOnHome));
            }
        }
    }

    public string AutoUpdateMode
    {
        get => _settings.AutoUpdateMode;
        set
        {
            string normalized = value is "auto" or "notify" or "manual" ? value : "auto";
            if (_settings.AutoUpdateMode != normalized)
            {
                _settings.AutoUpdateMode = normalized;
                Save();
                NotifyChanged(nameof(AutoUpdateMode));
            }
        }
    }

    public string SkippedUpdateVersion
    {
        get => _settings.SkippedUpdateVersion;
        set
        {
            string normalized = value ?? string.Empty;
            if (_settings.SkippedUpdateVersion != normalized)
            {
                _settings.SkippedUpdateVersion = normalized;
                Save();
                NotifyChanged(nameof(SkippedUpdateVersion));
            }
        }
    }

    private void Load()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_filePath))
                {
                    string json = File.ReadAllText(_filePath);
                    var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                    if (loaded != null)
                    {
                        _settings = loaded;
                        PreferredAudioOutputDeviceId = loaded.PreferredAudioOutputDeviceId;
                        PlaybackRate = loaded.PlaybackRate;
                        LyricsFontScale = loaded.LyricsFontScale;
                        if (string.IsNullOrEmpty(_settings.AppFont))
                        {
                            _settings.AppFont = "Inter";
                            Save();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SettingsService] Failed to load settings: {ex.Message}");
            }
        }
    }

    private void ApplyToServices()
    {
        try
        {
            _musicService.PreferredQuality = _settings.PreferredQuality;
            YandexBypassProxy.Instance.IsEnabled = _settings.AutoBypassProxyForYandex;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SettingsService] Failed to apply settings to services: {ex.Message}");
        }
    }

    public void Save()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _isDirty = true;
            if (_saveDebounceTimer == null)
            {
                _saveDebounceTimer = new System.Threading.Timer(_ => Flush(), null, 350, Timeout.Infinite);
            }
            else
            {
                _saveDebounceTimer.Change(350, Timeout.Infinite);
            }
        }
    }

    public void Flush() => TryFlush();

    public bool TryFlush()
    {
        lock (_lock)
        {
            if (!_isDirty) return true;
            try
            {
                string json = JsonSerializer.Serialize(_settings, JsonOptions);
                string tmpPath = _filePath + ".tmp";
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, _filePath, overwrite: true);
                _isDirty = false;
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SettingsService] Failed to save settings: {ex.Message}");
                return false;
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _saveDebounceTimer?.Dispose();
            _saveDebounceTimer = null;
        }
        Flush();
    }

    private void NotifyChanged(string propName)
    {
        SettingChanged?.Invoke(this, propName);
    }
}
