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
    public int Version { get; set; } = 1;

    [JsonPropertyName("entries")]
    public Dictionary<string, AudioCacheEntry> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class AudioCacheService : IAudioCacheService
{
    private readonly ISettingsService _settingsService;
    private string _cacheBaseDir;
    private string _audioDir;
    private string _indexFilePath;

    public string CacheDirectory => _cacheBaseDir;
    public string AudioDirectory => _audioDir;

    private readonly object _lock = new();
    private AudioCacheMetadata _metadata = new();
    private readonly ConcurrentDictionary<string, byte> _cachedIds = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeDownloads = new();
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

    public AudioCacheService(ISettingsService settingsService, HttpClient? httpClient = null)
    {
        _settingsService = settingsService;
        _ownsHttpClient = httpClient == null;
        _httpClient = httpClient ?? new HttpClient(YandexBypassProxy.CreateHandler(TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(15)))
        {
            Timeout = TimeSpan.FromMinutes(2)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("YMusic/1.0 (Windows NT 10.0; Win64; x64)");

        string configured = _settingsService.AudioCacheLocation;
        _cacheBaseDir = ResolveCacheDir(configured);
        _audioDir = Path.Combine(_cacheBaseDir, "Audio");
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

                _cacheBaseDir = targetBaseDir;
                _audioDir = targetAudioDir;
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

            // Self-heal: remove missing entries from index
            bool changed = false;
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

                            // Self-heal/migrate: if file is named .flac but is actually an ISO-BMFF (MP4) container
                            if (kvp.Value.RelativePath.EndsWith(".flac", StringComparison.OrdinalIgnoreCase))
                            {
                                if (DetectAudioContainerExtension(fullPath, kvp.Value.Codec) == ".mp4")
                                {
                                    string newRelativePath = Path.ChangeExtension(kvp.Value.RelativePath, ".mp4");
                                    string newFullPath = Path.Combine(_cacheBaseDir, newRelativePath);
                                    try
                                    {
                                        if (File.Exists(newFullPath)) File.Delete(newFullPath);
                                        File.Move(fullPath, newFullPath);
                                        kvp.Value.RelativePath = newRelativePath;
                                        changed = true;
                                        Debug.WriteLine($"[AudioCache] Migrated FLAC-in-MP4 from .flac to .mp4: {newRelativePath}");
                                    }
                                    catch (Exception ex)
                                    {
                                        Debug.WriteLine($"[AudioCache] Failed to migrate file {fullPath}: {ex.Message}");
                                    }
                                }
                            }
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

            if (changed)
            {
                SaveIndexLocked();
            }

            EnforceCacheLimitLocked();
            _cachedIds.Clear();
            foreach (var key in _metadata.Entries.Keys)
            {
                _cachedIds.TryAdd(key, 0);
            }
        }
    }

    public static string DetectAudioContainerExtension(string filePath, string? reportedCodec)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            byte[] header = new byte[16];
            int read = fs.Read(header, 0, header.Length);
            if (read >= 8)
            {
                // ISO-BMFF / MP4 container signature: 'ftyp' at offset 4
                if (header[4] == 0x66 && header[5] == 0x74 && header[6] == 0x79 && header[7] == 0x70)
                {
                    return ".mp4";
                }
                // Raw FLAC signature: 'fLaC' at offset 0
                if (header[0] == 0x66 && header[1] == 0x4C && header[2] == 0x61 && header[3] == 0x43)
                {
                    return ".flac";
                }
                // ID3v2 container (MP3)
                if (header[0] == 0x49 && header[1] == 0x44 && header[2] == 0x33)
                {
                    return ".mp3";
                }
                // MPEG Audio Frame Sync: 11 bits set (0xFFE0)
                if (header[0] == 0xFF && (header[1] & 0xE0) == 0xE0)
                {
                    return ".mp3";
                }
                // AAC ADTS Header
                if (header[0] == 0xFF && (header[1] == 0xF1 || header[1] == 0xF9))
                {
                    return ".aac";
                }
            }
        }
        catch { }

        string codec = reportedCodec?.ToLowerInvariant() ?? "";
        if (codec.Contains("flac-mp4")) return ".mp4";
        if (string.Equals(codec, "flac", StringComparison.OrdinalIgnoreCase)) return ".flac";
        if (codec.Contains("aac")) return ".aac";
        return ".mp3";
    }

    private bool MatchesPreferredQuality(AudioCacheEntry entry, AudioQualityPreference? preferredQuality = null)
    {
        var pref = preferredQuality ?? _settingsService.PreferredQuality;
        return pref switch
        {
            AudioQualityPreference.Lossless => entry.Codec.Contains("flac", StringComparison.OrdinalIgnoreCase),
            AudioQualityPreference.AacPreferred => entry.Codec.Contains("aac", StringComparison.OrdinalIgnoreCase),
            AudioQualityPreference.Mp3Preferred => entry.Codec.Contains("mp3", StringComparison.OrdinalIgnoreCase),
            _ => true
        };
    }

    public bool TryGetCachedTrack(string trackId, out string? filePath, out StreamAudioQuality? quality, bool updateAccessTime = true, AudioQualityPreference? preferredQuality = null)
    {
        filePath = null;
        quality = null;

        if (string.IsNullOrWhiteSpace(trackId) || !_settingsService.AudioCacheEnabled)
        {
            return false;
        }

        string cleanId = trackId.Split(':')[0];
        lock (_lock)
        {
            if (_metadata.Entries.TryGetValue(trackId, out var entry) ||
                _metadata.Entries.TryGetValue(cleanId, out entry))
            {
                if (!MatchesPreferredQuality(entry, preferredQuality))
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
                        _saveDebounceTimer.Stop();
                        _saveDebounceTimer.Start();
                    }

                    filePath = fullPath;
                    quality = new StreamAudioQuality
                    {
                        Codec = entry.Codec,
                        BitrateInKbps = entry.BitrateInKbps,
                        IsCached = true
                    };
                    return true;
                }

                // If file disappeared, prune entry
                _metadata.Entries.Remove(trackId);
                _metadata.Entries.Remove(cleanId);
                _cachedIds.TryRemove(trackId, out _);
                _cachedIds.TryRemove(cleanId, out _);
                _isDirty = true;
                if (!_isDisposed)
                {
                    _saveDebounceTimer.Stop();
                    _saveDebounceTimer.Start();
                }
            }
        }

        return false;
    }

    public bool IsTrackCached(string trackId)
    {
        if (string.IsNullOrWhiteSpace(trackId) || !_settingsService.AudioCacheEnabled)
        {
            return false;
        }

        return _cachedIds.ContainsKey(trackId) || _cachedIds.ContainsKey(trackId.Split(':')[0]);
    }

    public void EnqueueDownload(string trackId, string streamUrl, StreamAudioQuality? quality)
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

        lock (_lock)
        {
            if (_metadata.Entries.TryGetValue(trackId, out var existing) && MatchesPreferredQuality(existing))
            {
                // Allow upgrade: if incoming is FLAC but cached is lossy, allow re-download
                bool isIncomingFlac = quality != null && quality.Codec.Contains("flac", StringComparison.OrdinalIgnoreCase);
                bool isExistingFlac = existing.Codec.Contains("flac", StringComparison.OrdinalIgnoreCase);

                if (!isIncomingFlac || isExistingFlac)
                {
                    return;
                }
            }
        }

        if (_activeDownloads.ContainsKey(trackId))
        {
            return;
        }

        _ = CacheTrackAsync(trackId, streamUrl, quality);
    }

    public async Task<string?> CacheTrackAsync(
        string trackId,
        string streamUrl,
        StreamAudioQuality? quality,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(trackId) ||
            string.IsNullOrWhiteSpace(streamUrl) ||
            !_settingsService.AudioCacheEnabled)
        {
            return null;
        }

        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (!_activeDownloads.TryAdd(trackId, cts))
        {
            cts.Dispose();
            return null; // Already being downloaded
        }

        string baseDirAtStart;
        string audioDirAtStart;
        lock (_lock)
        {
            baseDirAtStart = _cacheBaseDir;
            audioDirAtStart = _audioDir;
        }

        string sanitizedId = SanitizeFileName(trackId);
        string codec = string.IsNullOrWhiteSpace(quality?.Codec) ? "mp3" : quality.Codec.ToLowerInvariant();
        int bitrate = quality?.BitrateInKbps ?? 320;

        string tempFileName = $"temp_{sanitizedId}_{Guid.NewGuid():N}.part";
        string tempFullPath = Path.Combine(audioDirAtStart, tempFileName);

        try
        {
            await _downloadSemaphore.WaitAsync(cts.Token).ConfigureAwait(false);
            try
            {
                using var response = await _httpClient.GetAsync(streamUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return null;
                }

                long? expectedContentLength = response.Content.Headers.ContentLength;

                await using (var remoteStream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false))
                await using (var fileStream = new FileStream(tempFullPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    await remoteStream.CopyToAsync(fileStream, 81920, cts.Token).ConfigureAwait(false);
                    await fileStream.FlushAsync(cts.Token).ConfigureAwait(false);
                }

                var fileInfo = new FileInfo(tempFullPath);
                if (fileInfo.Length < 1024 || (expectedContentLength.HasValue && expectedContentLength.Value > 0 && fileInfo.Length != expectedContentLength.Value))
                {
                    try { File.Delete(tempFullPath); } catch { }
                    return null;
                }

                // Detect actual container format from file bytes
                string detectedExt = DetectAudioContainerExtension(tempFullPath, codec);
                string targetFileName = $"{sanitizedId}_{codec}_{bitrate}{detectedExt}";
                string targetRelativePath = Path.Combine("Audio", targetFileName);
                string targetFullPath = Path.Combine(baseDirAtStart, targetRelativePath);

                var entry = new AudioCacheEntry
                {
                    TrackId = trackId,
                    RelativePath = targetRelativePath,
                    FileSizeBytes = fileInfo.Length,
                    Codec = codec,
                    BitrateInKbps = bitrate,
                    CachedAtUtc = DateTime.UtcNow,
                    LastAccessedUtc = DateTime.UtcNow
                };

                lock (_lock)
                {
                    if (_isDisposed ||
                        cts.Token.IsCancellationRequested ||
                        !string.Equals(_cacheBaseDir, baseDirAtStart, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(tempFullPath); } catch { }
                        return null;
                    }

                    if (_metadata.Entries.TryGetValue(trackId, out var previousEntry) &&
                        !string.Equals(previousEntry.RelativePath, targetRelativePath, StringComparison.OrdinalIgnoreCase))
                    {
                        string oldFullPath = Path.Combine(_cacheBaseDir, previousEntry.RelativePath);
                        if (File.Exists(oldFullPath))
                        {
                            try { File.Delete(oldFullPath); } catch { }
                        }
                    }

                    if (File.Exists(targetFullPath))
                    {
                        try { File.Delete(targetFullPath); } catch { }
                    }
                    File.Move(tempFullPath, targetFullPath);

                    _metadata.Entries[trackId] = entry;
                    _cachedIds.TryAdd(trackId, 0);
                    EnforceCacheLimitLocked();
                    SaveIndexLocked();
                }

                NotifyCacheUpdated();
                return targetFullPath;
            }
            finally
            {
                _downloadSemaphore.Release();
            }
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(tempFullPath)) File.Delete(tempFullPath); } catch { }
            return null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AudioCache] Download failed for track {trackId}: {ex.Message}");
            try { if (File.Exists(tempFullPath)) File.Delete(tempFullPath); } catch { }
            return null;
        }
        finally
        {
            _activeDownloads.TryRemove(trackId, out _);
            cts.Dispose();
        }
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
                            try { File.Delete(file); } catch { }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[AudioCache] Error clearing audio files: {ex.Message}");
                }

                _metadata.Entries.Clear();
                _cachedIds.Clear();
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

    private bool EnforceCacheLimitLocked()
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
        var sortedEntries = _metadata.Entries.Values
            .OrderBy(e => e.LastAccessedUtc)
            .ToList();

        var evictedKeys = new List<string>();

        foreach (var entry in sortedEntries)
        {
            string fullPath = Path.Combine(_cacheBaseDir, entry.RelativePath);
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
                evictedKeys.Add(entry.TrackId);
                totalBytes -= entry.FileSizeBytes;
            }

            if (totalBytes <= targetBytes)
            {
                break;
            }
        }

        foreach (var key in evictedKeys)
        {
            _metadata.Entries.Remove(key);
            _cachedIds.TryRemove(key, out _);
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
