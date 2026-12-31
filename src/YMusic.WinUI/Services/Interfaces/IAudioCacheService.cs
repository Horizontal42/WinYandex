#nullable enable

using YMusic.WinUI.Models;

namespace YMusic.WinUI.Services.Interfaces;

public interface IAudioCacheService : IDisposable
{
    /// <summary>
    /// Checks if a track is available in local disk cache for the currently selected quality preference
    /// and returns its local file path and quality.
    /// If updateAccessTime is true, updates the track's LastAccessed timestamp for LRU ordering.
    /// </summary>
    bool TryGetCachedTrack(string trackId, out string? filePath, out StreamAudioQuality? quality, bool updateAccessTime = true);

    /// <summary>
    /// Checks if a track is available in local disk cache for the specified quality preference.
    /// </summary>
    bool TryGetCachedTrack(string trackId, AudioQualityPreference preference, out string? filePath, out StreamAudioQuality? quality, bool updateAccessTime = true);

    /// <summary>
    /// Checks whether a track is currently cached on disk for the active quality preference.
    /// </summary>
    bool IsTrackCached(string trackId);

    /// <summary>
    /// Enqueues background downloading of a track into disk cache using the active quality preference.
    /// If the track is already cached or currently downloading, does nothing.
    /// </summary>
    void EnqueueDownload(string trackId, string streamUrl, StreamAudioQuality? quality);

    /// <summary>
    /// Enqueues background downloading of a track into disk cache for a specific quality preference.
    /// </summary>
    void EnqueueDownload(string trackId, string streamUrl, StreamAudioQuality? quality, AudioQualityPreference preference);

    /// <summary>
    /// Asynchronously downloads (and decrypts if needed) and caches a track into local disk cache.
    /// </summary>
    Task<string?> CacheTrackAsync(string trackId, string streamUrl, StreamAudioQuality? quality, CancellationToken cancellationToken = default);

    /// <summary>
    /// Asynchronously downloads (and decrypts if needed) and caches a track for a specific quality preference.
    /// </summary>
    Task<string?> CacheTrackAsync(string trackId, string streamUrl, StreamAudioQuality? quality, AudioQualityPreference preference, CancellationToken cancellationToken = default);

    /// <summary>
    /// Downloads and AES-128-CTR decrypts an <c>encraw</c> stream into the local audio cache
    /// (or a managed temporary file if disk caching is disabled) without holding any audio output locks.
    /// Returns the local decrypted file path, or <c>null</c> if download or decryption fails.
    /// </summary>
    Task<string?> PrepareEncryptedStreamAsync(
        string trackId,
        string streamUrl,
        StreamAudioQuality quality,
        AudioQualityPreference preference,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes a specific cached quality entry for a track (e.g. if decoding fails).
    /// </summary>
    void RemoveCachedTrack(string trackId, AudioQualityPreference preference);

    /// <summary>
    /// Clears all cached audio files and resets the cache index.
    /// </summary>
    Task ClearCacheAsync();

    /// <summary>
    /// Gets total bytes occupied by cached audio tracks.
    /// </summary>
    long GetTotalCacheSizeBytes();

    /// <summary>
    /// Gets total number of cached tracks.
    /// </summary>
    int GetCachedTrackCount();

    /// <summary>
    /// Enforces the LRU cache limit based on configured CacheSizeLimitMb.
    /// </summary>
    void EnforceCacheLimit();

    /// <summary>
    /// Gets the base directory currently used for the audio cache.
    /// </summary>
    string CacheDirectory { get; }

    /// <summary>
    /// Gets the directory where audio files are saved.
    /// </summary>
    string AudioDirectory { get; }

    /// <summary>
    /// Changes the cache location on disk (e.g. to another drive), optionally moving existing files.
    /// </summary>
    Task<bool> ChangeCacheLocationAsync(string? newLocation, bool moveExistingFiles = true);

    /// <summary>
    /// Fired whenever the cache changes (track cached, evicted, quality changed, or cache cleared).
    /// </summary>
    event EventHandler? CacheUpdated;
}
