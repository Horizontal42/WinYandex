#nullable enable

using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI.Services.Implementations;

public sealed partial class YandexMusicService : IYandexMusicService, IDisposable
{
    private const string ApiBaseUrl = "https://api.music.yandex.net/";
    private const string UserAgentHeader = "YandexMusicDesktopAppWindows/5.29.1";
    private const string ClientHeader = "YandexMusicDesktopAppWindows/5.29.1";
    private const int MaxCacheEntries = 200;
    private const int MaxAlbumCacheEntries = 80;
    private const int MaxPlaylistCacheEntries = 40;
    private const int MaxUpcomingAlbumCacheEntries = 100;

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private static readonly HttpClient _externalDownloadClient = new(YandexBypassProxy.CreateHandler(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5)))
    {
        Timeout = TimeSpan.FromSeconds(15)
    };
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly ICredentialStorageService? _credentialStorage;
    private readonly HashSet<string> _likedTrackIds = new();
    private readonly SemaphoreSlim _trackLikesGate = new(1, 1);
    private readonly HashSet<string> _dislikedTrackIds = new();
    private readonly HashSet<long> _likedAlbumIds = new();
    private readonly HashSet<long> _presavedAlbumIds = new();
    private readonly HashSet<string> _likedPlaylistKeys = new();
    private readonly HashSet<long> _likedArtistIds = new();
    private bool _likedTracksLoaded;
    private bool _dislikedTracksLoaded;
    private bool _likedAlbumsLoaded;
    private bool _likedPlaylistsLoaded;
    private bool _likedArtistsLoaded;
    private readonly ConcurrentDictionary<string, List<LyricLine>> _lyricsCache = new();
    private readonly ConcurrentDictionary<long, (Album Album, DateTime CachedAt)> _albumWithTracksCache = new();
    private readonly ConcurrentDictionary<string, (Playlist Playlist, DateTime CachedAt)> _playlistWithTracksCache = new();
    private readonly ConcurrentDictionary<long, Album> _knownUpcomingAlbums = new();
    private readonly ConcurrentDictionary<string, (string Url, StreamAudioQuality Quality, DateTime Expiry)> _streamInfoCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HttpClient _lrclibHttpClient = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromSeconds(2.5),
        DefaultRequestHeaders =
        {
            { "User-Agent", "WinYandex/1.0 (https://github.com/winyandex)" }
        }
    };
    private static readonly HttpClient _geniusHttpClient = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromSeconds(3.5),
        DefaultRequestHeaders =
        {
            { "User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36" }
        }
    };
    private string? _cachedUserId;
    private int _authGeneration;
    private readonly object _sessionLock = new();
    private CancellationTokenSource _session = new();
    private string? _token;

    public event EventHandler<CancellationToken>? UnauthorizedResponseReceived;
    public event EventHandler? RegionRestrictionDetected;
    public event EventHandler<(string TrackId, bool IsLiked)>? TrackLikeChanged;
    public event EventHandler<(string TrackId, bool IsDisliked)>? TrackDislikeChanged;
    public event EventHandler<(long AlbumId, bool IsLiked)>? AlbumLikeChanged;
    public event EventHandler<(long OwnerUid, int Kind, bool IsLiked)>? PlaylistLikeChanged;
    public event EventHandler<(long ArtistId, bool IsLiked)>? ArtistLikeChanged;
    public event EventHandler? LikedTracksLoaded;
    public event EventHandler? DislikedTracksLoaded;

    public string? CurrentToken { get { lock (_sessionLock) return _token; } }
    public CancellationToken SessionToken { get { lock (_sessionLock) return _session.Token; } }

    public YandexMusicService(ICredentialStorageService? credentialStorage = null, HttpClient? httpClient = null)
    {
        _credentialStorage = credentialStorage;
        _ownsHttpClient = httpClient == null;
        _httpClient = httpClient ?? new HttpClient(YandexBypassProxy.CreateHandler(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(15)));
        _httpClient.Timeout = TimeSpan.FromSeconds(25);
        _httpClient.BaseAddress = new Uri(ApiBaseUrl);
        _httpClient.DefaultRequestHeaders.Authorization = null;
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgentHeader);
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString
        };

        if (_credentialStorage != null)
        {
            string? storedToken = _credentialStorage.GetToken();
            if (!string.IsNullOrWhiteSpace(storedToken))
            {
                SetOAuthToken(storedToken);
            }
        }
    }

    public void SetOAuthToken(string token)
    {
        string? next = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        CancellationTokenSource previous;
        Task cancellation;
        lock (_sessionLock)
        {
            if (_token == next && next != null) return;
            previous = _session;
            // CancelAsync marks the token now and runs callbacks outside the lock.
            cancellation = previous.CancelAsync();
            _session = new CancellationTokenSource();
            _token = next;
            Interlocked.Increment(ref _authGeneration);
            _cachedUserId = null;
            _likedTracksLoaded = false;
            _dislikedTracksLoaded = false;
            _likedAlbumsLoaded = false;
            _likedPlaylistsLoaded = false;
            _likedArtistsLoaded = false;

            _albumWithTracksCache.Clear();
            _playlistWithTracksCache.Clear();
            _lyricsCache.Clear();
            _geniusSectionsCache.Clear();
            _streamInfoCache.Clear();
            _knownUpcomingAlbums.Clear();

            lock (_likedTrackIds) { _likedTrackIds.Clear(); }
            lock (_dislikedTrackIds) { _dislikedTrackIds.Clear(); }
            lock (_likedAlbumIds) { _likedAlbumIds.Clear(); }
            lock (_presavedAlbumIds) { _presavedAlbumIds.Clear(); }
            lock (_likedPlaylistKeys) { _likedPlaylistKeys.Clear(); }
            lock (_likedArtistIds) { _likedArtistIds.Clear(); }
        }

        _ = DisposePreviousSessionAsync(previous, cancellation);
    }

    private static async Task DisposePreviousSessionAsync(CancellationTokenSource previous, Task cancellation)
    {
        try { await cancellation.ConfigureAwait(false); }
        catch (Exception ex) { Debug.WriteLine($"Session cancellation failed: {ex.GetType().Name}"); }
        finally { previous.Dispose(); }
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
        _session.Cancel();
        _session.Dispose();
        _trackLikesGate.Dispose();
    }

    private static void TrimCacheIfNeeded<TKey, TValue>(ConcurrentDictionary<TKey, TValue> cache, int maxEntries = MaxCacheEntries) where TKey : notnull
    {
        if (cache.Count > maxEntries)
        {
            int toRemove = cache.Count - Math.Max(1, maxEntries / 2);
            foreach (var key in cache.Keys)
            {
                if (toRemove-- <= 0) break;
                cache.TryRemove(key, out _);
            }
        }
    }

    public async Task<UserProfile?> GetAccountStatusAsync(CancellationToken cancellationToken = default)
    {
        var (profile, _) = await GetAccountStatusDetailedAsync(cancellationToken).ConfigureAwait(false);
        return profile;
    }

    public async Task<(UserProfile? Profile, string? Error)> GetAccountStatusDetailedAsync(CancellationToken cancellationToken = default)
    {
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, SessionToken);
        cancellationToken = scope.Token;
        string? token = CurrentToken;
        using var response = await SendRequestAsync(HttpMethod.Get, "account/status", null, cancellationToken).ConfigureAwait(false);
        if (response == null)
        {
            return (null, "No response from server.");
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (!response.IsSuccessStatusCode)
        {
            return (null, $"HTTP {(int)response.StatusCode}");
        }

        try
        {
            var apiResult = JsonSerializer.Deserialize<YandexApiResponse<AccountStatusResult>>(json, _jsonOptions);
            if (apiResult?.Result == null)
            {
                return (null, "Missing account status in response.");
            }

            var profile = UserProfile.FromAccountStatus(apiResult.Result);

            if (!string.IsNullOrWhiteSpace(token))
            {
                try
                {
                    using var infoReq = new HttpRequestMessage(HttpMethod.Get, "https://login.yandex.ru/info?format=json");
                    infoReq.Headers.Authorization = new AuthenticationHeaderValue("OAuth", token);
                    using var infoRes = await _httpClient.SendAsync(infoReq, cancellationToken).ConfigureAwait(false);
                    if (infoRes.IsSuccessStatusCode)
                    {
                        var infoJson = await infoRes.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                        using var infoDoc = JsonDocument.Parse(infoJson);
                        if (infoDoc.RootElement.TryGetProperty("default_avatar_id", out var avatarElem))
                        {
                            string? avatarId = avatarElem.GetString();
                            if (!string.IsNullOrWhiteSpace(avatarId))
                            {
                                profile.AvatarUrl = $"https://avatars.yandex.net/get-yapic/{avatarId}/islands-200";
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[YandexMusicService] Failed to load custom avatar from login.yandex.ru: {ex.Message}");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            return (profile, null);
        }
        catch (JsonException)
        {
            return (null, "Invalid account response.");
        }
    }

    public Task<IReadOnlyList<string>> GetLikedTrackIdsAsync(string userId, CancellationToken cancellationToken = default)
        => GetTrackPreferencesAsync(userId, disliked: false, cancellationToken);

    public Task<IReadOnlyList<string>> GetDislikedTrackIdsAsync(string userId, CancellationToken cancellationToken = default)
        => GetTrackPreferencesAsync(userId, disliked: true, cancellationToken);

    // Both endpoints return either result.library.tracks, result.tracks or a result array.
    // Never cache a malformed payload as a successfully loaded empty library.
    private static bool TryReadTrackIds(JsonElement root, out List<string> ids)
    {
        ids = new();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("result", out var tracks))
            return false;
        if (tracks.ValueKind == JsonValueKind.Object && tracks.TryGetProperty("library", out var library))
            tracks = library;
        if (tracks.ValueKind == JsonValueKind.Object && tracks.TryGetProperty("tracks", out var nested))
            tracks = nested;
        if (tracks.ValueKind != JsonValueKind.Array) return false;

        foreach (var item in tracks.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var id))
                return false;
            string? value = id.ValueKind switch
            {
                JsonValueKind.String => id.GetString(),
                JsonValueKind.Number => id.GetRawText(),
                _ => null
            };
            if (string.IsNullOrWhiteSpace(value)) return false;
            ids.Add(value);
        }
        return true;
    }

    private async Task<IReadOnlyList<string>> GetTrackPreferencesAsync(string userId, bool disliked,
        CancellationToken cancellationToken, bool onlyIfMissing = false)
    {
        var session = SessionToken;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(session, cancellationToken);
        await _trackLikesGate.WaitAsync(operation.Token).ConfigureAwait(false);
        try
        {
            session.ThrowIfCancellationRequested();
            if (onlyIfMissing && (disliked ? _dislikedTracksLoaded : _likedTracksLoaded))
                return Array.Empty<string>();

            var ids = await LoadTrackPreferencesAsync(userId, disliked, session, operation.Token).ConfigureAwait(false);
            if (ids == null && !onlyIfMissing)
                throw new HttpRequestException("Failed to load the track library.");
            return ids ?? Array.Empty<string>();
        }
        finally
        {
            _trackLikesGate.Release();
        }
    }

    // A null result means the server state is unknown. An empty list is a valid response.
    private async Task<IReadOnlyList<string>?> LoadTrackPreferencesAsync(string userId, bool disliked, CancellationToken session, CancellationToken ct)
    {
        try
        {
            string collection = disliked ? "dislikes" : "likes";
            using var response = await SendRequestAsync(HttpMethod.Get, $"users/{userId}/{collection}/tracks", null, ct).ConfigureAwait(false);
            if (response == null || !response.IsSuccessStatusCode) return null;
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (!TryReadTrackIds(document.RootElement, out var ids)) return null;

            var target = disliked ? _dislikedTrackIds : _likedTrackIds;
            lock (_sessionLock)
            lock (target)
            {
                session.ThrowIfCancellationRequested();
                ct.ThrowIfCancellationRequested();
                target.Clear();
                foreach (var id in ids) target.Add(id.Split(':')[0]);
                if (disliked) _dislikedTracksLoaded = true;
                else _likedTracksLoaded = true;
            }
            if (disliked) DislikedTracksLoaded?.Invoke(this, EventArgs.Empty);
            else LikedTracksLoaded?.Invoke(this, EventArgs.Empty);
            return ids;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException ||
                                   ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            Debug.WriteLine($"[LoadTrackPreferences] {ex.Message}");
            return null;
        }
    }

    public async Task<IReadOnlyList<Track>> GetLikedTracksAsync(CancellationToken cancellationToken = default)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(SessionToken, cancellationToken);
        cancellationToken = operation.Token;
        string? userId = await GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(userId)) return Array.Empty<Track>();
        var ids = await GetLikedTrackIdsAsync(userId, cancellationToken).ConfigureAwait(false);
        if (ids == null || ids.Count == 0) return Array.Empty<Track>();
        return await GetTracksAsync(ids, cancellationToken).ConfigureAwait(false);
    }

    public bool IsTrackLiked(string trackId)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return false;
        string cleanId = trackId.Split(':')[0];
        lock (_likedTrackIds)
        {
            return _likedTrackIds.Contains(cleanId);
        }
    }

    public Task<bool> LikeTrackAsync(string trackId, CancellationToken cancellationToken = default)
        => SetTrackLikedAsync(trackId, true, cancellationToken);

    public Task<bool> UnlikeTrackAsync(string trackId, CancellationToken cancellationToken = default)
        => SetTrackLikedAsync(trackId, false, cancellationToken);

    private async Task<bool> SetTrackLikedAsync(string trackId, bool isLiked, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return false;
        var session = SessionToken;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(session, cancellationToken);
        await _trackLikesGate.WaitAsync(operation.Token).ConfigureAwait(false);
        try
        {
            var userId = await GetCurrentUserIdAsync(operation.Token).ConfigureAwait(false);
            return !string.IsNullOrWhiteSpace(userId) &&
                await SetTrackLikedCoreAsync(userId, trackId, isLiked, session, operation.Token).ConfigureAwait(false);
        }
        finally
        {
            _trackLikesGate.Release();
        }
    }

    private async Task<bool> SetTrackLikedCoreAsync(string userId, string trackId, bool isLiked, CancellationToken session, CancellationToken cancellationToken)
    {
        try
        {
            session.ThrowIfCancellationRequested();
            string action = isLiked ? "add-multiple" : "remove";
            using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["track-ids"] = trackId });
            using var response = await SendRequestAsync(HttpMethod.Post, $"users/{userId}/likes/tracks/{action}", content, cancellationToken).ConfigureAwait(false);
            if (response == null || !response.IsSuccessStatusCode) return false;

            string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("result", out var result) ||
                result.ValueKind != JsonValueKind.Object ||
                !result.TryGetProperty("revision", out var revision) ||
                revision.ValueKind != JsonValueKind.Number)
            {
                return false;
            }

            string cleanId = trackId.Split(':')[0];
            lock (_sessionLock)
            lock (_likedTrackIds)
            {
                session.ThrowIfCancellationRequested();
                cancellationToken.ThrowIfCancellationRequested();
                if (isLiked)
                {
                    _likedTrackIds.Add(cleanId);
                }
                else
                {
                    _likedTrackIds.Remove(cleanId);
                }
            }

            TrackLikeChanged?.Invoke(this, (trackId, isLiked));
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException ||
                                   ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            System.Diagnostics.Debug.WriteLine($"[SetTrackLiked] {ex.Message}");
            return false;
        }
    }

    public Task EnsureLikedTracksLoadedAsync(CancellationToken cancellationToken = default) =>
        EnsureTrackPreferencesAsync(disliked: false, cancellationToken);

    public Task EnsureDislikedTracksLoadedAsync(CancellationToken cancellationToken = default) =>
        EnsureTrackPreferencesAsync(disliked: true, cancellationToken);

    private async Task EnsureTrackPreferencesAsync(bool disliked, CancellationToken cancellationToken)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(SessionToken, cancellationToken);
        if (disliked ? _dislikedTracksLoaded : _likedTracksLoaded) return;
        var userId = await GetCurrentUserIdAsync(operation.Token).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(userId))
            await GetTrackPreferencesAsync(userId, disliked, operation.Token, onlyIfMissing: true).ConfigureAwait(false);
    }

    public bool IsTrackDisliked(string trackId)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return false;
        lock (_dislikedTrackIds) return _dislikedTrackIds.Contains(trackId.Split(':')[0]);
    }

    public Task<bool> DislikeTrackAsync(string trackId, CancellationToken cancellationToken = default)
        => SetTrackDislikedAsync(trackId, true, cancellationToken);

    public Task<bool> UndislikeTrackAsync(string trackId, CancellationToken cancellationToken = default)
        => SetTrackDislikedAsync(trackId, false, cancellationToken);

    private async Task<bool> SetTrackDislikedAsync(string trackId, bool disliked, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return false;
        var session = SessionToken;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(session, cancellationToken);
        var ct = operation.Token;
        await _trackLikesGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string? userId = await GetCurrentUserIdAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(userId)) return false;
            string cleanId = trackId.Split(':')[0];
            bool removeLike = disliked && IsTrackLiked(cleanId);
            if (removeLike && !await SetTrackLikedCoreAsync(userId, trackId, false, session, ct).ConfigureAwait(false))
                return false;

            try
            {
                session.ThrowIfCancellationRequested();
                string action = disliked ? "add-multiple" : "remove";
                using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["track-ids"] = cleanId });
                using var response = await SendRequestAsync(HttpMethod.Post, $"users/{userId}/dislikes/tracks/{action}", content, ct).ConfigureAwait(false);
                if (response?.IsSuccessStatusCode == true)
                {
                    lock (_sessionLock)
                    lock (_dislikedTrackIds)
                    {
                        session.ThrowIfCancellationRequested();
                        ct.ThrowIfCancellationRequested();
                        if (disliked) _dislikedTrackIds.Add(cleanId);
                        else _dislikedTrackIds.Remove(cleanId);
                    }
                    TrackDislikeChanged?.Invoke(this, (trackId, disliked));
                    return true;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
            {
                Debug.WriteLine($"[SetTrackDisliked] {ex.Message}");
            }

            // A timeout may follow a committed write. Reconcile before compensating.
            // Ignore caller cancellation during recovery, but never cross account boundaries.
            if (removeLike && !session.IsCancellationRequested)
            {
                var current = await LoadTrackPreferencesAsync(userId, true, session, session).ConfigureAwait(false);
                if (current != null && IsTrackDisliked(cleanId)) return true;
                if (!await SetTrackLikedCoreAsync(userId, trackId, true, session, session).ConfigureAwait(false))
                {
                    lock (_sessionLock)
                    lock (_likedTrackIds)
                    {
                        session.ThrowIfCancellationRequested();
                        _likedTracksLoaded = false;
                    }
                    await LoadTrackPreferencesAsync(userId, false, session, session).ConfigureAwait(false);
                }
            }
            ct.ThrowIfCancellationRequested();
            return false;
        }
        finally
        {
            _trackLikesGate.Release();
        }
    }

    private async Task<string?> GetCurrentUserIdAsync(CancellationToken cancellationToken = default)
    {
        CancellationToken session;
        lock (_sessionLock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_cachedUserId != null) return _cachedUserId;
            session = _session.Token;
            var stored = _credentialStorage?.GetUserId();
            if (!string.IsNullOrWhiteSpace(stored)) return _cachedUserId = stored;
            if (_token == null) return null;
        }
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(session, cancellationToken);
        var profile = await GetAccountStatusAsync(scope.Token).ConfigureAwait(false);
        if (profile == null || string.IsNullOrWhiteSpace(profile.UserId)) return null;
        lock (_sessionLock)
        {
            scope.Token.ThrowIfCancellationRequested();
            if (session != _session.Token) return null;
            _credentialStorage?.SaveUserId(profile.UserId);
            return _cachedUserId = profile.UserId;
        }
    }

    public async Task<IReadOnlyList<Track>> GetTracksAsync(IEnumerable<string> trackIds, CancellationToken cancellationToken = default)
    {
        var idList = trackIds.ToList();
        if (idList.Count == 0)
        {
            return Array.Empty<Track>();
        }

        const int batchSize = 100;
        const int maxParallel = 4;

        var batches = new List<(int Index, List<string> Ids)>();
        for (int i = 0; i < idList.Count; i += batchSize)
        {
            batches.Add((batches.Count, idList.Skip(i).Take(batchSize).ToList()));
        }

        if (batches.Count == 1)
        {
            return await FetchTrackBatchAsync(batches[0].Ids, cancellationToken).ConfigureAwait(false);
        }

        using var gate = new SemaphoreSlim(maxParallel, maxParallel);
        var tasks = batches.Select(async b =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var tracks = await FetchTrackBatchAsync(b.Ids, cancellationToken).ConfigureAwait(false);
                return (b.Index, Tracks: tracks);
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var allTracks = new List<Track>(idList.Count);
        foreach (var (_, tracks) in results.OrderBy(r => r.Index))
        {
            allTracks.AddRange(tracks);
        }

        return allTracks;
    }

    private async Task<List<Track>> FetchTrackBatchAsync(List<string> batch, CancellationToken cancellationToken)
    {
        try
        {
            var formValues = new List<KeyValuePair<string, string>>(batch.Count);
            foreach (var id in batch)
            {
                formValues.Add(new KeyValuePair<string, string>("track-ids", id));
            }

            using var content = new FormUrlEncodedContent(formValues);
            using var response = await SendRequestAsync(HttpMethod.Post, "tracks", content, cancellationToken).ConfigureAwait(false);
            if (response == null || !response.IsSuccessStatusCode)
            {
                return new List<Track>();
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var apiResult = JsonSerializer.Deserialize<YandexApiResponse<List<Track>>>(json, _jsonOptions);
            return apiResult?.Result ?? new List<Track>();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[FetchTrackBatch Error] {ex.Message}");
            return new List<Track>();
        }
    }

    public async Task<IReadOnlyList<Playlist>> GetUserPlaylistsAsync(string userId, CancellationToken cancellationToken = default)
    {
        var allPlaylists = new List<Playlist>();

        // 1. User's created playlists
        try
        {
            using var response = await SendRequestAsync(HttpMethod.Get, $"users/{userId}/playlists/list", null, cancellationToken).ConfigureAwait(false);
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var apiResult = JsonSerializer.Deserialize<YandexApiResponse<List<Playlist>>>(json, _jsonOptions);
                if (apiResult?.Result != null)
                {
                    allPlaylists.AddRange(apiResult.Result);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[GetUserPlaylists warning] {ex.Message}");
        }

        // 2. User's liked / saved playlists
        try
        {
            using var likedResponse = await SendRequestAsync(HttpMethod.Get, $"users/{userId}/likes/playlists", null, cancellationToken).ConfigureAwait(false);
            if (likedResponse != null && likedResponse.IsSuccessStatusCode)
            {
                var json = await likedResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("result", out var resEl) && resEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in resEl.EnumerateArray())
                    {
                        JsonElement target = item;
                        if (item.TryGetProperty("playlist", out var plEl))
                        {
                            target = plEl;
                        }

                        var pl = JsonSerializer.Deserialize<Playlist>(target.GetRawText(), _jsonOptions);
                        if (pl != null)
                        {
                            pl.IsLiked = true;
                            lock (_likedPlaylistKeys)
                            {
                                _likedPlaylistKeys.Add(pl.PlaylistKey);
                            }

                            var existing = allPlaylists.FirstOrDefault(e => e.Kind == pl.Kind && e.Uid == pl.Uid);
                            if (existing != null)
                            {
                                existing.IsLiked = true;
                            }
                            else
                            {
                                allPlaylists.Add(pl);
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[GetLikedPlaylists warning] {ex.Message}");
        }

        foreach (var playlist in allPlaylists)
        {
            playlist.IsLiked = IsPlaylistLiked(playlist.Uid, playlist.Kind);
        }

        return allPlaylists;
    }

    public async Task<Playlist?> CreatePlaylistAsync(
        string title,
        string? description = null,
        bool isPublic = true,
        CancellationToken cancellationToken = default)
    {
        int generation = Volatile.Read(ref _authGeneration);
        var userId = await GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false);
        if (generation != Volatile.Read(ref _authGeneration) || string.IsNullOrWhiteSpace(userId))
        {
            return null;
        }

        try
        {
            var pairs = new List<KeyValuePair<string, string>>
            {
                new("title", title),
                new("visibility", isPublic ? "public" : "private")
            };
            if (!string.IsNullOrWhiteSpace(description))
            {
                pairs.Add(new("description", description));
            }

            using var content = new FormUrlEncodedContent(pairs);

            using var response = await SendRequestAsync(
                HttpMethod.Post,
                $"users/{userId}/playlists/create",
                content,
                cancellationToken).ConfigureAwait(false);

            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var apiResult = JsonSerializer.Deserialize<YandexApiResponse<Playlist>>(json, _jsonOptions);
                return generation == Volatile.Read(ref _authGeneration) ? apiResult?.Result : null;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CreatePlaylistAsync error] {ex.Message}");
        }

        return null;
    }

    private void InvalidatePlaylistCache(long ownerUid, int kind)
    {
        _playlistWithTracksCache.TryRemove($"{ownerUid}:{kind}", out _);
        _playlistWithTracksCache.TryRemove($"{ownerUid}_{kind}", out _);
    }

    public async Task<bool> DeletePlaylistAsync(
        long ownerUid,
        int kind,
        CancellationToken cancellationToken = default)
    {
        if (ownerUid <= 0)
        {
            var myUserId = await GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false);
            if (long.TryParse(myUserId, out var parsed))
            {
                ownerUid = parsed;
            }
        }

        try
        {
            using var response = await SendRequestAsync(
                HttpMethod.Post,
                $"users/{ownerUid}/playlists/{kind}/delete",
                null,
                cancellationToken).ConfigureAwait(false);

            if (response != null && response.IsSuccessStatusCode)
            {
                InvalidatePlaylistCache(ownerUid, kind);
                lock (_likedPlaylistKeys) { _likedPlaylistKeys.Remove($"{ownerUid}:{kind}"); }
                return true;
            }
            return false;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[DeletePlaylistAsync error] {ex.Message}");
            return false;
        }
    }

    public async Task<bool> RenamePlaylistAsync(
        long ownerUid,
        int kind,
        string newTitle,
        string? newDescription = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var nameContent = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("value", newTitle)
            });

            using var nameResponse = await SendRequestAsync(
                HttpMethod.Post,
                $"users/{ownerUid}/playlists/{kind}/name",
                nameContent,
                cancellationToken).ConfigureAwait(false);

            bool ok = nameResponse != null && nameResponse.IsSuccessStatusCode;

            if (newDescription != null)
            {
                var descContent = new FormUrlEncodedContent(new[]
                {
                    new KeyValuePair<string, string>("value", newDescription)
                });

                using var descResponse = await SendRequestAsync(
                    HttpMethod.Post,
                    $"users/{ownerUid}/playlists/{kind}/description",
                    descContent,
                    cancellationToken).ConfigureAwait(false);

                ok &= descResponse != null && descResponse.IsSuccessStatusCode;
            }

            InvalidatePlaylistCache(ownerUid, kind);
            return ok;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[RenamePlaylistAsync error] {ex.Message}");
            return false;
        }
    }

    public async Task<bool> RemoveTrackFromPlaylistAsync(
        long ownerUid,
        int kind,
        int trackIndex,
        string expectedTrackId,
        int expectedRevision,
        CancellationToken cancellationToken = default)
    {
        if (ownerUid <= 0 || kind <= 0 || trackIndex < 0 || expectedRevision <= 0) return false;
        int generation = Volatile.Read(ref _authGeneration);

        try
        {
            InvalidatePlaylistCache(ownerUid, kind);
            var pl = await GetPlaylistWithTracksAsync(ownerUid, kind, cancellationToken).ConfigureAwait(false);
            if (generation != Volatile.Read(ref _authGeneration) || pl == null ||
                !LibraryRules.MatchesPosition(expectedRevision, pl.Revision, trackIndex,
                    expectedTrackId, pl.Tracks.Select(t => t.Id).ToArray())) return false;

            var diffJson = JsonSerializer.Serialize(new[]
            {
                new { op = "delete", from = trackIndex, to = trackIndex + 1 }
            });
            using var content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("diff", diffJson),
                new KeyValuePair<string, string>("revision", expectedRevision.ToString())
            });

            if (generation != Volatile.Read(ref _authGeneration)) return false;
            using var response = await SendRequestAsync(
                HttpMethod.Post,
                $"users/{ownerUid}/playlists/{kind}/change-relative",
                content,
                cancellationToken).ConfigureAwait(false);

            if (response?.IsSuccessStatusCode != true) return false;
            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var apiResult = JsonSerializer.Deserialize<YandexApiResponse<Playlist>>(json, _jsonOptions);
            return generation == Volatile.Read(ref _authGeneration) && apiResult?.Result?.Revision > expectedRevision;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[RemoveTrackFromPlaylistAsync error] {ex.Message}");
            return false;
        }
        finally
        {
            InvalidatePlaylistCache(ownerUid, kind);
        }
    }

    public async Task<bool> AddTracksToPlaylistAsync(
        long ownerUid,
        int kind,
        IEnumerable<(string TrackId, string? AlbumId)> tracks,
        CancellationToken cancellationToken = default)
    {
        int generation = Volatile.Read(ref _authGeneration);
        if (ownerUid <= 0)
        {
            var myUserId = await GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false);
            if (long.TryParse(myUserId, out var parsed))
            {
                ownerUid = parsed;
            }
        }

        var trackList = tracks.ToList();
        if (trackList.Count == 0) return true;
        if (generation != Volatile.Read(ref _authGeneration)) return false;

        InvalidatePlaylistCache(ownerUid, kind);
        var pl = await GetPlaylistWithTracksAsync(ownerUid, kind, cancellationToken).ConfigureAwait(false);
        if (pl == null || pl.Revision <= 0) return false;
        int currentRevision = pl.Revision;
        int insertOffset = 0;
        foreach (var chunk in trackList.Chunk(50))
        {
            try
            {
                var trackItems = chunk.Select(t => t.AlbumId != null
                    ? (object)new { id = t.TrackId, albumId = t.AlbumId }
                    : new { id = t.TrackId }).ToArray();

                var diffJson = JsonSerializer.Serialize(new[]
                {
                    new { op = "insert", at = insertOffset, tracks = trackItems }
                });
                using var content = new FormUrlEncodedContent(new[]
                {
                    new KeyValuePair<string, string>("diff", diffJson),
                    new KeyValuePair<string, string>("revision", currentRevision.ToString())
                });

                if (generation != Volatile.Read(ref _authGeneration)) return false;
                using var response = await SendRequestAsync(
                    HttpMethod.Post,
                    $"users/{ownerUid}/playlists/{kind}/change-relative",
                    content,
                    cancellationToken).ConfigureAwait(false);

                if (response?.IsSuccessStatusCode != true) return false;
                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var apiResult = JsonSerializer.Deserialize<YandexApiResponse<Playlist>>(json, _jsonOptions);
                if (apiResult?.Result == null || apiResult.Result.Revision <= currentRevision)
                    return false;
                currentRevision = apiResult.Result.Revision;
                insertOffset += chunk.Length;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AddTracksToPlaylistAsync error] {ex.Message}");
                return false;
            }
            finally
            {
                InvalidatePlaylistCache(ownerUid, kind);
            }
        }

        return generation == Volatile.Read(ref _authGeneration);
    }

    public async Task<bool> AddTrackToPlaylistAsync(
        long ownerUid,
        int kind,
        string trackId,
        string? albumId = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            InvalidatePlaylistCache(ownerUid, kind);
            var pl = await GetPlaylistWithTracksAsync(ownerUid, kind, cancellationToken).ConfigureAwait(false);
            if (pl == null || pl.Revision <= 0) return false;
            int rev = pl.Revision;

            object[] trackItems = albumId != null
                ? new object[] { new { id = trackId, albumId } }
                : new object[] { new { id = trackId } };

            var diffJson = JsonSerializer.Serialize(new[]
            {
                new { op = "insert", at = 0, tracks = trackItems }
            });

            var content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("diff", diffJson),
                new KeyValuePair<string, string>("revision", rev.ToString())
            });

            using var response = await SendRequestAsync(
                HttpMethod.Post,
                $"users/{ownerUid}/playlists/{kind}/change-relative",
                content,
                cancellationToken).ConfigureAwait(false);

            if (response != null && response.IsSuccessStatusCode)
            {
                // The old rows must retain the revision they were fetched with.
                InvalidatePlaylistCache(ownerUid, kind);
                return true;
            }
            return false;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AddTrackToPlaylist Error] {ex.Message}");
            return false;
        }
    }

    public async Task<IReadOnlyList<Album>> GetAlbumsAsync(IEnumerable<long> albumIds, CancellationToken cancellationToken = default)
    {
        var idList = albumIds.Distinct().ToList();
        if (idList.Count == 0) return Array.Empty<Album>();

        var result = new List<Album>();
        const int chunkSize = 50;

        for (int i = 0; i < idList.Count; i += chunkSize)
        {
            var chunk = idList.Skip(i).Take(chunkSize);
            string idsStr = string.Join(",", chunk);
            var content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("album-ids", idsStr)
            });

            try
            {
                using var response = await SendRequestAsync(HttpMethod.Post, "albums", content, cancellationToken).ConfigureAwait(false);
                if (response != null && response.IsSuccessStatusCode)
                {
                    var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    var apiResult = JsonSerializer.Deserialize<YandexApiResponse<List<Album>>>(json, _jsonOptions);
                    if (apiResult?.Result != null)
                    {
                        result.AddRange(apiResult.Result);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[GetAlbums Warning] {ex.Message}");
            }
        }

        return result;
    }

    public async Task<Album?> GetAlbumAsync(long albumId, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await SendRequestAsync(HttpMethod.Get, $"albums/{albumId}", null, cancellationToken).ConfigureAwait(false);
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var apiResult = JsonSerializer.Deserialize<YandexApiResponse<Album>>(json, _jsonOptions);
                if (apiResult?.Result != null && !apiResult.Result.IsNotFound && !string.IsNullOrWhiteSpace(apiResult.Result.Title))
                {
                    apiResult.Result.IsLiked = IsAlbumLiked(apiResult.Result.Id) || IsAlbumPresaved(apiResult.Result.Id);
                    return apiResult.Result;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[GetAlbum Warning] {ex.Message}");
        }

        var albums = await GetAlbumsAsync(new[] { albumId }, cancellationToken).ConfigureAwait(false);
        var valid = albums.FirstOrDefault(a => !a.IsNotFound && !string.IsNullOrWhiteSpace(a.Title));
        return valid;
    }

    public bool IsAlbumPresaved(long albumId)
    {
        lock (_presavedAlbumIds)
        {
            return _presavedAlbumIds.Contains(albumId);
        }
    }

    public IReadOnlyCollection<Album> GetKnownUpcomingAlbums() => _knownUpcomingAlbums.Values.ToList();

    public async Task<bool> AddAlbumPresaveAsync(long albumId, CancellationToken cancellationToken = default)
    {
        lock (_presavedAlbumIds)
        {
            _presavedAlbumIds.Add(albumId);
        }
        lock (_likedAlbumIds)
        {
            _likedAlbumIds.Add(albumId);
        }
        AlbumLikeChanged?.Invoke(this, (albumId, true));

        bool success = false;
        try
        {
            string? userId = await GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(userId))
            {
                var formValues = new List<KeyValuePair<string, string>>
                {
                    new("album_id", albumId.ToString()),
                    new("likeAfterRelease", "true")
                };
                using var content = new FormUrlEncodedContent(formValues);
                using var response = await SendRequestAsync(HttpMethod.Post, $"users/{userId}/presaves/add", content, cancellationToken).ConfigureAwait(false);
                if (response != null && response.IsSuccessStatusCode)
                {
                    success = true;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AddAlbumPresave Warning] {ex.Message}");
        }

        if (!success)
        {
            lock (_presavedAlbumIds) { _presavedAlbumIds.Remove(albumId); }
            lock (_likedAlbumIds) { _likedAlbumIds.Remove(albumId); }
            AlbumLikeChanged?.Invoke(this, (albumId, false));
            return false;
        }

        return true;
    }

    public async Task<bool> RemoveAlbumPresaveAsync(long albumId, CancellationToken cancellationToken = default)
    {
        lock (_presavedAlbumIds)
        {
            _presavedAlbumIds.Remove(albumId);
        }
        lock (_likedAlbumIds)
        {
            _likedAlbumIds.Remove(albumId);
        }
        AlbumLikeChanged?.Invoke(this, (albumId, false));

        bool success = false;
        try
        {
            string? userId = await GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(userId))
            {
                var formValues = new List<KeyValuePair<string, string>>
                {
                    new("album_id", albumId.ToString())
                };
                using var content = new FormUrlEncodedContent(formValues);
                using var response = await SendRequestAsync(HttpMethod.Post, $"users/{userId}/presaves/remove", content, cancellationToken).ConfigureAwait(false);
                if (response != null && response.IsSuccessStatusCode)
                {
                    success = true;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[RemoveAlbumPresave Warning] {ex.Message}");
        }

        if (!success)
        {
            lock (_presavedAlbumIds) { _presavedAlbumIds.Add(albumId); }
            lock (_likedAlbumIds) { _likedAlbumIds.Add(albumId); }
            AlbumLikeChanged?.Invoke(this, (albumId, true));
            return false;
        }

        return true;
    }

    public async Task<PresavesResult?> GetPresavesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            string? userId = await GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(userId)) return null;

            using var response = await SendRequestAsync(HttpMethod.Get, $"users/{userId}/presaves?include_released=true&include_upcoming=true", null, cancellationToken).ConfigureAwait(false);
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var apiResult = JsonSerializer.Deserialize<YandexApiResponse<PresavesResult>>(json, _jsonOptions);
                var res = apiResult?.Result;
                if (res != null)
                {
                    lock (_presavedAlbumIds)
                    {
                        _presavedAlbumIds.Clear();
                        if (res.UpcomingAlbums != null)
                        {
                            foreach (var alb in res.UpcomingAlbums)
                            {
                                alb.IsPreorder = true;
                                alb.IsLiked = true;
                                _presavedAlbumIds.Add(alb.Id);
                                TrimCacheIfNeeded(_knownUpcomingAlbums, MaxUpcomingAlbumCacheEntries);
                                _knownUpcomingAlbums[alb.Id] = alb;
                            }
                        }
                    }
                    return res;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[GetPresaves Warning] {ex.Message}");
        }
        return null;
    }

    public async Task<IReadOnlyList<Album>> GetLikedAlbumsAsync(string userId, CancellationToken cancellationToken = default)
    {
        var albumIds = new List<long>();
        var presavedAlbums = new List<Album>();

        // 1. Load user's pre-saved upcoming albums
        try
        {
            var presaves = await GetPresavesAsync(cancellationToken).ConfigureAwait(false);
            if (presaves?.UpcomingAlbums != null)
            {
                foreach (var ua in presaves.UpcomingAlbums)
                {
                    ua.IsPreorder = true;
                    ua.IsLiked = true;
                    presavedAlbums.Add(ua);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[GetLikedAlbums Presaves Warning] {ex.Message}");
        }

        // 2. Load standard released liked albums
        try
        {
            using var response = await SendRequestAsync(HttpMethod.Get, $"users/{userId}/likes/albums", null, cancellationToken).ConfigureAwait(false);
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("result", out var resEl) && resEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in resEl.EnumerateArray())
                    {
                        if (item.TryGetProperty("album", out var albEl) && albEl.TryGetProperty("id", out var subId) && subId.TryGetInt64(out long sid))
                        {
                            albumIds.Add(sid);
                        }
                        else if (item.TryGetProperty("id", out var idEl) && idEl.TryGetInt64(out long id))
                        {
                            albumIds.Add(id);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[GetLikedAlbums warning] {ex.Message}");
        }

        lock (_likedAlbumIds)
        {
            _likedAlbumIds.Clear();
            foreach (var pa in presavedAlbums)
            {
                _likedAlbumIds.Add(pa.Id);
            }
            foreach (var id in albumIds)
            {
                _likedAlbumIds.Add(id);
            }
        }

        var result = new List<Album>();

        // Pre-saved upcoming albums are shown at the very top of Liked Albums
        foreach (var pa in presavedAlbums)
        {
            result.Add(pa);
        }

        if (albumIds.Count > 0)
        {
            var fullAlbums = await GetAlbumsAsync(albumIds.Distinct(), cancellationToken).ConfigureAwait(false);
            var albumDict = fullAlbums.GroupBy(a => a.Id).ToDictionary(g => g.Key, g => g.First());

            foreach (var id in albumIds)
            {
                if (albumDict.TryGetValue(id, out var album))
                {
                    if (result.All(x => x.Id != album.Id))
                    {
                        album.IsLiked = true;
                        result.Add(album);
                    }
                }
            }
        }

        return result;
    }

    public bool IsAlbumLiked(long albumId)
    {
        lock (_likedAlbumIds)
        {
            if (_likedAlbumIds.Contains(albumId)) return true;
        }
        lock (_presavedAlbumIds)
        {
            return _presavedAlbumIds.Contains(albumId);
        }
    }

    public async Task<bool> LikeAlbumAsync(long albumId, CancellationToken cancellationToken = default)
    {
        lock (_likedAlbumIds)
        {
            _likedAlbumIds.Add(albumId);
        }
        AlbumLikeChanged?.Invoke(this, (albumId, true));

        try
        {
            string? userId = await GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(userId))
            {
                lock (_likedAlbumIds) { _likedAlbumIds.Remove(albumId); }
                AlbumLikeChanged?.Invoke(this, (albumId, false));
                return false;
            }

            var formValues = new List<KeyValuePair<string, string>>
            {
                new("album-id", albumId.ToString()),
                new("album-ids", albumId.ToString())
            };
            using var content = new FormUrlEncodedContent(formValues);
            using var response = await SendRequestAsync(HttpMethod.Post, $"users/{userId}/likes/albums/add-multiple", content, cancellationToken).ConfigureAwait(false);

            if (response != null && response.IsSuccessStatusCode)
            {
                return true;
            }

            using var fallbackContent = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("album-id", albumId.ToString()) });
            using var fallbackResponse = await SendRequestAsync(HttpMethod.Post, $"users/{userId}/likes/albums/add", fallbackContent, cancellationToken).ConfigureAwait(false);
            if (fallbackResponse != null && fallbackResponse.IsSuccessStatusCode)
            {
                return true;
            }

            lock (_likedAlbumIds) { _likedAlbumIds.Remove(albumId); }
            AlbumLikeChanged?.Invoke(this, (albumId, false));
            return false;
        }
        catch
        {
            lock (_likedAlbumIds) { _likedAlbumIds.Remove(albumId); }
            AlbumLikeChanged?.Invoke(this, (albumId, false));
            throw;
        }
    }

    public async Task<bool> UnlikeAlbumAsync(long albumId, CancellationToken cancellationToken = default)
    {
        lock (_likedAlbumIds)
        {
            _likedAlbumIds.Remove(albumId);
        }
        AlbumLikeChanged?.Invoke(this, (albumId, false));

        try
        {
            string? userId = await GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(userId))
            {
                lock (_likedAlbumIds) { _likedAlbumIds.Add(albumId); }
                AlbumLikeChanged?.Invoke(this, (albumId, true));
                return false;
            }

            var formValues = new List<KeyValuePair<string, string>>
            {
                new("album-id", albumId.ToString()),
                new("album-ids", albumId.ToString())
            };
            using var content = new FormUrlEncodedContent(formValues);
            using var response = await SendRequestAsync(HttpMethod.Post, $"users/{userId}/likes/albums/remove", content, cancellationToken).ConfigureAwait(false);

            if (response != null && response.IsSuccessStatusCode)
            {
                return true;
            }

            using var fallbackResponse = await SendRequestAsync(HttpMethod.Post, $"users/{userId}/likes/albums/{albumId}/remove", null, cancellationToken).ConfigureAwait(false);
            if (fallbackResponse != null && fallbackResponse.IsSuccessStatusCode)
            {
                return true;
            }

            lock (_likedAlbumIds) { _likedAlbumIds.Add(albumId); }
            AlbumLikeChanged?.Invoke(this, (albumId, true));
            return false;
        }
        catch
        {
            lock (_likedAlbumIds) { _likedAlbumIds.Add(albumId); }
            AlbumLikeChanged?.Invoke(this, (albumId, true));
            throw;
        }
    }

    public async Task EnsureLikedAlbumsLoadedAsync(CancellationToken cancellationToken = default)
    {
        if (_likedAlbumsLoaded) return;

        string? userId = await GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(userId)) return;

        try
        {
            using var response = await SendRequestAsync(HttpMethod.Get, $"users/{userId}/likes/albums", null, cancellationToken).ConfigureAwait(false);
            if (response != null && response.IsSuccessStatusCode)
            {
                _likedAlbumsLoaded = true;
                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("result", out var resEl) && resEl.ValueKind == JsonValueKind.Array)
                {
                    lock (_likedAlbumIds)
                    {
                        foreach (var item in resEl.EnumerateArray())
                        {
                            if (item.TryGetProperty("album", out var albEl) && albEl.TryGetProperty("id", out var subId) && subId.TryGetInt64(out long sid))
                            {
                                _likedAlbumIds.Add(sid);
                            }
                            else if (item.TryGetProperty("id", out var idEl) && idEl.TryGetInt64(out long id))
                            {
                                _likedAlbumIds.Add(id);
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[EnsureLikedAlbumsLoaded warning] {ex.Message}");
        }

        try
        {
            await GetPresavesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[EnsurePresavesLoaded warning] {ex.Message}");
        }
    }

    public bool IsPlaylistLiked(long ownerUid, int kind)
    {
        lock (_likedPlaylistKeys)
        {
            return _likedPlaylistKeys.Contains($"{ownerUid}:{kind}");
        }
    }

    public async Task EnsureLikedPlaylistsLoadedAsync(CancellationToken cancellationToken = default)
    {
        if (_likedPlaylistsLoaded) return;

        string? userId = await GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(userId)) return;

        try
        {
            using var likedResponse = await SendRequestAsync(HttpMethod.Get, $"users/{userId}/likes/playlists", null, cancellationToken).ConfigureAwait(false);
            if (likedResponse != null && likedResponse.IsSuccessStatusCode)
            {
                _likedPlaylistsLoaded = true;
                var json = await likedResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("result", out var resEl) && resEl.ValueKind == JsonValueKind.Array)
                {
                    lock (_likedPlaylistKeys)
                    {
                        foreach (var item in resEl.EnumerateArray())
                        {
                            long pUid = 0;
                            int pKind = 0;

                            JsonElement target = item;
                            if (item.TryGetProperty("playlist", out var plEl))
                            {
                                target = plEl;
                            }

                            if (target.TryGetProperty("uid", out var uidEl) && uidEl.TryGetInt64(out long uid))
                            {
                                pUid = uid;
                            }
                            else if (target.TryGetProperty("owner", out var ownerEl) && ownerEl.TryGetProperty("uid", out var oUidEl) && oUidEl.TryGetInt64(out long oUid))
                            {
                                pUid = oUid;
                            }

                            if (target.TryGetProperty("kind", out var kindEl) && kindEl.TryGetInt32(out int kind))
                            {
                                pKind = kind;
                            }

                            if (pUid > 0 && pKind > 0)
                            {
                                _likedPlaylistKeys.Add($"{pUid}:{pKind}");
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[EnsureLikedPlaylistsLoaded warning] {ex.Message}");
        }
    }

    public async Task<bool> LikePlaylistAsync(long ownerUid, int kind, CancellationToken cancellationToken = default)
    {
        string key = $"{ownerUid}:{kind}";
        lock (_likedPlaylistKeys)
        {
            _likedPlaylistKeys.Add(key);
        }
        PlaylistLikeChanged?.Invoke(this, (ownerUid, kind, true));

        try
        {
            string? userId = await GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(userId))
            {
                lock (_likedPlaylistKeys) { _likedPlaylistKeys.Remove(key); }
                PlaylistLikeChanged?.Invoke(this, (ownerUid, kind, false));
                return false;
            }

            var formValues = new List<KeyValuePair<string, string>>
            {
                new("playlist-id", key),
                new("playlist-ids", key)
            };
            using var content = new FormUrlEncodedContent(formValues);
            using var response = await SendRequestAsync(HttpMethod.Post, $"users/{userId}/likes/playlists/add-multiple", content, cancellationToken).ConfigureAwait(false);

            if (response != null && response.IsSuccessStatusCode)
            {
                return true;
            }

            using var fallbackContent = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("playlist-id", key) });
            using var fallbackResponse = await SendRequestAsync(HttpMethod.Post, $"users/{userId}/likes/playlists/add", fallbackContent, cancellationToken).ConfigureAwait(false);
            if (fallbackResponse != null && fallbackResponse.IsSuccessStatusCode)
            {
                return true;
            }

            lock (_likedPlaylistKeys) { _likedPlaylistKeys.Remove(key); }
            PlaylistLikeChanged?.Invoke(this, (ownerUid, kind, false));
            return false;
        }
        catch
        {
            lock (_likedPlaylistKeys) { _likedPlaylistKeys.Remove(key); }
            PlaylistLikeChanged?.Invoke(this, (ownerUid, kind, false));
            throw;
        }
    }

    public async Task<bool> UnlikePlaylistAsync(long ownerUid, int kind, CancellationToken cancellationToken = default)
    {
        string key = $"{ownerUid}:{kind}";
        lock (_likedPlaylistKeys)
        {
            _likedPlaylistKeys.Remove(key);
        }
        PlaylistLikeChanged?.Invoke(this, (ownerUid, kind, false));

        try
        {
            string? userId = await GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(userId))
            {
                lock (_likedPlaylistKeys) { _likedPlaylistKeys.Add(key); }
                PlaylistLikeChanged?.Invoke(this, (ownerUid, kind, true));
                return false;
            }

            var formValues = new List<KeyValuePair<string, string>>
            {
                new("playlist-id", key),
                new("playlist-ids", key)
            };
            using var content = new FormUrlEncodedContent(formValues);
            using var response = await SendRequestAsync(HttpMethod.Post, $"users/{userId}/likes/playlists/remove", content, cancellationToken).ConfigureAwait(false);

            if (response != null && response.IsSuccessStatusCode)
            {
                return true;
            }

            using var fallbackResponse = await SendRequestAsync(HttpMethod.Post, $"users/{userId}/likes/playlists/{ownerUid}/{kind}/remove", null, cancellationToken).ConfigureAwait(false);
            if (fallbackResponse != null && fallbackResponse.IsSuccessStatusCode)
            {
                return true;
            }

            lock (_likedPlaylistKeys) { _likedPlaylistKeys.Add(key); }
            PlaylistLikeChanged?.Invoke(this, (ownerUid, kind, true));
            return false;
        }
        catch
        {
            lock (_likedPlaylistKeys) { _likedPlaylistKeys.Add(key); }
            PlaylistLikeChanged?.Invoke(this, (ownerUid, kind, true));
            throw;
        }
    }

    public bool IsArtistLiked(long artistId)
    {
        lock (_likedArtistIds)
        {
            return _likedArtistIds.Contains(artistId);
        }
    }

    public async Task EnsureLikedArtistsLoadedAsync(CancellationToken cancellationToken = default)
    {
        if (_likedArtistsLoaded) return;

        string? userId = await GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(userId)) return;

        try
        {
            using var response = await SendRequestAsync(HttpMethod.Get, $"users/{userId}/likes/artists", null, cancellationToken).ConfigureAwait(false);
            if (response != null && response.IsSuccessStatusCode)
            {
                _likedArtistsLoaded = true;
                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("result", out var resEl) && resEl.ValueKind == JsonValueKind.Array)
                {
                    lock (_likedArtistIds)
                    {
                        foreach (var item in resEl.EnumerateArray())
                        {
                            if (item.TryGetProperty("artist", out var artEl) && artEl.TryGetProperty("id", out var subId) && subId.TryGetInt64(out long sid))
                            {
                                _likedArtistIds.Add(sid);
                            }
                            else if (item.TryGetProperty("id", out var idEl) && idEl.TryGetInt64(out long id))
                            {
                                _likedArtistIds.Add(id);
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[EnsureLikedArtistsLoaded warning] {ex.Message}");
        }
    }

    public async Task<bool> LikeArtistAsync(long artistId, CancellationToken cancellationToken = default)
    {
        lock (_likedArtistIds)
        {
            _likedArtistIds.Add(artistId);
        }
        ArtistLikeChanged?.Invoke(this, (artistId, true));

        try
        {
            string? userId = await GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(userId))
            {
                lock (_likedArtistIds) { _likedArtistIds.Remove(artistId); }
                ArtistLikeChanged?.Invoke(this, (artistId, false));
                return false;
            }

            var formValues = new List<KeyValuePair<string, string>>
            {
                new("artist-id", artistId.ToString())
            };
            using var content = new FormUrlEncodedContent(formValues);
            using var response = await SendRequestAsync(HttpMethod.Post, $"users/{userId}/likes/artists/add", content, cancellationToken).ConfigureAwait(false);

            if (response != null && response.IsSuccessStatusCode)
            {
                return true;
            }

            lock (_likedArtistIds) { _likedArtistIds.Remove(artistId); }
            ArtistLikeChanged?.Invoke(this, (artistId, false));
            return false;
        }
        catch
        {
            lock (_likedArtistIds) { _likedArtistIds.Remove(artistId); }
            ArtistLikeChanged?.Invoke(this, (artistId, false));
            throw;
        }
    }

    public async Task<bool> UnlikeArtistAsync(long artistId, CancellationToken cancellationToken = default)
    {
        lock (_likedArtistIds)
        {
            _likedArtistIds.Remove(artistId);
        }
        ArtistLikeChanged?.Invoke(this, (artistId, false));

        try
        {
            string? userId = await GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(userId))
            {
                lock (_likedArtistIds) { _likedArtistIds.Add(artistId); }
                ArtistLikeChanged?.Invoke(this, (artistId, true));
                return false;
            }

            var formValues = new List<KeyValuePair<string, string>>
            {
                new("artist-id", artistId.ToString())
            };
            using var content = new FormUrlEncodedContent(formValues);
            using var response = await SendRequestAsync(HttpMethod.Post, $"users/{userId}/likes/artists/remove", content, cancellationToken).ConfigureAwait(false);

            if (response != null && response.IsSuccessStatusCode)
            {
                return true;
            }

            lock (_likedArtistIds) { _likedArtistIds.Add(artistId); }
            ArtistLikeChanged?.Invoke(this, (artistId, true));
            return false;
        }
        catch
        {
            lock (_likedArtistIds) { _likedArtistIds.Add(artistId); }
            ArtistLikeChanged?.Invoke(this, (artistId, true));
            throw;
        }
    }

    private AudioQualityPreference _preferredQuality = AudioQualityPreference.AacPreferred;
    public AudioQualityPreference PreferredQuality
    {
        get => _preferredQuality;
        set
        {
            if (_preferredQuality != value)
            {
                _preferredQuality = value;
                _streamInfoCache.Clear();
            }
        }
    }

    public async Task<string?> GetTrackDownloadUrlAsync(string trackId, CancellationToken cancellationToken = default)
    {
        var (url, _) = await GetTrackStreamInfoAsync(trackId, cancellationToken).ConfigureAwait(false);
        return url;
    }

    public Task<(string? Url, StreamAudioQuality? Quality)> GetTrackStreamInfoAsync(string trackId, CancellationToken cancellationToken = default) =>
        GetTrackStreamInfoAsync(trackId, null, cancellationToken);

    public async Task<(string? Url, StreamAudioQuality? Quality)> GetTrackStreamInfoAsync(
        string trackId,
        AudioQualityPreference? overridePreference,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(trackId))
        {
            return (null, null);
        }

        var preference = overridePreference ?? PreferredQuality;
        string cacheKey = $"{preference}:{trackId}";
        if (_streamInfoCache.TryGetValue(cacheKey, out var cached) && cached.Expiry > DateTime.UtcNow)
        {
            return (cached.Url, cached.Quality);
        }

        var primary = await TryFetchStreamFileInfoAsync(trackId, preference, cancellationToken).ConfigureAwait(false);
        if (primary.Stop)
        {
            return (null, null);
        }

        if (primary.Url != null && primary.Quality != null)
        {
            TrimCacheIfNeeded(_streamInfoCache);
            _streamInfoCache[cacheKey] = (primary.Url, primary.Quality, DateTime.UtcNow.AddMinutes(45));
            return (primary.Url, primary.Quality);
        }

        // Lossless requests can be rejected (e.g. 403/unsupported) on tracks or accounts without FLAC.
        // Fall back to HQ file-info before trying legacy download-info.
        if (preference == AudioQualityPreference.Lossless)
        {
            var hqFallback = await TryFetchStreamFileInfoAsync(trackId, AudioQualityPreference.HighestBitrate, cancellationToken).ConfigureAwait(false);
            if (hqFallback.Stop)
            {
                return (null, null);
            }

            if (hqFallback.Url != null && hqFallback.Quality != null)
            {
                TrimCacheIfNeeded(_streamInfoCache);
                _streamInfoCache[$"{AudioQualityPreference.HighestBitrate}:{trackId}"] = (hqFallback.Url, hqFallback.Quality, DateTime.UtcNow.AddMinutes(45));
                return (hqFallback.Url, hqFallback.Quality);
            }
        }

        using var downloadInfoResponse = await SendRequestAsync(HttpMethod.Get, $"tracks/{trackId}/download-info", null, cancellationToken).ConfigureAwait(false);
        if (downloadInfoResponse == null || !downloadInfoResponse.IsSuccessStatusCode)
        {
            if (downloadInfoResponse?.StatusCode == HttpStatusCode.Forbidden)
            {
                RegionRestrictionDetected?.Invoke(this, EventArgs.Empty);
            }
            return (null, null);
        }

        var json = await downloadInfoResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (json.Contains("not-available-for-other-regions", StringComparison.OrdinalIgnoreCase))
        {
            YandexBypassProxy.Instance.ReportProxyFailure();
            RegionRestrictionDetected?.Invoke(this, EventArgs.Empty);
            return (null, null);
        }

        var apiResult = JsonSerializer.Deserialize<YandexApiResponse<List<DownloadInfo>>>(json, _jsonOptions);

        if (apiResult?.Result == null || apiResult.Result.Count == 0)
        {
            return (null, null);
        }

        // Filter out 30-second preview tracks if full tracks exist
        var candidates = apiResult.Result.Where(x => !x.Preview).ToList();
        if (candidates.Count == 0)
        {
            candidates = apiResult.Result;
        }

        DownloadInfo? selectedInfo = null;

        switch (preference)
        {
            case AudioQualityPreference.LowQuality:
                selectedInfo = candidates
                    .OrderBy(x => x.BitrateInKbps > 0 ? x.BitrateInKbps : int.MaxValue)
                    .ThenByDescending(x => string.Equals(x.Codec, "aac", StringComparison.OrdinalIgnoreCase))
                    .FirstOrDefault();
                break;

            case AudioQualityPreference.AacPreferred:
                selectedInfo = candidates
                    .OrderByDescending(x => string.Equals(x.Codec, "aac", StringComparison.OrdinalIgnoreCase) && x.BitrateInKbps >= 192)
                    .ThenByDescending(x => string.Equals(x.Codec, "mp3", StringComparison.OrdinalIgnoreCase) && x.BitrateInKbps == 320)
                    .ThenByDescending(x => string.Equals(x.Codec, "aac", StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(x => x.BitrateInKbps)
                    .FirstOrDefault();
                break;

            case AudioQualityPreference.Mp3Preferred:
                selectedInfo = candidates
                    .OrderByDescending(x => string.Equals(x.Codec, "mp3", StringComparison.OrdinalIgnoreCase) && x.BitrateInKbps == 320)
                    .ThenByDescending(x => string.Equals(x.Codec, "mp3", StringComparison.OrdinalIgnoreCase) && x.BitrateInKbps == 192)
                    .ThenByDescending(x => string.Equals(x.Codec, "aac", StringComparison.OrdinalIgnoreCase) && x.BitrateInKbps >= 192)
                    .ThenByDescending(x => x.BitrateInKbps)
                    .FirstOrDefault();
                break;

            case AudioQualityPreference.Lossless:
            case AudioQualityPreference.HighestBitrate:
            default:
                selectedInfo = candidates
                    .OrderByDescending(x => x.BitrateInKbps)
                    .ThenByDescending(x => string.Equals(x.Codec, "aac", StringComparison.OrdinalIgnoreCase))
                    .FirstOrDefault();
                break;
        }

        if (selectedInfo == null ||
            string.IsNullOrWhiteSpace(selectedInfo.DownloadInfoUrl) ||
            !Uri.TryCreate(selectedInfo.DownloadInfoUrl, UriKind.Absolute, out var dlUri) ||
            dlUri.Scheme != Uri.UriSchemeHttps)
        {
            return (null, null);
        }

        // Download the XML info using an unauthenticated client so OAuth tokens never leak to CDN hosts
        using var xmlResponse = await _externalDownloadClient.GetAsync(dlUri, cancellationToken).ConfigureAwait(false);
        if (!xmlResponse.IsSuccessStatusCode)
        {
            return (null, null);
        }

        var xmlContent = await xmlResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        // Sign and build final direct stream link
        string? directUrl = StreamSigner.SignFromXml(xmlContent);

        var quality = new StreamAudioQuality
        {
            Codec = selectedInfo.Codec,
            BitrateInKbps = selectedInfo.BitrateInKbps,
            Transport = "raw"
        };

        if (!string.IsNullOrEmpty(directUrl))
        {
            TrimCacheIfNeeded(_streamInfoCache);
            _streamInfoCache[cacheKey] = (directUrl, quality, DateTime.UtcNow.AddMinutes(45));
        }

        return (directUrl, quality);
    }

    private async Task<(string? Url, StreamAudioQuality? Quality, bool Stop)> TryFetchStreamFileInfoAsync(
        string trackId,
        AudioQualityPreference preference,
        CancellationToken cancellationToken)
    {
        string query = StreamFileInfo.CreateQuery(trackId, preference, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        foreach (string endpoint in new[] { "resources/v2/file-info", "get-file-info" })
        {
            using var response = await SendRequestAsync(HttpMethod.Get, $"{endpoint}?{query}", null,
                cancellationToken, StreamFileInfo.Client).ConfigureAwait(false);
            if (response?.StatusCode == HttpStatusCode.Unauthorized)
            {
                return (null, null, true);
            }
            if (response == null || !response.IsSuccessStatusCode)
            {
                continue;
            }

            var fileJson = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (fileJson.Contains("not-available-for-other-regions", StringComparison.OrdinalIgnoreCase))
            {
                RegionRestrictionDetected?.Invoke(this, EventArgs.Empty);
                return (null, null, true);
            }
            try
            {
                var stream = StreamFileInfo.Parse(fileJson);
                if (stream.Url != null && stream.Quality != null)
                {
                    return (stream.Url, stream.Quality, false);
                }
            }
            catch (JsonException)
            {
                Debug.WriteLine($"[Stream] Invalid file info response from {endpoint}.");
            }
        }

        return (null, null, false);
    }

    public async Task<RotorStationResult?> StartRotorSessionAsync(
        IEnumerable<string> seeds,
        CancellationToken cancellationToken = default)
    {
        var seedList = seeds
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (seedList.Count == 0)
        {
            seedList.Add("user:onyourwave");
        }

        var payload = new RotorSessionNewRequest
        {
            Seeds = seedList,
            IncludeTracksInResponse = true,
            Interactive = true
        };

        var jsonBody = JsonSerializer.Serialize(payload, _jsonOptions);
        using var content = new StringContent(jsonBody, System.Text.Encoding.UTF8, "application/json");
        using var response = await SendRequestAsync(HttpMethod.Post, "rotor/session/new", content, cancellationToken).ConfigureAwait(false);
        if (response == null || !response.IsSuccessStatusCode)
        {
            System.Diagnostics.Debug.WriteLine($"[Rotor Session New] Failed: {response?.StatusCode}");
            return null;
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var apiResult = JsonSerializer.Deserialize<YandexApiResponse<RotorStationResult>>(json, _jsonOptions);
            return apiResult?.Result;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Rotor Session New Error] {ex.Message}");
            return null;
        }
    }

    public async Task<RotorStationResult?> GetRotorSessionTracksAsync(
        string radioSessionId,
        IEnumerable<string> queueTrackIds,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(radioSessionId))
        {
            return null;
        }

        var payload = new RotorSessionTracksRequest
        {
            Queue = queueTrackIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .ToList()
        };

        var endpoint = $"rotor/session/{Uri.EscapeDataString(radioSessionId)}/tracks";
        var jsonBody = JsonSerializer.Serialize(payload, _jsonOptions);
        using var content = new StringContent(jsonBody, System.Text.Encoding.UTF8, "application/json");
        using var response = await SendRequestAsync(HttpMethod.Post, endpoint, content, cancellationToken).ConfigureAwait(false);
        if (response == null || !response.IsSuccessStatusCode)
        {
            System.Diagnostics.Debug.WriteLine($"[Rotor Session Tracks] Failed: {response?.StatusCode}");
            return null;
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var apiResult = JsonSerializer.Deserialize<YandexApiResponse<RotorStationResult>>(json, _jsonOptions);
            return apiResult?.Result;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Rotor Session Tracks Error] {ex.Message}");
            return null;
        }
    }

    public async Task SendRotorSessionFeedbackAsync(
        string radioSessionId,
        string eventType,
        string? trackId = null,
        string? batchId = null,
        double? totalPlayedSeconds = null,
        string? from = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(radioSessionId))
        {
            return;
        }

        bool isRadioStarted = string.Equals(eventType, "radioStarted", StringComparison.OrdinalIgnoreCase);
        var endpoint = $"rotor/session/{Uri.EscapeDataString(radioSessionId)}/feedback";
        var payload = new RotorSessionFeedbackRequest
        {
            BatchId = isRadioStarted ? null : batchId,
            Event = new RotorFeedbackRequest
            {
                Type = eventType,
                Timestamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                TrackId = isRadioStarted ? null : trackId,
                TotalPlayedSeconds = totalPlayedSeconds.HasValue ? Math.Round(Math.Max(0, totalPlayedSeconds.Value), 2) : null,
                From = isRadioStarted ? (from ?? "desktop-home-rup_main-radio-default") : from
            }
        };

        var json = JsonSerializer.Serialize(payload, _jsonOptions);
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var response = await SendRequestAsync(HttpMethod.Post, endpoint, content, cancellationToken).ConfigureAwait(false);
        if (response == null || !response.IsSuccessStatusCode)
        {
            System.Diagnostics.Debug.WriteLine($"[Rotor Session Feedback] {eventType} failed: {response?.StatusCode}");
        }
    }

    public async Task<RotorStationResult?> GetRotorStationTracksAsync(
        string stationType = "user",
        string stationTag = "onyourwave",
        string? queueTrackId = null,
        IEnumerable<string>? seeds = null,
        CancellationToken cancellationToken = default)
    {
        var endpoint = $"rotor/station/{Uri.EscapeDataString(stationType)}:{Uri.EscapeDataString(stationTag)}/tracks";
        var queryParams = new List<string> { "settings2=true" };
        if (!string.IsNullOrWhiteSpace(queueTrackId))
        {
            queryParams.Add($"queue={Uri.EscapeDataString(queueTrackId)}");
        }
        endpoint += "?" + string.Join("&", queryParams);

        using var response = await SendRequestAsync(HttpMethod.Get, endpoint, null, cancellationToken).ConfigureAwait(false);
        if (response == null || !response.IsSuccessStatusCode)
        {
            return null;
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var apiResult = JsonSerializer.Deserialize<YandexApiResponse<RotorStationResult>>(json, _jsonOptions);
            return apiResult?.Result;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Rotor API Error] {ex.Message}");
            return null;
        }
    }

    public async Task SendRotorFeedbackAsync(
        string eventType,
        string stationType,
        string stationTag,
        string? trackId = null,
        string? batchId = null,
        double? totalPlayedSeconds = null,
        string? from = null,
        CancellationToken cancellationToken = default)
    {
        bool isRadioStarted = string.Equals(eventType, "radioStarted", StringComparison.OrdinalIgnoreCase);
        var endpoint = $"rotor/station/{Uri.EscapeDataString(stationType)}:{Uri.EscapeDataString(stationTag)}/feedback";
        if (!isRadioStarted && !string.IsNullOrWhiteSpace(batchId))
        {
            endpoint += $"?batch-id={Uri.EscapeDataString(batchId)}";
        }

        var payload = new RotorFeedbackRequest
        {
            Type = eventType,
            Timestamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
            TrackId = isRadioStarted ? null : trackId,
            TotalPlayedSeconds = totalPlayedSeconds.HasValue ? Math.Round(Math.Max(0, totalPlayedSeconds.Value), 2) : null,
            From = isRadioStarted ? (from ?? $"desktop-home-rup_main-radio-{stationTag}") : from
        };

        var json = JsonSerializer.Serialize(payload, _jsonOptions);
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

        using var response = await SendRequestAsync(HttpMethod.Post, endpoint, content, cancellationToken).ConfigureAwait(false);
        if (response == null || !response.IsSuccessStatusCode)
        {
            System.Diagnostics.Debug.WriteLine($"[Rotor Feedback] {eventType} failed: {response?.StatusCode}");
        }
    }

    public async Task<IReadOnlyList<Playlist>> GetPersonalPlaylistsAsync(CancellationToken cancellationToken = default)
    {
        var playlists = new List<Playlist>();
        try
        {
            using var response = await SendRequestAsync(HttpMethod.Get, "feed", null, cancellationToken).ConfigureAwait(false);
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("result", out var resultEl) &&
                    resultEl.TryGetProperty("generatedPlaylists", out var genEl) &&
                    genEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in genEl.EnumerateArray())
                    {
                        if (item.TryGetProperty("data", out var dataEl))
                        {
                            var playlist = JsonSerializer.Deserialize<Playlist>(dataEl.GetRawText(), _jsonOptions);
                            if (playlist != null)
                            {
                                playlists.Add(playlist);
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[API GetPersonalPlaylists Warning] {ex.Message}");
        }

        if (playlists.Count == 0)
        {
            try
            {
                using var landingResponse = await SendRequestAsync(HttpMethod.Get, "landing3?blocks=personal-playlists", null, cancellationToken).ConfigureAwait(false);
                if (landingResponse != null && landingResponse.IsSuccessStatusCode)
                {
                    var json = await landingResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("result", out var resEl) &&
                        resEl.TryGetProperty("blocks", out var blocksEl) &&
                        blocksEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var block in blocksEl.EnumerateArray())
                        {
                            if (block.TryGetProperty("entities", out var entitiesEl) && entitiesEl.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var entity in entitiesEl.EnumerateArray())
                                {
                                    if (entity.TryGetProperty("data", out var dEl))
                                    {
                                        JsonElement target = dEl;
                                        if (dEl.TryGetProperty("data", out var innerEl))
                                        {
                                            target = innerEl;
                                        }
                                        var pl = JsonSerializer.Deserialize<Playlist>(target.GetRawText(), _jsonOptions);
                                        if (pl != null)
                                        {
                                            playlists.Add(pl);
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        return playlists;
    }

    public async Task<IReadOnlyList<Playlist>> GetEditorialPlaylistsAsync(CancellationToken cancellationToken = default)
    {
        var playlists = new List<Playlist>();
        try
        {
            using var response = await SendRequestAsync(HttpMethod.Get, "landing3?blocks=new-playlists", null, cancellationToken).ConfigureAwait(false);
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("result", out var resultEl) &&
                    resultEl.TryGetProperty("blocks", out var blocksEl) &&
                    blocksEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var block in blocksEl.EnumerateArray())
                    {
                        if (block.TryGetProperty("entities", out var entitiesEl) && entitiesEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var entity in entitiesEl.EnumerateArray())
                            {
                                if (entity.TryGetProperty("data", out var dataEl))
                                {
                                    var pl = JsonSerializer.Deserialize<Playlist>(dataEl.GetRawText(), _jsonOptions);
                                    if (pl != null)
                                    {
                                        playlists.Add(pl);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[API GetEditorialPlaylists Warning] {ex.Message}");
        }

        return playlists;
    }

    public async Task<IReadOnlyList<Album>> GetNewReleasesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // 1. Try full dedicated new-releases endpoint which returns array of IDs (up to 100)
            using var fullResponse = await SendRequestAsync(HttpMethod.Get, "landing3/new-releases", null, cancellationToken).ConfigureAwait(false);
            if (fullResponse != null && fullResponse.IsSuccessStatusCode)
            {
                var fullJson = await fullResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var fullDoc = JsonDocument.Parse(fullJson);
                if (fullDoc.RootElement.TryGetProperty("result", out var resEl) &&
                    resEl.TryGetProperty("newReleases", out var nrEl) &&
                    nrEl.ValueKind == JsonValueKind.Array)
                {
                    var idList = new List<long>();
                    foreach (var item in nrEl.EnumerateArray())
                    {
                        if (item.TryGetInt64(out long albumId))
                        {
                            idList.Add(albumId);
                        }
                    }

                    if (idList.Count > 0)
                    {
                        var targetIds = idList.Distinct().Take(50).ToList();
                        var originalOrder = new Dictionary<long, int>(targetIds.Count);
                        for (int i = 0; i < targetIds.Count; i++)
                        {
                            originalOrder[targetIds[i]] = i;
                        }

                        var loadedAlbums = await GetAlbumsAsync(targetIds, cancellationToken).ConfigureAwait(false);
                        if (loadedAlbums.Count > 0)
                        {
                            return SortNewReleases(loadedAlbums, originalOrder);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[API GetNewReleases Full Warning] {ex.Message}");
        }

        // 2. Fallback to basic landing3?blocks=new-releases preview block
        var albums = new List<Album>();
        try
        {
            using var response = await SendRequestAsync(HttpMethod.Get, "landing3?blocks=new-releases", null, cancellationToken).ConfigureAwait(false);
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("result", out var resultEl) &&
                    resultEl.TryGetProperty("blocks", out var blocksEl) &&
                    blocksEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var block in blocksEl.EnumerateArray())
                    {
                        if (block.TryGetProperty("entities", out var entitiesEl) && entitiesEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var entity in entitiesEl.EnumerateArray())
                            {
                                if (entity.TryGetProperty("data", out var dataEl))
                                {
                                    var album = JsonSerializer.Deserialize<Album>(dataEl.GetRawText(), _jsonOptions);
                                    if (album != null)
                                    {
                                        albums.Add(album);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[API GetNewReleases Warning] {ex.Message}");
        }

        return SortNewReleases(albums, null);
    }

    private static IReadOnlyList<Album> SortNewReleases(IReadOnlyList<Album> albums, IReadOnlyDictionary<long, int>? originalOrder)
    {
        if (albums.Count <= 1) return albums;

        var indexed = new List<(Album Album, int Index)>(albums.Count);
        for (int i = 0; i < albums.Count; i++)
        {
            var album = albums[i];
            int idx = originalOrder != null && originalOrder.TryGetValue(album.Id, out int mapped) ? mapped : i;
            indexed.Add((album, idx));
        }

        // Released albums first: strictly descending by ReleaseDate (fallback Year -> original index).
        var released = indexed
            .Where(x => !x.Album.IsPreSave)
            .OrderByDescending(x => x.Album.ParsedReleaseDate.HasValue)
            .ThenByDescending(x => x.Album.ParsedReleaseDate ?? DateTime.MinValue)
            .ThenByDescending(x => x.Album.HasExactReleaseDate)
            .ThenByDescending(x => x.Album.Year ?? 0)
            .ThenBy(x => x.Index)
            .Select(x => x.Album);

        // Upcoming pre-saves separated after released albums: soonest release date first.
        var upcoming = indexed
            .Where(x => x.Album.IsPreSave)
            .OrderBy(x => x.Album.ParsedReleaseDate.HasValue ? 0 : 1)
            .ThenBy(x => x.Album.ParsedReleaseDate ?? DateTime.MaxValue)
            .ThenBy(x => x.Index)
            .Select(x => x.Album);

        return released.Concat(upcoming).ToList();
    }

    public async Task<IReadOnlyList<Track>> GetChartTracksAsync(CancellationToken cancellationToken = default)
    {
        var tracks = new List<Track>();
        try
        {
            using var response = await SendRequestAsync(HttpMethod.Get, "landing3?blocks=chart", null, cancellationToken).ConfigureAwait(false);
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("result", out var resultEl) &&
                    resultEl.TryGetProperty("blocks", out var blocksEl) &&
                    blocksEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var block in blocksEl.EnumerateArray())
                    {
                        if (block.TryGetProperty("entities", out var entitiesEl) && entitiesEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var entity in entitiesEl.EnumerateArray())
                            {
                                if (entity.TryGetProperty("data", out var dataEl) &&
                                    dataEl.TryGetProperty("track", out var trackEl))
                                {
                                    var track = JsonSerializer.Deserialize<Track>(trackEl.GetRawText(), _jsonOptions);
                                    if (track != null)
                                    {
                                        tracks.Add(track);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[API GetChartTracks Warning] {ex.Message}");
        }

        return tracks;
    }

    public async Task<Playlist?> GetPlaylistWithTracksAsync(long ownerUid, int kind, CancellationToken cancellationToken = default)
    {
        int generation = Volatile.Read(ref _authGeneration);
        if (ownerUid <= 0)
        {
            var myUserId = await GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false);
            if (long.TryParse(myUserId, out var parsed))
            {
                ownerUid = parsed;
            }
        }

        if (generation != Volatile.Read(ref _authGeneration) || ownerUid <= 0) return null;

        string cacheKey = $"{ownerUid}:{kind}";
        if (_playlistWithTracksCache.TryGetValue(cacheKey, out var cached) && (DateTime.UtcNow - cached.CachedAt).TotalMinutes < 10)
        {
            return cached.Playlist;
        }

        try
        {
            using var response = await SendRequestAsync(HttpMethod.Get, $"users/{ownerUid}/playlists/{kind}?rich-tracks=true", null, cancellationToken).ConfigureAwait(false);
            if (response == null || !response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var apiResult = JsonSerializer.Deserialize<YandexApiResponse<Playlist>>(json, _jsonOptions);
            var playlist = apiResult?.Result;

            if (playlist != null)
            {
                if (playlist.Uid <= 0 && ownerUid > 0)
                {
                    playlist.Uid = ownerUid;
                }

                var missingIds = playlist.Tracks
                    .Where(t => t.Track == null && !string.IsNullOrWhiteSpace(t.Id))
                    .Select(t => t.Id)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (missingIds.Count > 0)
                {
                    if (generation != Volatile.Read(ref _authGeneration)) return null;
                    var resolved = await GetTracksAsync(missingIds, cancellationToken).ConfigureAwait(false);
                    var resolvedMap = resolved
                        .GroupBy(r => r.Id.Split(':')[0], StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                    var assigned = new HashSet<Track>(ReferenceEqualityComparer.Instance);
                    foreach (var item in playlist.Tracks)
                    {
                        if (item.Track == null && !string.IsNullOrWhiteSpace(item.Id) &&
                            resolvedMap.TryGetValue(item.Id.Split(':')[0], out var found))
                        {
                            item.Track = assigned.Add(found) ? found : found.CopyForPlaylist();
                        }
                    }
                }

                if (generation != Volatile.Read(ref _authGeneration)) return null;
                TrimCacheIfNeeded(_playlistWithTracksCache, MaxPlaylistCacheEntries);
                _playlistWithTracksCache[cacheKey] = (playlist, DateTime.UtcNow);
            }

            return playlist;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[API GetPlaylistWithTracks Warning] {ex.Message}");
            return null;
        }
    }

    public async Task<Album?> GetAlbumWithTracksAsync(long albumId, CancellationToken cancellationToken = default)
    {
        if (_albumWithTracksCache.TryGetValue(albumId, out var cached) && (DateTime.UtcNow - cached.CachedAt).TotalMinutes < 15)
        {
            return cached.Album;
        }

        try
        {
            using var response = await SendRequestAsync(HttpMethod.Get, $"albums/{albumId}/with-tracks", null, cancellationToken).ConfigureAwait(false);
            if (response != null && response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var apiResult = JsonSerializer.Deserialize<YandexApiResponse<Album>>(json, _jsonOptions);
                if (apiResult?.Result != null && !apiResult.Result.IsNotFound && !string.IsNullOrWhiteSpace(apiResult.Result.Title))
                {
                    TrimCacheIfNeeded(_albumWithTracksCache, MaxAlbumCacheEntries);
                    _albumWithTracksCache[albumId] = (apiResult.Result, DateTime.UtcNow);
                    return apiResult.Result;
                }
            }

            // Fallback: When with-tracks returns 404 or fails (unreleased / preorder albums), fetch album metadata directly
            var fallbackAlbum = await GetAlbumAsync(albumId, cancellationToken).ConfigureAwait(false);
            if (fallbackAlbum != null)
            {
                TrimCacheIfNeeded(_albumWithTracksCache, MaxAlbumCacheEntries);
                _albumWithTracksCache[albumId] = (fallbackAlbum, DateTime.UtcNow);
                return fallbackAlbum;
            }

            return null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[API GetAlbumWithTracks Warning] {ex.Message}");
            var fallbackAlbum = await GetAlbumAsync(albumId, cancellationToken).ConfigureAwait(false);
            if (fallbackAlbum != null)
            {
                TrimCacheIfNeeded(_albumWithTracksCache, MaxAlbumCacheEntries);
                _albumWithTracksCache[albumId] = (fallbackAlbum, DateTime.UtcNow);
                return fallbackAlbum;
            }
            return null;
        }
    }

    public async Task<ArtistBriefInfoResult?> GetArtistBriefInfoAsync(long artistId, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await SendRequestAsync(HttpMethod.Get, $"artists/{artistId}/brief-info", null, cancellationToken).ConfigureAwait(false);
            if (response == null || !response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var apiResult = JsonSerializer.Deserialize<YandexApiResponse<ArtistBriefInfoResult>>(json, _jsonOptions);
            var res = apiResult?.Result;
            if (res != null)
            {
                if (res.UpcomingAlbum != null)
                {
                    res.UpcomingAlbum.IsPreorder = true;
                    res.UpcomingAlbum.IsLiked = IsAlbumLiked(res.UpcomingAlbum.Id);
                    TrimCacheIfNeeded(_knownUpcomingAlbums, MaxUpcomingAlbumCacheEntries);
                    _knownUpcomingAlbums[res.UpcomingAlbum.Id] = res.UpcomingAlbum;
                }
                if (res.UpcomingAlbums != null)
                {
                    foreach (var ua in res.UpcomingAlbums)
                    {
                        ua.IsPreorder = true;
                        ua.IsLiked = IsAlbumLiked(ua.Id);
                        TrimCacheIfNeeded(_knownUpcomingAlbums, MaxUpcomingAlbumCacheEntries);
                        _knownUpcomingAlbums[ua.Id] = ua;
                    }
                }
            }
            return res;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[API GetArtistBriefInfo Warning] {ex.Message}");
            return null;
        }
    }

    public async Task<ArtistTracksResponse?> GetArtistTracksAsync(long artistId, int page = 0, int pageSize = 50, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await SendRequestAsync(HttpMethod.Get, $"artists/{artistId}/tracks?page={page}&page-size={pageSize}", null, cancellationToken).ConfigureAwait(false);
            if (response == null || !response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var apiResult = JsonSerializer.Deserialize<YandexApiResponse<ArtistTracksResponse>>(json, _jsonOptions);
            var result = apiResult?.Result;
            if (result?.Tracks != null)
            {
                foreach (var track in result.Tracks)
                {
                    track.IsLiked = IsTrackLiked(track.Id);
                }
            }
            return result;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[API GetArtistTracks Warning] {ex.Message}");
            return null;
        }
    }

    public async Task<List<Album>> GetArtistDirectAlbumsAsync(long artistId, int page = 0, int pageSize = 100, CancellationToken cancellationToken = default)
    {
        try
        {
            var allAlbums = new List<Album>();
            int currentPage = page;
            int total = int.MaxValue;

            while (allAlbums.Count < total && currentPage < 10)
            {
                using var response = await SendRequestAsync(HttpMethod.Get, $"artists/{artistId}/direct-albums?page={currentPage}&page-size={pageSize}", null, cancellationToken).ConfigureAwait(false);
                if (response == null || !response.IsSuccessStatusCode)
                {
                    break;
                }

                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var apiResult = JsonSerializer.Deserialize<YandexApiResponse<ArtistAlbumsResponse>>(json, _jsonOptions);
                var result = apiResult?.Result;
                if (result?.Albums == null || result.Albums.Count == 0)
                {
                    break;
                }

                foreach (var album in result.Albums)
                {
                    album.IsLiked = IsAlbumLiked(album.Id);
                    allAlbums.Add(album);
                }

                if (result.Pager != null)
                {
                    total = result.Pager.Total;
                }
                else
                {
                    break;
                }

                if (result.Albums.Count < pageSize)
                {
                    break;
                }

                currentPage++;
            }

            return allAlbums;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[API GetArtistDirectAlbums Warning] {ex.Message}");
            return new List<Album>();
        }
    }

    public async Task<List<Album>> GetArtistAlsoAlbumsAsync(long artistId, int page = 0, int pageSize = 100, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await SendRequestAsync(HttpMethod.Get, $"artists/{artistId}/also-albums?page={page}&page-size={pageSize}", null, cancellationToken).ConfigureAwait(false);
            if (response == null || !response.IsSuccessStatusCode)
            {
                return new List<Album>();
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var apiResult = JsonSerializer.Deserialize<YandexApiResponse<ArtistAlbumsResponse>>(json, _jsonOptions);
            var albums = apiResult?.Result?.Albums ?? new List<Album>();
            foreach (var album in albums)
            {
                album.IsLiked = IsAlbumLiked(album.Id);
            }
            return albums;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[API GetArtistAlsoAlbums Warning] {ex.Message}");
            return new List<Album>();
        }
    }

    public async Task<SearchResult?> SearchAsync(
        string query,
        string type = "all",
        int page = 0,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }

        try
        {
            string endpoint = $"search?text={Uri.EscapeDataString(query.Trim())}&type={type}&page={page}&nocorrect=false";
            using var response = await SendRequestAsync(HttpMethod.Get, endpoint, null, cancellationToken).ConfigureAwait(false);
            if (response == null || !response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var apiResult = JsonSerializer.Deserialize<YandexApiResponse<SearchResult>>(json, _jsonOptions);
            var result = apiResult?.Result;

            if (result != null)
            {
                if (result.Best != null && result.Best.ResultElement.ValueKind == JsonValueKind.Object)
                {
                    var rawText = result.Best.ResultElement.GetRawText();
                    switch (result.Best.Type)
                    {
                        case "artist":
                            result.Best.Artist = JsonSerializer.Deserialize<Artist>(rawText, _jsonOptions);
                            break;
                        case "track":
                            result.Best.Track = JsonSerializer.Deserialize<Track>(rawText, _jsonOptions);
                            break;
                        case "album":
                            result.Best.Album = JsonSerializer.Deserialize<Album>(rawText, _jsonOptions);
                            break;
                        case "playlist":
                            result.Best.Playlist = JsonSerializer.Deserialize<Playlist>(rawText, _jsonOptions);
                            break;
                    }
                }

                if (result.Tracks?.Results != null)
                {
                    foreach (var track in result.Tracks.Results)
                    {
                        track.IsLiked = IsTrackLiked(track.Id);
                    }
                }

                if (result.Best?.Track != null)
                {
                    result.Best.Track.IsLiked = IsTrackLiked(result.Best.Track.Id);
                }

                if (result.Albums?.Results != null)
                {
                    foreach (var album in result.Albums.Results)
                    {
                        album.IsLiked = IsAlbumLiked(album.Id);
                    }
                }

                if (result.Best?.Album != null)
                {
                    result.Best.Album.IsLiked = IsAlbumLiked(result.Best.Album.Id);
                }
            }

            return result;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[API Search Warning] {ex.Message}");
            return null;
        }
    }

    private int _connectionFailed;
    public bool HasConnectionError => System.Threading.Volatile.Read(ref _connectionFailed) != 0;
    public event EventHandler? ConnectionChanged;

    private void ReportConnection(bool failed)
    {
        int value = failed ? 1 : 0;
        if (System.Threading.Interlocked.Exchange(ref _connectionFailed, value) != value)
            ConnectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task<HttpResponseMessage?> SendRequestAsync(
        HttpMethod method,
        string endpoint,
        HttpContent? content,
        CancellationToken cancellationToken,
        string? clientHeader = null)
    {
        // Use the same authorization snapshot on the initial request and any retry.
        CancellationToken session;
        int generation;
        string? accessToken;
        lock (_sessionLock)
        {
            session = _session.Token;
            generation = _authGeneration;
            accessToken = _token;
        }
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(session, cancellationToken);
        cancellationToken = scope.Token;
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var response = await SendCoreAsync(method, endpoint, content, cancellationToken, accessToken, clientHeader).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested || generation != Volatile.Read(ref _authGeneration))
            {
                response?.Dispose();
                throw new OperationCanceledException(cancellationToken);
            }

            if (accessToken != null && response?.StatusCode == HttpStatusCode.Unauthorized)
                UnauthorizedResponseReceived?.Invoke(this, session);

            ReportConnection(response == null || (int)response.StatusCode >= 500);
            return response;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
            (ex is HttpRequestException || ex is OperationCanceledException))
        {
            ReportConnection(true);
            throw;
        }
    }

    private async Task<HttpResponseMessage?> SendCoreAsync(
        HttpMethod method,
        string endpoint,
        HttpContent? content,
        CancellationToken cancellationToken,
        string? accessToken,
        string? clientHeader)
    {
        byte[]? bufferedBytes = null;
        string? contentType = content?.Headers.ContentType?.ToString();
        if (content != null)
        {
            bufferedBytes = await content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }

        HttpRequestMessage CreateRequest()
        {
            cancellationToken.ThrowIfCancellationRequested();
            var req = new HttpRequestMessage(method, endpoint);
            string apiLang = string.Equals(App.Loc?.CurrentLanguage, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ru";
            req.Headers.TryAddWithoutValidation("Accept-Language", apiLang);
            req.Headers.Add("X-Yandex-Music-Client", clientHeader ?? ClientHeader);
            if (bufferedBytes != null)
            {
                var cloned = new ByteArrayContent(bufferedBytes);
                if (!string.IsNullOrWhiteSpace(contentType))
                {
                    cloned.Headers.TryAddWithoutValidation("Content-Type", contentType);
                }
                req.Content = cloned;
            }

            if (!string.IsNullOrWhiteSpace(accessToken) && req.Headers.Authorization == null)
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("OAuth", accessToken);
            }
            return req;
        }

        using var request = CreateRequest();

        try
        {
            var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                YandexBypassProxy.Instance.ReportDirectSuccess();
            }

            return response;
        }
        catch (Exception ex) when (
            !YandexBypassProxy.Instance.FallbackToProxy &&
            (ex is HttpRequestException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)))
        {
            // Direct connection to Yandex failed or timed out (e.g. ISP block); record failure and retry via proxy if threshold tripped
            YandexBypassProxy.Instance.ReportDirectFailure();
            if (YandexBypassProxy.Instance.FallbackToProxy)
            {
                using var retryReq = CreateRequest();
                return await _httpClient.SendAsync(retryReq, cancellationToken).ConfigureAwait(false);
            }
            throw;
        }
    }
}
