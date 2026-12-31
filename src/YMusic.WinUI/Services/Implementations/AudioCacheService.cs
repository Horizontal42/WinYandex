#nullable enable

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI.Services.Implementations;

public sealed class AudioCacheEntry
{
    [JsonPropertyName("trackId")]
    public string TrackId { get; set; } = string.Empty;

    [JsonPropertyName("qualityKey")]
    public string QualityKey { get; set; } = string.Empty;

    [JsonPropertyName("relativePath")]
    public string RelativePath { get; set; } = string.Empty;

    [JsonPropertyName("fileSizeBytes")]
    public long FileSizeBytes { get; set; }

    [JsonPropertyName("codec")]
    public string Codec { get; set; } = string.Empty;

    [JsonPropertyName("bitrateInKbps")]
    public int BitrateInKbps { get; set; }

    [JsonPropertyName("cachedAtUtc")]
    public DateTime CachedAtUtc { get; set; }

    [JsonPropertyName("lastAccessedUtc")]
    public DateTime LastAccessedUtc { get; set; }
}

public sealed class AudioCacheMetadata
{
    [JsonPropertyName("version")]
    public int Version { get; set; } = 2;

    [JsonPropertyName("entries")]
    public Dictionary<string, AudioCacheEntry> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class AudioCacheService : IAudioCacheService
{
    private const int MaxTempDecryptedFiles = 4;

    private readonly ISettingsService _settingsService;
    private string _cacheBaseDir;
    private string _audioDir;
    private string _tempDecryptedDir;
    private string _indexFilePath;

    public string CacheDirectory => _cacheBaseDir;
    public string AudioDirectory => _audioDir;

    private readonly object _lock = new();
    private AudioCacheMetadata _metadata = new();
    private readonly ConcurrentDictionary<string, byte> _cachedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeDownloads = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _downloadSemaphore = new(2, 2);
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly System.Timers.Timer _saveDebounceTimer;
    private bool _isDirty;
    private bool _isDisposed;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public event EventHandler? CacheUpdated;

    public static string GetDefaultCacheDir()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(appData, "YMusic", "Cache");
    }

    private static string ResolveCacheDir(string? configuredDir)
    {
        if (string.IsNullOrWhiteSpace(configuredDir))
        {
            return GetDefaultCacheDir();
        }

        try
        {
            return Path.GetFullPath(configuredDir);
        }
        catch
        {
            return GetDefaultCacheDir();
        }
    }

    internal static string GetQualityKey(AudioQualityPreference preference) => preference switch
    {
        AudioQualityPreference.LowQuality => "lq",
        AudioQualityPreference.AacPreferred => "aac",
        AudioQualityPreference.Mp3Preferred => "mp3",
        AudioQualityPreference.Lossless => "lossless",
        _ => "hq"
    };

    internal static string MakeCacheKey(string trackId, string qualityKey) => $"{trackId}|{qualityKey}";

    private static string ResolveStorageQualityKey(AudioQualityPreference requested, StreamAudioQuality? actual)
    {
        if (actual == null)
        {
            return GetQualityKey(requested);
        }

        if (actual.IsLossless)
        {
            return "lossless";
        }

        if (requested == AudioQualityPreference.LowQuality || actual.IsLowQuality)
        {
            return "lq";
        }

        if (requested == AudioQualityPreference.Lossless)
        {
            // Requested lossless but server/fallback returned lossy HQ: store under actual HQ tier, not lossless.
            if (actual.Codec.Contains("aac", StringComparison.OrdinalIgnoreCase)) return "aac";
            if (actual.Codec.Contains("mp3", StringComparison.OrdinalIgnoreCase)) return "mp3";
            return "hq";
        }

        if (requested == AudioQualityPreference.AacPreferred)
        {
            return actual.Codec.Contains("aac", StringComparison.OrdinalIgnoreCase) ? "aac" : "mp3";
        }

        if (requested == AudioQualityPreference.Mp3Preferred)
        {
            return actual.Codec.Contains("mp3", StringComparison.OrdinalIgnoreCase) ? "mp3" : "aac";
        }

        return "hq";
    }

    private static string InferQualityKeyFromEntry(AudioCacheEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.QualityKey))
        {
            return entry.QualityKey.ToLowerInvariant();
        }

        if (entry.Codec.StartsWith("flac", StringComparison.OrdinalIgnoreCase))
        {
            return "lossless";
        }

        if (entry.BitrateInKbps > 0 && entry.BitrateInKbps <= 128)
        {
            return "lq";
        }

        if (entry.Codec.Contains("aac", StringComparison.OrdinalIgnoreCase))
        {
            return "aac";
        }

        if (entry.Codec.Contains("mp3", StringComparison.OrdinalIgnoreCase))
        {
            return "mp3";
        }

        return "hq";
    }

    private static bool MatchesPreference(AudioCacheEntry entry, AudioQualityPreference preference)
    {
        bool isLossless = entry.Codec.StartsWith("flac", StringComparison.OrdinalIgnoreCase);
        bool isLowBitrate = !isLossless && entry.BitrateInKbps > 0 && entry.BitrateInKbps <= 128;

        return preference switch
        {
            AudioQualityPreference.Lossless => isLossless,
            AudioQualityPreference.LowQuality =>
                string.Equals(entry.QualityKey, "lq", StringComparison.OrdinalIgnoreCase) || isLowBitrate,
            AudioQualityPreference.AacPreferred =>
                entry.Codec.Contains("aac", StringComparison.OrdinalIgnoreCase) && !isLowBitrate,
            AudioQualityPreference.Mp3Preferred =>
                entry.Codec.Contains("mp3", StringComparison.OrdinalIgnoreCase) && !isLowBitrate,
            _ => !isLossless && !isLowBitrate
        };
    }

    public AudioCacheService(ISettingsService settingsService, HttpClient? httpClient = null)
    {
        _settingsService = settingsService;
        _ownsHttpClient = httpClient == null;
        _httpClient = httpClient ?? new HttpClient(YandexBypassProxy.CreateHandler(TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(15)))
        {
            Timeout = TimeSpan.FromMinutes(5)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("YMusic/1.0 (Windows NT 10.0; Win64; x64)");

        string configured = _settingsService.AudioCacheLocation;
        _cacheBaseDir = ResolveCacheDir(configured);
        _audioDir = Path.Combine(_cacheBaseDir, "Audio");
        _tempDecryptedDir = Path.Combine(_cacheBaseDir, "TempDecrypted");
        _indexFilePath = Path.Combine(_cacheBaseDir, "audio_cache_index.json");

        try
        {
            Directory.CreateDirectory(_cacheBaseDir);
            Directory.CreateDirectory(_audioDir);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AudioCache] Failed to initialize directory '{_cacheBaseDir}': {ex.Message}. Falling back to default.");
            _cacheBaseDir = GetDefaultCacheDir();
            _audioDir = Path.Combine(_cacheBaseDir, "Audio");
            _tempDecryptedDir = Path.Combine(_cacheBaseDir, "TempDecrypted");
            _indexFilePath = Path.Combine(_cacheBaseDir, "audio_cache_index.json");
            try
            {
                Directory.CreateDirectory(_cacheBaseDir);
                Directory.CreateDirectory(_audioDir);
            }
            catch { }
        }

        _saveDebounceTimer = new System.Timers.Timer(2000)
        {
            AutoReset = false
        };
        _saveDebounceTimer.Elapsed += (_, _) => FlushIndexIfDirty();

        _settingsService.SettingChanged += OnSettingChanged;

        _ = Task.Run(() =>
        {
            LoadIndexAndSelfHeal();
            NotifyCacheUpdated();
        });
    }

    public async Task<bool> ChangeCacheLocationAsync(string? newLocation, bool moveExistingFiles = true)
    {
        string targetBaseDir = ResolveCacheDir(newLocation);
        string currentBaseDir;
        lock (_lock)
        {
            currentBaseDir = _cacheBaseDir;
        }

        if (string.Equals(Path.GetFullPath(targetBaseDir).TrimEnd('\\'), Path.GetFullPath(currentBaseDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string targetAudioDir = Path.Combine(targetBaseDir, "Audio");
        string targetTempDir = Path.Combine(targetBaseDir, "TempDecrypted");
        string targetIndexFilePath = Path.Combine(targetBaseDir, "audio_cache_index.json");

        try
        {
            Directory.CreateDirectory(targetBaseDir);
            Directory.CreateDirectory(targetAudioDir);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AudioCache] Failed to create directories at '{targetBaseDir}': {ex.Message}");
            throw new InvalidOperationException($"Cannot access or create target directory '{targetBaseDir}': {ex.Message}", ex);
        }

        // Cancel pending background downloads
        foreach (var kvp in _activeDownloads)
        {
            try { kvp.Value.Cancel(); } catch { }
        }
        _activeDownloads.Clear();

        await Task.Run(() =>
        {
            lock (_lock)
            {
                _saveDebounceTimer.Stop();
                FlushIndexIfDirty();

                if (moveExistingFiles && Directory.Exists(_audioDir))
                {
                    try
                    {
                        var files = Directory.GetFiles(_audioDir);
                        foreach (var file in files)
                        {
                            try
                            {
                                string fileName = Path.GetFileName(file);
                                string destFile = Path.Combine(targetAudioDir, fileName);
                                if (!File.Exists(destFile))
                                {
                                    File.Copy(file, destFile, overwrite: true);
                                }
                                try { File.Delete(file); } catch { }
                            }
                            catch (Exception ex)
                            {
                                Debug.WriteLine($"[AudioCache] Error copying audio file '{file}': {ex.Message}");
                            }
                        }

                        if (File.Exists(_indexFilePath))
                        {
                            try
                            {
                                File.Copy(_indexFilePath, targetIndexFilePath, overwrite: true);
                                try { File.Delete(_indexFilePath); } catch { }
                            }
                            catch { }
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[AudioCache] Error during cache migration: {ex.Message}");
                    }
                }

                CleanupTempDecryptedDirLocked(_tempDecryptedDir, keepCount: 0);

                _cacheBaseDir = targetBaseDir;
                _audioDir = targetAudioDir;
                _tempDecryptedDir = targetTempDir;
                _indexFilePath = targetIndexFilePath;

                LoadIndexAndSelfHeal();
            }
        });

        _settingsService.AudioCacheLocation = (string.Equals(targetBaseDir, GetDefaultCacheDir(), StringComparison.OrdinalIgnoreCase) ? string.Empty : targetBaseDir);
        NotifyCacheUpdated();
        return true;
    }

    private void OnSettingChanged(object? sender, string propName)
    {
        if (propName == nameof(ISettingsService.CacheSizeLimitMb))
        {
            _ = Task.Run(EnforceCacheLimit);
        }
        else if (propName == nameof(ISettingsService.PreferredQuality))
        {
            NotifyCacheUpdated();
        }
    }

    private void LoadIndexAndSelfHeal()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_indexFilePath))
                {
                    string json = File.ReadAllText(_indexFilePath);
                    var loaded = JsonSerializer.Deserialize<AudioCacheMetadata>(json, JsonOptions);
                    if (loaded?.Entries != null)
                    {
                        loaded.Entries = new Dictionary<string, AudioCacheEntry>(loaded.Entries, StringComparer.OrdinalIgnoreCase);
                        _metadata = loaded;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioCache] Error loading index: {ex.Message}");
                _metadata = new AudioCacheMetadata();
            }

            // Cleanup partial/temporary files from interrupted previous sessions
            try
            {
                var tempFiles = Directory.GetFiles(_audioDir, "temp_*");
                foreach (var tempFile in tempFiles)
                {
                    try { File.Delete(tempFile); } catch { }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioCache] Error cleaning temp files: {ex.Message}");
            }

            CleanupTempDecryptedDirLocked(_tempDecryptedDir, keepCount: 0);

            bool changed = false;

            // Migrate v1 index keys ("trackId") to v2 quality-aware keys ("trackId|qualityKey")
            var migratedEntries = new Dictionary<string, AudioCacheEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in _metadata.Entries)
            {
                var entry = kvp.Value;
                if (string.IsNullOrWhiteSpace(entry.TrackId))
                {
                    int sep = kvp.Key.IndexOf('|');
                    entry.TrackId = sep > 0 ? kvp.Key[..sep] : kvp.Key;
                    changed = true;
                }

                string qualityKey;
                int pipeIndex = kvp.Key.IndexOf('|');
                if (pipeIndex > 0 && pipeIndex < kvp.Key.Length - 1)
                {
                    qualityKey = string.IsNullOrWhiteSpace(entry.QualityKey)
                        ? kvp.Key[(pipeIndex + 1)..].ToLowerInvariant()
                        : entry.QualityKey.ToLowerInvariant();
                }
                else
                {
                    qualityKey = InferQualityKeyFromEntry(entry);
                    changed = true;
                }

                if (!string.Equals(entry.QualityKey, qualityKey, StringComparison.OrdinalIgnoreCase))
                {
                    entry.QualityKey = qualityKey;
                    changed = true;
                }

                string normalizedKey = MakeCacheKey(entry.TrackId, qualityKey);
                if (!string.Equals(kvp.Key, normalizedKey, StringComparison.OrdinalIgnoreCase))
                {
                    changed = true;
                }

                migratedEntries[normalizedKey] = entry;
            }

            if (_metadata.Version != 2)
            {
                _metadata.Version = 2;
                changed = true;
            }

            _metadata.Entries = migratedEntries;

            // Self-heal: remove missing or empty entries from index
            var missingKeys = new List<string>();
            foreach (var kvp in _metadata.Entries)
            {
                string fullPath = Path.Combine(_cacheBaseDir, kvp.Value.RelativePath);
                if (!File.Exists(fullPath))
                {
                    missingKeys.Add(kvp.Key);
                }
                else
                {
                    try
                    {
                        var info = new FileInfo(fullPath);
                        if (info.Length == 0)
                        {
                            missingKeys.Add(kvp.Key);
                            try { File.Delete(fullPath); } catch { }
                        }
                        else
                        {
                            kvp.Value.FileSizeBytes = info.Length;
                        }
                    }
                    catch
                    {
                        missingKeys.Add(kvp.Key);
                    }
                }
            }

            if (missingKeys.Count > 0)
            {
                foreach (var k in missingKeys)
                {
                    _metadata.Entries.Remove(k);
                }
                changed = true;
            }

            if (EnforceCacheLimitLocked())
            {
                changed = true;
            }

            if (changed)
            {
                SaveIndexLocked();
            }

            RebuildCachedKeysLocked();
        }
    }

    private void RebuildCachedKeysLocked()
    {
        _cachedKeys.Clear();
        foreach (var key in _metadata.Entries.Keys)
        {
            _cachedKeys.TryAdd(key, 0);
        }
    }

    public bool TryGetCachedTrack(string trackId, out string? filePath, out StreamAudioQuality? quality, bool updateAccessTime = true) =>
        TryGetCachedTrack(trackId, _settingsService.PreferredQuality, out filePath, out quality, updateAccessTime);

    public bool TryGetCachedTrack(
        string trackId,
        AudioQualityPreference preference,
        out string? filePath,
        out StreamAudioQuality? quality,
        bool updateAccessTime = true)
    {
        filePath = null;
        quality = null;

        if (string.IsNullOrWhiteSpace(trackId) || !_settingsService.AudioCacheEnabled)
        {
            return false;
        }

        lock (_lock)
        {
            string primaryKey = MakeCacheKey(trackId, GetQualityKey(preference));
            if (TryGetValidEntryLocked(primaryKey, preference, updateAccessTime, out filePath, out quality))
            {
                return true;
            }

            // HighestBitrate can reuse an already-cached HQ MP3 (320k) or HQ AAC entry.
            if (preference == AudioQualityPreference.HighestBitrate)
            {
                if (TryGetValidEntryLocked(MakeCacheKey(trackId, "mp3"), preference, updateAccessTime, out filePath, out quality) &&
                    (quality?.BitrateInKbps ?? 0) >= 320)
                {
                    return true;
                }
                filePath = null;
                quality = null;

                if (TryGetValidEntryLocked(MakeCacheKey(trackId, "aac"), preference, updateAccessTime, out filePath, out quality) &&
                    (quality?.BitrateInKbps ?? 0) >= 192)
                {
                    return true;
                }
                filePath = null;
                quality = null;
            }
        }

        return false;
    }

    private bool TryGetValidEntryLocked(
        string cacheKey,
        AudioQualityPreference preference,
        bool updateAccessTime,
        out string? filePath,
        out StreamAudioQuality? quality)
    {
        filePath = null;
        quality = null;

        if (!_metadata.Entries.TryGetValue(cacheKey, out var entry))
        {
            return false;
        }

        if (!MatchesPreference(entry, preference))
        {
            return false;
        }

        string fullPath = Path.Combine(_cacheBaseDir, entry.RelativePath);
        if (File.Exists(fullPath))
        {
            if (updateAccessTime)
            {
                entry.LastAccessedUtc = DateTime.UtcNow;
                _isDirty = true;
                if (!_isDisposed)
                {
                    _saveDebounceTimer.Stop();
                    _saveDebounceTimer.Start();
                }
            }

            filePath = fullPath;
            quality = new StreamAudioQuality
            {
                Codec = entry.Codec,
                BitrateInKbps = entry.BitrateInKbps,
                Transport = "raw",
                IsCached = true
            };
            return true;
        }

        // File disappeared on disk — prune stale index entry.
        _metadata.Entries.Remove(cacheKey);
        _cachedKeys.TryRemove(cacheKey, out _);
        _isDirty = true;
        if (!_isDisposed)
        {
            _saveDebounceTimer.Stop();
            _saveDebounceTimer.Start();
        }
        return false;
    }

    public bool IsTrackCached(string trackId)
    {
        if (string.IsNullOrWhiteSpace(trackId) || !_settingsService.AudioCacheEnabled)
        {
            return false;
        }

        var pref = _settingsService.PreferredQuality;
        if (_cachedKeys.ContainsKey(MakeCacheKey(trackId, GetQualityKey(pref))))
        {
            return true;
        }

        if (pref == AudioQualityPreference.HighestBitrate)
        {
            return _cachedKeys.ContainsKey(MakeCacheKey(trackId, "mp3")) ||
                   _cachedKeys.ContainsKey(MakeCacheKey(trackId, "aac"));
        }

        return false;
    }

    public void EnqueueDownload(string trackId, string streamUrl, StreamAudioQuality? quality) =>
        EnqueueDownload(trackId, streamUrl, quality, _settingsService.PreferredQuality);

    public void EnqueueDownload(string trackId, string streamUrl, StreamAudioQuality? quality, AudioQualityPreference preference)
    {
        if (string.IsNullOrWhiteSpace(trackId) ||
            string.IsNullOrWhiteSpace(streamUrl) ||
            !_settingsService.AudioCacheEnabled)
        {
            return;
        }

        // Skip if stream is already a local file
        if (streamUrl.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
            (streamUrl.Length > 2 && streamUrl[1] == ':'))
        {
            return;
        }

        string qualityKey = ResolveStorageQualityKey(preference, quality);
        string cacheKey = MakeCacheKey(trackId, qualityKey);

        lock (_lock)
        {
            if (_metadata.Entries.TryGetValue(cacheKey, out var existing))
            {
                string fullPath = Path.Combine(_cacheBaseDir, existing.RelativePath);
                if (File.Exists(fullPath))
                {
                    return;
                }
            }
        }

        if (_activeDownloads.ContainsKey(cacheKey))
        {
            return;
        }

        _ = CacheTrackAsync(trackId, streamUrl, quality, preference);
    }

    public Task<string?> CacheTrackAsync(
        string trackId,
        string streamUrl,
        StreamAudioQuality? quality,
        CancellationToken cancellationToken = default) =>
        CacheTrackAsync(trackId, streamUrl, quality, _settingsService.PreferredQuality, cancellationToken);

    public async Task<string?> CacheTrackAsync(
        string trackId,
        string streamUrl,
        StreamAudioQuality? quality,
        AudioQualityPreference preference,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(trackId) ||
            string.IsNullOrWhiteSpace(streamUrl) ||
            !_settingsService.AudioCacheEnabled)
        {
            return null;
        }

        string qualityKey = ResolveStorageQualityKey(preference, quality);
        string cacheKey = MakeCacheKey(trackId, qualityKey);

        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (!_activeDownloads.TryAdd(cacheKey, cts))
        {
            cts.Dispose();
            return null; // Already being downloaded in background
        }

        try
        {
            await _downloadSemaphore.WaitAsync(cts.Token).ConfigureAwait(false);
            try
            {
                return await DownloadAndStoreInCacheAsync(trackId, streamUrl, quality, qualityKey, cacheKey, cts.Token)
                    .ConfigureAwait(false);
            }
            finally
            {
                try { _downloadSemaphore.Release(); } catch (ObjectDisposedException) { }
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _activeDownloads.TryRemove(cacheKey, out _);
            cts.Dispose();
        }
    }

    public async Task<string?> PrepareEncryptedStreamAsync(
        string trackId,
        string streamUrl,
        StreamAudioQuality quality,
        AudioQualityPreference preference,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(trackId) ||
            string.IsNullOrWhiteSpace(streamUrl) ||
            quality == null ||
            !quality.IsEncrypted ||
            !StreamDecryptor.TryParseKey(quality.Key, out _))
        {
            return null;
        }

        // Fast path: already decrypted in disk cache
        if (_settingsService.AudioCacheEnabled &&
            TryGetCachedTrack(trackId, preference, out var cachedPath, out _) &&
            !string.IsNullOrEmpty(cachedPath))
        {
            return cachedPath;
        }

        if (_settingsService.AudioCacheEnabled)
        {
            string qualityKey = ResolveStorageQualityKey(preference, quality);
            string cacheKey = MakeCacheKey(trackId, qualityKey);

            // Cancel any lower-priority background download for the exact same cache key so foreground playback never stalls.
            if (_activeDownloads.TryRemove(cacheKey, out var bgCts))
            {
                try { bgCts.Cancel(); } catch { }
            }

            return await DownloadAndStoreInCacheAsync(trackId, streamUrl, quality, qualityKey, cacheKey, cancellationToken)
                .ConfigureAwait(false);
        }

        // Disk cache disabled: decrypt into managed temporary file so encrypted URL is never passed to MediaPlayer/AudioGraph.
        return await DownloadAndDecryptToTempFileAsync(trackId, streamUrl, quality, cancellationToken)
            .ConfigureAwait(false);
    }

    public void RemoveCachedTrack(string trackId, AudioQualityPreference preference)
    {
        if (string.IsNullOrWhiteSpace(trackId))
        {
            return;
        }

        string cacheKey = MakeCacheKey(trackId, GetQualityKey(preference));
        bool removed = false;
        lock (_lock)
        {
            if (_metadata.Entries.TryGetValue(cacheKey, out var entry))
            {
                string fullPath = Path.Combine(_cacheBaseDir, entry.RelativePath);
                try
                {
                    if (File.Exists(fullPath))
                    {
                        File.Delete(fullPath);
                    }
                }
                catch { }

                _metadata.Entries.Remove(cacheKey);
                _cachedKeys.TryRemove(cacheKey, out _);
                SaveIndexLocked();
                removed = true;
            }
        }

        if (removed)
        {
            NotifyCacheUpdated();
        }
    }

    private async Task<string?> DownloadAndStoreInCacheAsync(
        string trackId,
        string streamUrl,
        StreamAudioQuality? quality,
        string qualityKey,
        string cacheKey,
        CancellationToken cancellationToken)
    {
        string baseDirAtStart;
        string audioDirAtStart;
        lock (_lock)
        {
            baseDirAtStart = _cacheBaseDir;
            audioDirAtStart = _audioDir;

            if (_metadata.Entries.TryGetValue(cacheKey, out var existingEntry))
            {
                string existingFullPath = Path.Combine(_cacheBaseDir, existingEntry.RelativePath);
                if (File.Exists(existingFullPath))
                {
                    return existingFullPath;
                }
            }
        }

        string sanitizedId = SanitizeFileName(trackId);
        string codec = string.IsNullOrWhiteSpace(quality?.Codec) ? "mp3" : quality.Codec.ToLowerInvariant();
        string sanitizedCodec = SanitizeFileName(codec);
        int bitrate = quality?.BitrateInKbps ?? 0;

        string tempFileName = $"temp_{sanitizedId}_{qualityKey}_{Guid.NewGuid():N}.part";
        string tempFullPath = Path.Combine(audioDirAtStart, tempFileName);

        try
        {
            Directory.CreateDirectory(audioDirAtStart);
            var (ok, ext, fileSize) = await DownloadAndOptionallyDecryptAsync(streamUrl, quality, tempFullPath, cancellationToken)
                .ConfigureAwait(false);
            if (!ok || string.IsNullOrEmpty(ext))
            {
                TryDeleteFile(tempFullPath);
                return null;
            }

            string targetFileName = $"{sanitizedId}_{qualityKey}_{sanitizedCodec}_{bitrate}{ext}";
            string targetRelativePath = Path.Combine("Audio", targetFileName);
            string targetFullPath = Path.Combine(baseDirAtStart, targetRelativePath);

            var entry = new AudioCacheEntry
            {
                TrackId = trackId,
                QualityKey = qualityKey,
                RelativePath = targetRelativePath,
                FileSizeBytes = fileSize,
                Codec = codec,
                BitrateInKbps = bitrate,
                CachedAtUtc = DateTime.UtcNow,
                LastAccessedUtc = DateTime.UtcNow
            };

            lock (_lock)
            {
                if (_isDisposed ||
                    cancellationToken.IsCancellationRequested ||
                    !string.Equals(_cacheBaseDir, baseDirAtStart, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteFile(tempFullPath);
                    return null;
                }

                if (_metadata.Entries.TryGetValue(cacheKey, out var previousEntry) &&
                    !string.Equals(previousEntry.RelativePath, targetRelativePath, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteFile(Path.Combine(_cacheBaseDir, previousEntry.RelativePath));
                }

                if (File.Exists(targetFullPath))
                {
                    try
                    {
                        File.Delete(targetFullPath);
                    }
                    catch
                    {
                        // Existing target might be open by AudioGraph; return it if valid.
                        TryDeleteFile(tempFullPath);
                        if (new FileInfo(targetFullPath).Length > 0)
                        {
                            return targetFullPath;
                        }
                        return null;
                    }
                }

                File.Move(tempFullPath, targetFullPath);

                _metadata.Entries[cacheKey] = entry;
                _cachedKeys.TryAdd(cacheKey, 0);
                EnforceCacheLimitLocked(cacheKey);
                SaveIndexLocked();
            }

            NotifyCacheUpdated();
            return targetFullPath;
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempFullPath);
            return null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AudioCache] Download/decrypt failed for track {trackId} ({qualityKey}): {ex.Message}");
            TryDeleteFile(tempFullPath);
            return null;
        }
    }

    private async Task<string?> DownloadAndDecryptToTempFileAsync(
        string trackId,
        string streamUrl,
        StreamAudioQuality quality,
        CancellationToken cancellationToken)
    {
        string tempDir;
        lock (_lock)
        {
            tempDir = _tempDecryptedDir;
        }

        string sanitizedId = SanitizeFileName(trackId);
        string tempPartPath = Path.Combine(tempDir, $"part_{sanitizedId}_{Guid.NewGuid():N}.part");

        try
        {
            Directory.CreateDirectory(tempDir);
            var (ok, ext, _) = await DownloadAndOptionallyDecryptAsync(streamUrl, quality, tempPartPath, cancellationToken)
                .ConfigureAwait(false);
            if (!ok || string.IsNullOrEmpty(ext))
            {
                TryDeleteFile(tempPartPath);
                return null;
            }

            string finalPath = Path.Combine(tempDir, $"dec_{sanitizedId}_{Guid.NewGuid():N}{ext}");
            File.Move(tempPartPath, finalPath, overwrite: true);

            lock (_lock)
            {
                CleanupTempDecryptedDirLocked(tempDir, keepCount: MaxTempDecryptedFiles);
            }

            return finalPath;
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempPartPath);
            return null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AudioCache] Temp decrypt failed for track {trackId}: {ex.Message}");
            TryDeleteFile(tempPartPath);
            return null;
        }
    }

    private async Task<(bool Success, string? Extension, long FileSize)> DownloadAndOptionallyDecryptAsync(
        string streamUrl,
        StreamAudioQuality? quality,
        string tempFullPath,
        CancellationToken cancellationToken)
    {
        bool isEncrypted = quality?.IsEncrypted == true;
        byte[]? aesKey = null;
        if (isEncrypted && !StreamDecryptor.TryParseKey(quality!.Key, out aesKey))
        {
            Debug.WriteLine("[AudioCache] Invalid AES-128 key for encraw stream.");
            return (false, null, 0);
        }

        using var response = await _httpClient.GetAsync(streamUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return (false, null, 0);
        }

        long? expectedContentLength = response.Content.Headers.ContentLength;

        await using (var remoteStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
        await using (var fileStream = new FileStream(tempFullPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            if (isEncrypted && aesKey != null)
            {
                await StreamDecryptor.DecryptStreamAsync(remoteStream, fileStream, aesKey, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await remoteStream.CopyToAsync(fileStream, 81920, cancellationToken).ConfigureAwait(false);
            }

            await fileStream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        var fileInfo = new FileInfo(tempFullPath);
        if (!fileInfo.Exists ||
            fileInfo.Length < 1024 ||
            (expectedContentLength.HasValue && expectedContentLength.Value > 0 && fileInfo.Length != expectedContentLength.Value))
        {
            return (false, null, 0);
        }

        byte[] header = new byte[16];
        int headerRead;
        await using (var verifyStream = new FileStream(tempFullPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            headerRead = await verifyStream.ReadAsync(header.AsMemory(0, header.Length), cancellationToken)
                .ConfigureAwait(false);
        }

        if (isEncrypted && !StreamDecryptor.HasValidAudioHeader(header.AsSpan(0, headerRead), quality?.Codec))
        {
            Debug.WriteLine($"[AudioCache] Decrypted stream header validation failed for codec '{quality?.Codec}'.");
            return (false, null, 0);
        }

        string ext = StreamDecryptor.ResolveFileExtension(quality?.Codec, header.AsSpan(0, headerRead));
        return (true, ext, fileInfo.Length);
    }

    private static void CleanupTempDecryptedDirLocked(string dir, int keepCount)
    {
        try
        {
            if (!Directory.Exists(dir))
            {
                return;
            }

            var files = new DirectoryInfo(dir)
                .GetFiles()
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();

            for (int i = keepCount; i < files.Count; i++)
            {
                TryDeleteFile(files[i].FullName);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AudioCache] Error cleaning TempDecrypted dir: {ex.Message}");
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch { }
    }

    public Task ClearCacheAsync()
    {
        return Task.Run(() =>
        {
            // Cancel active downloads
            foreach (var kvp in _activeDownloads)
            {
                try { kvp.Value.Cancel(); } catch { }
            }
            _activeDownloads.Clear();

            lock (_lock)
            {
                _saveDebounceTimer.Stop();
                _isDirty = false;

                try
                {
                    if (Directory.Exists(_audioDir))
                    {
                        var files = Directory.GetFiles(_audioDir);
                        foreach (var file in files)
                        {
                            TryDeleteFile(file);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[AudioCache] Error clearing audio files: {ex.Message}");
                }

                CleanupTempDecryptedDirLocked(_tempDecryptedDir, keepCount: 0);

                _metadata.Entries.Clear();
                _cachedKeys.Clear();
                SaveIndexLocked();
            }

            NotifyCacheUpdated();
        });
    }

    public long GetTotalCacheSizeBytes()
    {
        lock (_lock)
        {
            long total = 0;
            foreach (var entry in _metadata.Entries.Values)
            {
                total += entry.FileSizeBytes;
            }
            return total;
        }
    }

    public int GetCachedTrackCount()
    {
        lock (_lock)
        {
            return _metadata.Entries.Count;
        }
    }

    public void EnforceCacheLimit()
    {
        bool evicted;
        lock (_lock)
        {
            evicted = EnforceCacheLimitLocked();
            if (evicted)
            {
                SaveIndexLocked();
            }
        }
        if (evicted)
        {
            NotifyCacheUpdated();
        }
    }

    private bool EnforceCacheLimitLocked(string? protectedKey = null)
    {
        int limitMb = _settingsService.CacheSizeLimitMb;
        if (limitMb <= 0)
        {
            return false; // 0 = unlimited
        }

        long limitBytes = (long)limitMb * 1024 * 1024;
        long totalBytes = _metadata.Entries.Values.Sum(e => e.FileSizeBytes);

        if (totalBytes <= limitBytes)
        {
            return false;
        }

        // Cushion target: trim down to 85% of limit to prevent constant eviction
        long targetBytes = (long)(limitBytes * 0.85);

        // LRU: evict oldest accessed first
        var sortedEntries = _metadata.Entries
            .Where(kvp => protectedKey == null || !string.Equals(kvp.Key, protectedKey, StringComparison.OrdinalIgnoreCase))
            .OrderBy(kvp => kvp.Value.LastAccessedUtc)
            .ToList();

        var evictedKeys = new List<string>();

        foreach (var kvp in sortedEntries)
        {
            string fullPath = Path.Combine(_cacheBaseDir, kvp.Value.RelativePath);
            bool deleted = false;
            try
            {
                if (File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                }
                deleted = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioCache] Could not delete evicted file {fullPath}: {ex.Message}");
            }

            if (deleted)
            {
                evictedKeys.Add(kvp.Key);
                totalBytes -= kvp.Value.FileSizeBytes;
            }

            if (totalBytes <= targetBytes)
            {
                break;
            }
        }

        foreach (var key in evictedKeys)
        {
            _metadata.Entries.Remove(key);
            _cachedKeys.TryRemove(key, out _);
        }

        return evictedKeys.Count > 0;
    }

    private void SaveIndexLocked()
    {
        try
        {
            string json = JsonSerializer.Serialize(_metadata, JsonOptions);
            string tmpFile = _indexFilePath + ".tmp";
            File.WriteAllText(tmpFile, json);
            File.Move(tmpFile, _indexFilePath, overwrite: true);
            _isDirty = false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AudioCache] Error saving index: {ex.Message}");
        }
    }

    private void FlushIndexIfDirty()
    {
        lock (_lock)
        {
            if (_isDirty)
            {
                SaveIndexLocked();
            }
        }
    }

    private void NotifyCacheUpdated()
    {
        CacheUpdated?.Invoke(this, EventArgs.Empty);
    }

    public static string SanitizeFileName(string id)
    {
        var invalidChars = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(id.Length);
        foreach (var c in id)
        {
            sb.Append(invalidChars.Contains(c) ? '_' : c);
        }
        return sb.ToString();
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        _settingsService.SettingChanged -= OnSettingChanged;
        _saveDebounceTimer.Stop();
        _saveDebounceTimer.Dispose();

        FlushIndexIfDirty();

        lock (_lock)
        {
            CleanupTempDecryptedDirLocked(_tempDecryptedDir, keepCount: 0);
        }

        foreach (var kvp in _activeDownloads)
        {
            try { kvp.Value.Cancel(); } catch { }
        }
        _activeDownloads.Clear();
        _downloadSemaphore.Dispose();
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
