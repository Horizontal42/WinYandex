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

    [JsonRequired, JsonPropertyName("entries")]
    public Dictionary<string, AudioCacheEntry> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class AudioCacheService : IAudioCacheService
{
    private const int MaxTempDecryptedFiles = 4;
    private const string IndexName = "audio_cache_index.json";
    private const string CacheFolder = "WinYandex.Cache";

    private readonly ISettingsService _settingsService;
    private string _cacheBaseDir;
    private readonly string _defaultDir = GetDefaultCacheDir();
    private readonly Task _initialization;
    private string _audioDir => Path.Combine(_cacheBaseDir, "Audio");
    private string _tempDecryptedDir => Path.Combine(_cacheBaseDir, "TempDecrypted");
    private string _indexFilePath => Path.Combine(_cacheBaseDir, IndexName);
    private DateTime? _indexStamp;
    private bool _indexLoaded;
    private int _generation;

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

    private string ResolveCacheDir(string? configuredDir, bool restoring = false)
    {
        if (string.IsNullOrWhiteSpace(configuredDir)) return _defaultDir;
        if (!Path.IsPathFullyQualified(configuredDir)) throw new ArgumentException("Expected an absolute cache path.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredDir));
        if (string.Equals(root, _defaultDir, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileName(root), CacheFolder, StringComparison.OrdinalIgnoreCase) ||
            (restoring && File.Exists(Path.Combine(root, IndexName))))
            return root;
        return Path.Combine(root, CacheFolder);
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

        try { _cacheBaseDir = ResolveCacheDir(_settingsService.AudioCacheLocation, restoring: true); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            _cacheBaseDir = _defaultDir;
        }

        _saveDebounceTimer = new System.Timers.Timer(2000) { AutoReset = false };
        _saveDebounceTimer.Elapsed += (_, _) => FlushIndexIfDirty();
        _settingsService.SettingChanged += OnSettingChanged;
        _initialization = Task.Run(() =>
        {
            LoadIndexAndSelfHeal();
            NotifyCacheUpdated();
        });
    }

    private static void EnsureCacheFolder(string root)
    {
        var audio = Path.Combine(root, "Audio");
        RequirePlainPath(audio);
        RequirePlainPath(Path.Combine(root, "TempDecrypted"));
        Directory.CreateDirectory(audio);
    }

    public async Task<bool> ChangeCacheLocationAsync(string? newLocation, bool moveExistingFiles = true)
    {
        await _initialization.ConfigureAwait(false);
        var target = ResolveCacheDir(newLocation);
        try { await Task.Run(() => ChangeLocation(target, moveExistingFiles)).ConfigureAwait(false); }
        finally { NotifyCacheUpdated(); }
        return true;
    }

    private void ChangeLocation(string target, bool moveExistingFiles)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (string.Equals(target, _cacheBaseDir, StringComparison.OrdinalIgnoreCase)) return;
            EnsureCacheFolder(target);
            var destination = ReadIndex(target, out var stamp);
            var source = _cacheBaseDir;
            var sourceIndex = _indexFilePath;
            if (_isDirty && !SaveIndexLocked())
                throw new IOException($"Could not save {sourceIndex}");
            var sourceStamp = _indexStamp;
            var previous = _metadata;
            var move = moveExistingFiles && previous.Entries.Count != 0;
            if (move)
            {
                if (!_indexLoaded || IndexStamp(sourceIndex) != sourceStamp)
                    throw new IOException($"Source cache index changed: {sourceIndex}");
                stamp = CopyCache(source, target, previous, destination, stamp);
            }

            // Commit the new index and location before removing anything from the old cache.
            string oldSetting = _settingsService.AudioCacheLocation;
            _settingsService.AudioCacheLocation = string.Equals(target, _defaultDir, StringComparison.OrdinalIgnoreCase)
                ? string.Empty : target;
            if (!_settingsService.TryFlush())
            {
                _settingsService.AudioCacheLocation = oldSetting;
                throw new IOException("Could not save cache location. Original files retained.");
            }

            CancelDownloads();
            _saveDebounceTimer.Stop();
            _cacheBaseDir = target;
            _metadata = destination;
            _indexStamp = stamp;
            _indexLoaded = true;
            _isDirty = false;
            RebuildCachedKeysLocked();

            if (move)
            {
                if (IndexStamp(sourceIndex) != sourceStamp)
                    throw new IOException($"Cache copied. Source index changed: {sourceIndex}");
                foreach (var (key, entry) in previous.Entries.ToArray())
                {
                    if (ExistingAudio(target, entry) != null && RemoveAudio(source, entry))
                        previous.Entries.Remove(key);
                }
                WriteIndex(sourceIndex, previous, sourceStamp);
                if (previous.Entries.Count != 0)
                    throw new IOException("Cache copied. Could not remove: " +
                        string.Join(", ", previous.Entries.Values.Select(e => e.RelativePath)));
            }
        }
    }

    private static bool SameContent(Stream source, Stream destination) =>
        source.Length == destination.Length && System.Security.Cryptography.SHA256.HashData(source)
            .AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(destination));

    private static DateTime CopyCache(string source, string target, AudioCacheMetadata previous,
        AudioCacheMetadata destination, DateTime? stamp)
    {
        var files = new List<(string Source, string Target)>();
        var conflicts = new List<string>();
        foreach (var (key, entry) in previous.Entries)
        {
            var from = ExistingAudio(source, entry);
            var to = AudioPath(target, entry);
            if (from != null && to != null && destination.Entries.TryGetValue(key, out var existing) &&
                ExistingAudio(target, existing) == to)
            {
                // A previous migration may have copied the data before settings could be saved.
                using var input = File.OpenRead(from);
                using var output = File.OpenRead(to);
                if (SameContent(input, output)) continue;
            }
            if (from == null || to == null || File.Exists(to) || Directory.Exists(to) ||
                !destination.Entries.TryAdd(key, entry))
                conflicts.Add(entry.RelativePath);
            else
                files.Add((from, to));
        }
        if (conflicts.Count > 0)
            throw new IOException("Missing or conflicting cache files: " + string.Join(", ", conflicts));

        var created = new List<string>();
        try
        {
            foreach (var (from, to) in files)
            {
                using var input = File.OpenRead(from);
                using var output = new FileStream(to, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                created.Add(to);
                input.CopyTo(output);
                output.Flush(flushToDisk: true);
                output.Position = input.Position = 0;
                if (!SameContent(input, output))
                    throw new IOException($"Cache copy verification failed: {to}");
            }
            return WriteIndex(Path.Combine(target, IndexName), destination, stamp);
        }
        catch
        {
            foreach (var path in created) TryDeleteFile(path);
            throw;
        }
    }

    private void CancelDownloads()
    {
        _generation++;
        foreach (var kvp in _activeDownloads)
        {
            try { kvp.Value.Cancel(); } catch (ObjectDisposedException) { }
        }
        _activeDownloads.Clear();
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

    // Never use a path from the index directly. Reconstruct the one filename the
    // writer could have produced, including the pre-quality-key (v1) layout.
    private static string? AudioPath(string root, AudioCacheEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.TrackId) || string.IsNullOrWhiteSpace(entry.Codec) ||
            string.IsNullOrWhiteSpace(entry.RelativePath) || entry.QualityKey is not ("aac" or "mp3" or "hq" or "lq" or "lossless"))
            return null;

        var ext = Path.GetExtension(entry.RelativePath).ToLowerInvariant();
        if (ext is not (".mp3" or ".flac" or ".aac" or ".m4a" or ".mp4")) return null;

        string id = SanitizeFileName(entry.TrackId);
        string suffix = $"{SanitizeFileName(entry.Codec)}_{entry.BitrateInKbps}{ext}";
        string relative = entry.RelativePath.Replace('\\', '/');
        if (!string.Equals(relative, $"Audio/{id}_{entry.QualityKey}_{suffix}", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(relative, $"Audio/{id}_{suffix}", StringComparison.OrdinalIgnoreCase))
            return null;

        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!string.Equals(Path.GetDirectoryName(full), Path.Combine(root, "Audio"), StringComparison.OrdinalIgnoreCase))
            return null;
        RequirePlainPath(full);
        return full;
    }

    private static void RequirePlainPath(string path)
    {
        // A lexical prefix check alone doesn't protect against junctions or file symlinks.
        for (string? part = Path.GetFullPath(path); part != null; part = Path.GetDirectoryName(part))
        {
            try
            {
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"Cache path contains a link: {part}");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static string? ExistingAudio(string root, AudioCacheEntry entry)
    {
        string? path = AudioPath(root, entry);
        if (path == null) return null;
        var file = new FileInfo(path);
        return file.Exists && file.Length > 0 && file.Length == entry.FileSizeBytes ? path : null;
    }

    private string? TryFindAudio(AudioCacheEntry entry)
    {
        try { return ExistingAudio(_cacheBaseDir, entry); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static bool RemoveAudio(string root, AudioCacheEntry entry)
    {
        try
        {
            var path = AudioPath(root, entry);
            if (path == null) return false;
            if (!File.Exists(path)) return true;
            if (new FileInfo(path).Length != entry.FileSizeBytes) return false;
            File.Delete(path);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AudioCache] Could not remove {entry.RelativePath}: {ex.Message}");
            return false;
        }
    }

    private static DateTime? IndexStamp(string path)
    {
        RequirePlainPath(path);
        return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
    }

    private static AudioCacheMetadata ReadIndex(string root, out DateTime? stamp)
    {
        var index = Path.Combine(root, IndexName);
        stamp = IndexStamp(index);
        var result = new AudioCacheMetadata();
        if (stamp == null) return result;

        using var stream = File.OpenRead(index);
        var loaded = JsonSerializer.Deserialize<AudioCacheMetadata>(stream, JsonOptions);
        if (loaded?.Entries == null || loaded.Version is not (1 or 2))
            throw new InvalidDataException($"Unsupported cache index: {index}");

        foreach (var (key, entry) in loaded.Entries)
        {
            if (entry == null) continue;
            var parts = key.Split('|', 2);
            if (string.IsNullOrWhiteSpace(entry.TrackId)) entry.TrackId = parts[0];
            if (string.IsNullOrWhiteSpace(entry.Codec)) continue;
            if (string.IsNullOrWhiteSpace(entry.QualityKey))
                entry.QualityKey = parts.Length == 2 ? parts[1] : InferQualityKeyFromEntry(entry);
            entry.QualityKey = entry.QualityKey.ToLowerInvariant();
            if (loaded.Version == 1 && entry.FileSizeBytes == 0 &&
                AudioPath(root, entry) is string legacyPath && File.Exists(legacyPath))
                entry.FileSizeBytes = new FileInfo(legacyPath).Length;

            // Stale, malformed and unresolvable rows never authorize a deletion.
            if (ExistingAudio(root, entry) == null) continue;
            result.Entries.Add(MakeCacheKey(entry.TrackId, entry.QualityKey), entry);
        }
        return result;
    }

    private void LoadIndexAndSelfHeal()
    {
        lock (_lock)
        {
            if (_isDisposed) return;
            try
            {
                EnsureCacheFolder(_cacheBaseDir);
                _metadata = ReadIndex(_cacheBaseDir, out _indexStamp);
                _indexLoaded = true;
                CleanupTemporaryFiles(_audioDir, 0, audioParts: true);
                CleanupTemporaryFiles(_tempDecryptedDir, 0);
                if (EnforceCacheLimitLocked()) SaveIndexLocked();
                RebuildCachedKeysLocked();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AudioCache] Could not open cache: {ex.Message}");
            }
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

        if (TryFindAudio(entry) is string fullPath)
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
                if (TryFindAudio(existing) != null)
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
            _activeDownloads.TryRemove(KeyValuePair.Create(cacheKey, cts));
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
                if (!RemoveAudio(_cacheBaseDir, entry)) return;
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
        int generation;
        await _initialization.ConfigureAwait(false);
        lock (_lock)
        {
            if (!_indexLoaded || _isDisposed) return null;
            generation = _generation;
            baseDirAtStart = _cacheBaseDir;
            audioDirAtStart = _audioDir;

            if (_metadata.Entries.TryGetValue(cacheKey, out var existingEntry))
            {
                if (TryFindAudio(existingEntry) is string existingFullPath)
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
            RequirePlainPath(audioDirAtStart);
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
                if (_isDisposed || generation != _generation ||
                    cancellationToken.IsCancellationRequested ||
                    !string.Equals(_cacheBaseDir, baseDirAtStart, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteFile(tempFullPath);
                    return null;
                }

                if (AudioPath(_cacheBaseDir, entry) == null)
                    throw new IOException("Invalid cache file name.");
                if (_metadata.Entries.TryGetValue(cacheKey, out var previousEntry) &&
                    TryFindAudio(previousEntry) is string concurrent)
                {
                    TryDeleteFile(tempFullPath);
                    return concurrent;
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
        int generation;
        await _initialization.ConfigureAwait(false);
        lock (_lock)
        {
            if (_isDisposed) return null;
            generation = _generation;
            tempDir = _tempDecryptedDir;
        }

        string sanitizedId = SanitizeFileName(trackId);
        string tempPartPath = Path.Combine(tempDir, $"part_{sanitizedId}_{Guid.NewGuid():N}.part");

        try
        {
            RequirePlainPath(tempDir);
            Directory.CreateDirectory(tempDir);
            var (ok, ext, _) = await DownloadAndOptionallyDecryptAsync(streamUrl, quality, tempPartPath, cancellationToken)
                .ConfigureAwait(false);
            if (!ok || string.IsNullOrEmpty(ext))
            {
                TryDeleteFile(tempPartPath);
                return null;
            }

            string finalPath = Path.Combine(tempDir, $"dec_{sanitizedId}_{Guid.NewGuid():N}{ext}");
            lock (_lock)
            {
                if (_isDisposed || generation != _generation || cancellationToken.IsCancellationRequested)
                {
                    TryDeleteFile(tempPartPath);
                    return null;
                }
                RequirePlainPath(tempDir);
                File.Move(tempPartPath, finalPath);
                CleanupTemporaryFiles(tempDir, MaxTempDecryptedFiles);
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
        RequirePlainPath(tempFullPath);

        await using (var remoteStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
        await using (var fileStream = new FileStream(tempFullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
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

    private static bool IsTemporaryFile(FileInfo file, bool audioParts)
    {
        if ((file.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        string stem = Path.GetFileNameWithoutExtension(file.Name);
        int split = stem.LastIndexOf('_');
        if (split <= 0 || !Guid.TryParseExact(stem[(split + 1)..], "N", out _)) return false;
        if (audioParts)
            return stem.StartsWith("temp_", StringComparison.Ordinal) && file.Extension == ".part" &&
                stem[..split].Split('_')[^1] is "aac" or "mp3" or "hq" or "lq" or "lossless";
        return (stem.StartsWith("part_", StringComparison.Ordinal) && file.Extension == ".part") ||
               (stem.StartsWith("dec_", StringComparison.Ordinal) &&
                file.Extension is ".mp3" or ".flac" or ".aac" or ".m4a" or ".mp4");
    }

    private static bool CleanupTemporaryFiles(string dir, int keepCount, bool audioParts = false)
    {
        try
        {
            RequirePlainPath(dir);
            if (!Directory.Exists(dir)) return true;
            bool ok = true;
            var files = new DirectoryInfo(dir).EnumerateFiles(audioParts ? "temp_*.part" : "*")
                .Where(f => IsTemporaryFile(f, audioParts))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Skip(keepCount);
            foreach (var file in files)
                ok &= TryDeleteFile(file.FullName);
            return ok;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AudioCache] Could not clean temporary files: {ex.Message}");
            return false;
        }
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            RequirePlainPath(path);
            File.Delete(path);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AudioCache] Could not remove {path}: {ex.Message}");
            return false;
        }
    }

    public async Task ClearCacheAsync()
    {
        await _initialization.ConfigureAwait(false);
        var failures = new List<string>();
        await Task.Run(() =>
        {
            lock (_lock)
            {
                if (!_indexLoaded || IndexStamp(_indexFilePath) != _indexStamp)
                    throw new IOException($"Could not verify the cache index: {_indexFilePath}");
                CancelDownloads();
                _saveDebounceTimer.Stop();
                foreach (var (key, entry) in _metadata.Entries.ToArray())
                {
                    if (RemoveAudio(_cacheBaseDir, entry))
                        _metadata.Entries.Remove(key);
                    else
                        failures.Add(entry.RelativePath);
                }
                RebuildCachedKeysLocked();
                if (!CleanupTemporaryFiles(_tempDecryptedDir, 0)) failures.Add("TempDecrypted");
                if (!CleanupTemporaryFiles(_audioDir, 0, audioParts: true)) failures.Add("Audio");
                if (!SaveIndexLocked()) failures.Add(IndexName);
            }
        }).ConfigureAwait(false);
        NotifyCacheUpdated();
        if (failures.Count != 0)
            throw new IOException(string.Join(", ", failures));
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
            if (RemoveAudio(_cacheBaseDir, kvp.Value))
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

    private static DateTime WriteIndex(string path, AudioCacheMetadata metadata, DateTime? expected)
    {
        if (IndexStamp(path) != expected)
            throw new IOException($"Cache index changed: {path}");

        string tmpFile = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            using (var stream = new FileStream(tmpFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(stream, metadata, JsonOptions);
                stream.Flush(flushToDisk: true);
            }
            var stamp = File.GetLastWriteTimeUtc(tmpFile);
            if (IndexStamp(path) != expected)
                throw new IOException($"Cache index changed: {path}");
            File.Move(tmpFile, path, overwrite: expected.HasValue);
            return stamp;
        }
        catch
        {
            if (created) TryDeleteFile(tmpFile);
            throw;
        }
    }

    private bool SaveIndexLocked()
    {
        if (!_indexLoaded) return false;
        try
        {
            _indexStamp = WriteIndex(_indexFilePath, _metadata, _indexStamp);
            _isDirty = false;
            return true;
        }
        catch (Exception ex)
        {
            _isDirty = true;
            Debug.WriteLine($"[AudioCache] Error saving index: {ex.Message}");
            return false;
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
            if (_indexLoaded) CleanupTemporaryFiles(_tempDecryptedDir, 0);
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
