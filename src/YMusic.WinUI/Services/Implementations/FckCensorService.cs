#nullable enable

using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI.Services.Implementations;

public sealed class FckCensorService : IFckCensorService, IDisposable
{
    private const string RemoteListV2Url = "https://raw.githubusercontent.com/Hazzz895/FckCensorData/main/list_v2.json";
    private const string RemoteListLegacyUrl = "https://raw.githubusercontent.com/Hazzz895/FckCensorData/refs/heads/main/list.json";
    private const string SupabaseApiUrl = "https://pzomqvgckpgkshxhpite.supabase.co/rest/v1/reported_tracks";
    private const string SupabaseKey = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpc3MiOiJzdXBhYmFzZSIsInJlZiI6InB6b21xdmdja3Bna3NoeGhwaXRlIiwicm9sZSI6ImFub24iLCJpYXQiOjE3NzUwNTgzNDEsImV4cCI6MjA5MDYzNDM0MX0.ggCxM-ver3gDWUBWyhSBfy3n7rpdW8jtlxRQVCXkhNg";
    private const int MaxRemoteEntries = 50_000;
    private const int MaxReportedEntries = 10_000;
    private static readonly Version SupportedSchemaVersion = new(2, 2, 0);

    private readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly string _baseDir;
    private readonly string _tracksDir;
    private readonly string _coversDir;
    private readonly string _exceptionsFile;
    private readonly string _reportedFile;
    private readonly string _localTracksFile;
    private readonly string _localSpoofsFile;
    private readonly string _remoteCacheFile;

    private readonly object _lock = new();

    private Dictionary<string, string> _remoteTracks = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, TrackSpoof> _trackSpoofs = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<long, AlbumSpoof> _albumSpoofs = new();
    private Dictionary<long, ArtistInsertion> _artistInsertions = new();
    private Dictionary<string, string> _trackToAlbumCover = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _localTracks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TrackSpoof> _localSpoofs = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _remoteExceptions = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _reportedTracks = new(StringComparer.OrdinalIgnoreCase);

    public int RemoteReplacementCount
    {
        get { lock (_lock) { return _remoteTracks.Count; } }
    }

    public int LocalReplacementCount
    {
        get
        {
            lock (_lock)
            {
                if (_localSpoofs.Count == 0) return _localTracks.Count;
                if (_localTracks.Count == 0) return _localSpoofs.Count;
                var ids = new HashSet<string>(_localTracks.Keys, StringComparer.OrdinalIgnoreCase);
                foreach (var key in _localSpoofs.Keys) ids.Add(key);
                return ids.Count;
            }
        }
    }

    public int ExceptionsCount
    {
        get { lock (_lock) { return _remoteExceptions.Count; } }
    }

    private sealed class RemoteListModel
    {
        [JsonPropertyName("tracks")]
        public Dictionary<string, string>? Tracks { get; set; }
    }

    private sealed class SupabaseReportPayload
    {
        [JsonPropertyName("track_id")]
        public long TrackId { get; set; }

        [JsonPropertyName("type")]
        public string Type { get; set; } = "track";

        [JsonPropertyName("replaced")]
        public bool Replaced { get; set; }
    }

    public event EventHandler<string>? TrackReplacementChanged;

    public FckCensorService()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _baseDir = Path.Combine(localAppData, "YMusic", "FckCensor");
        _tracksDir = Path.Combine(_baseDir, "tracks");
        _coversDir = Path.Combine(_baseDir, "covers");
        _exceptionsFile = Path.Combine(_baseDir, "exceptions.json");
        _reportedFile = Path.Combine(_baseDir, "reported.json");
        _localTracksFile = Path.Combine(_baseDir, "local_tracks.json");
        _localSpoofsFile = Path.Combine(_baseDir, "local_spoofs.json");
        _remoteCacheFile = Path.Combine(_baseDir, "remote_cache.json");

        Directory.CreateDirectory(_baseDir);
        Directory.CreateDirectory(_tracksDir);
        Directory.CreateDirectory(_coversDir);

        _ = Task.Run(async () =>
        {
            LoadLocalState();
            await InitializeAsync().ConfigureAwait(false);
        });
    }

    private void LoadLocalState()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_localTracksFile))
                {
                    string json = File.ReadAllText(_localTracksFile);
                    var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                    if (dict != null)
                    {
                        foreach (var kvp in dict)
                        {
                            if (File.Exists(kvp.Value))
                            {
                                _localTracks[kvp.Key] = kvp.Value;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[FckCensor] Error loading local_tracks: {ex.Message}");
            }

            try
            {
                if (File.Exists(_localSpoofsFile))
                {
                    string json = File.ReadAllText(_localSpoofsFile);
                    var dict = JsonSerializer.Deserialize<Dictionary<string, TrackSpoof>>(json, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    });
                    if (dict != null)
                    {
                        foreach (var kvp in dict)
                        {
                            if (kvp.Value != null && kvp.Value.HasAnyMetadata)
                            {
                                _localSpoofs[NormalizeTrackId(kvp.Key)] = kvp.Value;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[FckCensor] Error loading local_spoofs: {ex.Message}");
            }

            try
            {
                if (File.Exists(_exceptionsFile))
                {
                    string json = File.ReadAllText(_exceptionsFile);
                    var list = JsonSerializer.Deserialize<List<string>>(json);
                    if (list != null)
                    {
                        foreach (var id in list) _remoteExceptions.Add(id);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[FckCensor] Error loading exceptions: {ex.Message}");
            }

            try
            {
                if (File.Exists(_reportedFile))
                {
                    string json = File.ReadAllText(_reportedFile);
                    var list = JsonSerializer.Deserialize<List<string>>(json);
                    if (list != null)
                    {
                        foreach (var id in list.Take(MaxReportedEntries)) _reportedTracks.Add(id);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[FckCensor] Error loading reported: {ex.Message}");
            }

            try
            {
                if (File.Exists(_remoteCacheFile))
                {
                    string json = File.ReadAllText(_remoteCacheFile);
                    ParseRemoteData(json, out var cachedTracks, out var cachedSpoofs, out var cachedAlbums, out var cachedArtists, out var cachedCovers);
                    if (cachedTracks.Count > 0)
                    {
                        _remoteTracks = cachedTracks;
                        _trackSpoofs = cachedSpoofs;
                        _albumSpoofs = cachedAlbums;
                        _artistInsertions = cachedArtists;
                        _trackToAlbumCover = cachedCovers;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[FckCensor] Error loading cached remote tracks: {ex.Message}");
            }
        }
    }

    public async Task InitializeAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            string? v2Json = null;
            try
            {
                using var response = await _httpClient.GetAsync(RemoteListV2Url, cts.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    v2Json = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[FckCensor] Failed to fetch list_v2: {ex.Message}");
            }

            if (!string.IsNullOrEmpty(v2Json))
            {
                ParseRemoteData(v2Json, out var tracksV2, out var spoofsV2, out var albumSpoofsV2, out var artistInsertionsV2, out var trackToCoverV2);
                if (tracksV2.Count > 0)
                {
                    lock (_lock)
                    {
                        _remoteTracks = tracksV2;
                        _trackSpoofs = spoofsV2;
                        _albumSpoofs = albumSpoofsV2;
                        _artistInsertions = artistInsertionsV2;
                        _trackToAlbumCover = trackToCoverV2;
                    }

                    TryWriteFileAtomic(_remoteCacheFile, v2Json);

                    Debug.WriteLine($"[FckCensor] Successfully loaded {_remoteTracks.Count} tracks from FckCensor v2 list.");
                    TrackReplacementChanged?.Invoke(this, string.Empty);
                    return;
                }
            }

            // Fallback to legacy v1 list if v2 failed
            using var legacyResp = await _httpClient.GetAsync(RemoteListLegacyUrl, cts.Token).ConfigureAwait(false);
            if (legacyResp.IsSuccessStatusCode)
            {
                var legacyJson = await legacyResp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                ParseRemoteData(legacyJson, out var legacyTracks, out var legacySpoofs, out var legacyAlbums, out var legacyArtists, out var legacyCovers);
                if (legacyTracks.Count > 0)
                {
                    lock (_lock)
                    {
                        _remoteTracks = legacyTracks;
                        _trackSpoofs = legacySpoofs;
                        _albumSpoofs = legacyAlbums;
                        _artistInsertions = legacyArtists;
                        _trackToAlbumCover = legacyCovers;
                    }
                    TryWriteFileAtomic(_remoteCacheFile, legacyJson);
                    Debug.WriteLine($"[FckCensor] Loaded {_remoteTracks.Count} tracks from legacy v1 list.");
                    TrackReplacementChanged?.Invoke(this, string.Empty);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[FckCensor] Failed to fetch remote track list: {ex.Message}");
        }
    }

    private static void ParseRemoteData(
        string json,
        out Dictionary<string, string> tracks,
        out Dictionary<string, TrackSpoof> spoofs,
        out Dictionary<long, AlbumSpoof> albumSpoofs,
        out Dictionary<long, ArtistInsertion> artistInsertions,
        out Dictionary<string, string> trackToAlbumCover)
    {
        tracks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        spoofs = new Dictionary<string, TrackSpoof>(StringComparer.OrdinalIgnoreCase);
        albumSpoofs = new Dictionary<long, AlbumSpoof>();
        artistInsertions = new Dictionary<long, ArtistInsertion>();
        trackToAlbumCover = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("sources", out var sources) && sources.ValueKind == JsonValueKind.Array)
            {
                foreach (var source in sources.EnumerateArray())
                {
                    if (!IsSourceVersionSupported(source))
                    {
                        continue;
                    }

                    // 1. Tracks metadata spoofs
                    if (source.TryGetProperty("tracks", out var metaTracks) && metaTracks.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in metaTracks.EnumerateObject())
                        {
                            if (spoofs.Count >= MaxRemoteEntries) break;
                            string id = prop.Name;
                            var elem = prop.Value;
                            if (elem.ValueKind == JsonValueKind.Object)
                            {
                                var spoof = ParseTrackSpoofElement(elem);
                                if (spoof.HasAnyMetadata)
                                {
                                    spoofs[id] = spoof;
                                }
                            }
                        }
                    }

                    // 2. Albums spoofs (metadata, covers & restored tracklists)
                    if (source.TryGetProperty("albums", out var albumsProp) && albumsProp.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in albumsProp.EnumerateObject())
                        {
                            if (long.TryParse(prop.Name, out long albumId) && prop.Value.ValueKind == JsonValueKind.Object)
                            {
                                var elem = prop.Value;
                                var albumSpoof = new AlbumSpoof();
                                if (elem.TryGetProperty("title", out var tProp) && tProp.ValueKind == JsonValueKind.String)
                                {
                                    albumSpoof.Title = tProp.GetString();
                                }
                                if (elem.TryGetProperty("coverUri", out var cProp) && cProp.ValueKind == JsonValueKind.String)
                                {
                                    albumSpoof.CoverUri = cProp.GetString();
                                }
                                if (elem.TryGetProperty("releaseDate", out var rdProp) && rdProp.ValueKind == JsonValueKind.String)
                                {
                                    albumSpoof.ReleaseDate = rdProp.GetString();
                                }
                                if (elem.TryGetProperty("artists", out var artProp) && artProp.ValueKind == JsonValueKind.Array)
                                {
                                    var parsedArtists = ParseArtistsArray(artProp);
                                    if (parsedArtists.Count > 0) albumSpoof.Artists = parsedArtists;
                                }
                                albumSpoof.IsVirtual = IsVirtualMarkerPresent(elem);
                                if (elem.TryGetProperty("volumes", out var volsProp) && volsProp.ValueKind == JsonValueKind.Array)
                                {
                                    foreach (var volItem in volsProp.EnumerateArray())
                                    {
                                        if (volItem.ValueKind == JsonValueKind.Array)
                                        {
                                            var volList = new List<long>();
                                            foreach (var trackElem in volItem.EnumerateArray())
                                            {
                                                if (trackElem.ValueKind == JsonValueKind.Object && trackElem.TryGetProperty("id", out var idProp))
                                                {
                                                    if (idProp.ValueKind == JsonValueKind.Number) volList.Add(idProp.GetInt64());
                                                    else if (idProp.ValueKind == JsonValueKind.String && long.TryParse(idProp.GetString(), out var tid)) volList.Add(tid);
                                                }
                                                else if (trackElem.ValueKind == JsonValueKind.Number)
                                                {
                                                    volList.Add(trackElem.GetInt64());
                                                }
                                            }
                                            albumSpoof.Volumes.Add(volList);
                                        }
                                    }
                                }
                                albumSpoofs[albumId] = albumSpoof;

                                if (!string.IsNullOrEmpty(albumSpoof.CoverUri))
                                {
                                    foreach (var vol in albumSpoof.Volumes)
                                    {
                                        foreach (var tid in vol)
                                        {
                                            trackToAlbumCover[tid.ToString()] = albumSpoof.CoverUri;
                                        }
                                    }
                                }
                            }
                        }
                    }

                    // 3. Artist Insertions
                    if (source.TryGetProperty("artistsInsertions", out var insertionsProp) && insertionsProp.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in insertionsProp.EnumerateObject())
                        {
                            if (long.TryParse(prop.Name, out long artistId) && prop.Value.ValueKind == JsonValueKind.Object)
                            {
                                var elem = prop.Value;
                                if (elem.TryGetProperty("tracks", out var trksProp) && trksProp.ValueKind == JsonValueKind.Array)
                                {
                                    var insertion = new ArtistInsertion();
                                    foreach (var item in trksProp.EnumerateArray())
                                    {
                                        if (item.ValueKind == JsonValueKind.Object)
                                        {
                                            string relId = item.TryGetProperty("releaseId", out var r) ? r.GetString() ?? "" : "";
                                            int idx = item.TryGetProperty("index", out var i) && i.ValueKind == JsonValueKind.Number ? i.GetInt32() : 0;
                                            if (!string.IsNullOrEmpty(relId))
                                            {
                                                insertion.Tracks.Add(new ArtistTrackInsertion { ReleaseId = relId, Index = idx });
                                            }
                                        }
                                    }
                                    if (insertion.Tracks.Count > 0)
                                    {
                                        artistInsertions[artistId] = insertion;
                                    }
                                }
                            }
                        }
                    }

                    if (source.TryGetProperty("tracksStorages", out var storages) && storages.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var storage in storages.EnumerateArray())
                        {
                            string? tmpl = null;
                            if (storage.TryGetProperty("urlTemplate", out var tmplProp) && tmplProp.ValueKind == JsonValueKind.String)
                            {
                                tmpl = tmplProp.GetString();
                            }

                            if (storage.TryGetProperty("trackIds", out var trackIds) && trackIds.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var item in trackIds.EnumerateArray())
                                {
                                    string? tid = null;
                                    if (item.ValueKind == JsonValueKind.Number)
                                    {
                                        tid = item.GetInt64().ToString();
                                    }
                                    else if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var idProp))
                                    {
                                        tid = idProp.ToString();
                                    }

                                    if (!string.IsNullOrEmpty(tid))
                                    {
                                        string url = !string.IsNullOrEmpty(tmpl)
                                            ? Httpsify(tmpl.Replace("%%", tid))
                                            : string.Empty;

                                        if (!string.IsNullOrEmpty(url) && tracks.Count < MaxRemoteEntries)
                                        {
                                            tracks[tid] = url;
                                        }
                                    }
                                }
                            }

                            if (storage.TryGetProperty("tracks", out var stracks) && stracks.ValueKind == JsonValueKind.Object)
                            {
                                foreach (var prop in stracks.EnumerateObject())
                                {
                                    string tid = prop.Name;
                                    var val = prop.Value;
                                    string? raw = null;
                                    if (val.ValueKind == JsonValueKind.String)
                                    {
                                        raw = val.GetString();
                                    }
                                    else if (val.ValueKind == JsonValueKind.Number)
                                    {
                                        raw = val.GetInt64().ToString();
                                    }
                                    else if (val.ValueKind == JsonValueKind.Object && val.TryGetProperty("url", out var urlProp))
                                    {
                                        raw = urlProp.GetString() ?? urlProp.ToString();
                                    }

                                    if (!string.IsNullOrEmpty(raw))
                                    {
                                        string candidate = raw.Contains("://", StringComparison.Ordinal)
                                            ? raw
                                            : (!string.IsNullOrEmpty(tmpl) ? tmpl.Replace("%%", raw) : raw);
                                        string url = Httpsify(candidate);
                                        if (!string.IsNullOrEmpty(url) && tracks.Count < MaxRemoteEntries)
                                        {
                                            tracks[tid] = url;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            else if (root.TryGetProperty("tracks", out var legacyTracks) && legacyTracks.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in legacyTracks.EnumerateObject())
                {
                    if (tracks.Count >= MaxRemoteEntries) break;
                    if (prop.Value.ValueKind == JsonValueKind.String)
                    {
                        string url = Httpsify(prop.Value.GetString() ?? string.Empty);
                        if (!string.IsNullOrEmpty(url))
                        {
                            tracks[prop.Name] = url;
                        }
                    }
                }
            }

            tracks.TrimExcess();
            spoofs.TrimExcess();
            albumSpoofs.TrimExcess();
            artistInsertions.TrimExcess();
            trackToAlbumCover.TrimExcess();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[FckCensor] ParseRemoteData error: {ex.Message}");
        }
    }

    internal static bool IsSupportedVersionExpression(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) return true;

        // Support OR-separated branches (e.g. ">=2.0.0 <3.0.0 || >0.0.0")
        var branches = expression.Split("||", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var branch in branches)
        {
            if (EvaluateVersionBranch(branch))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsSourceVersionSupported(JsonElement source)
    {
        if (!source.TryGetProperty("supportedVersions", out var svProp))
        {
            return true;
        }

        if (svProp.ValueKind == JsonValueKind.String)
        {
            return IsSupportedVersionExpression(svProp.GetString());
        }

        if (svProp.ValueKind == JsonValueKind.Array)
        {
            bool anyChecked = false;
            foreach (var item in svProp.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    anyChecked = true;
                    if (IsSupportedVersionExpression(item.GetString()))
                    {
                        return true;
                    }
                }
            }
            return !anyChecked;
        }

        return true;
    }

    private static bool EvaluateVersionBranch(string branch)
    {
        var tokens = branch.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return true;

        for (int i = 0; i < tokens.Length; i++)
        {
            string token = tokens[i];
            if (token is "*" or "x" or "X") continue;

            string op = string.Empty;
            string verPart = token;

            if (token.StartsWith(">=", StringComparison.Ordinal) ||
                token.StartsWith("<=", StringComparison.Ordinal))
            {
                op = token[..2];
                verPart = token[2..].Trim();
            }
            else if (token.StartsWith(">", StringComparison.Ordinal) ||
                     token.StartsWith("<", StringComparison.Ordinal) ||
                     token.StartsWith("^", StringComparison.Ordinal) ||
                     token.StartsWith("~", StringComparison.Ordinal) ||
                     token.StartsWith("=", StringComparison.Ordinal))
            {
                op = token[..1];
                verPart = token[1..].Trim();
            }

            if (string.IsNullOrEmpty(verPart) && i + 1 < tokens.Length)
            {
                verPart = tokens[++i];
            }

            if (!TryParseSemVer(verPart, out var target))
            {
                continue;
            }

            int cmp = SupportedSchemaVersion.CompareTo(target);
            bool match = op switch
            {
                ">=" => cmp >= 0,
                "<=" => cmp <= 0,
                ">" => cmp > 0,
                "<" => cmp < 0,
                "^" => SupportedSchemaVersion.Major == target.Major && cmp >= 0,
                "~" => SupportedSchemaVersion.Major == target.Major && SupportedSchemaVersion.Minor == target.Minor && cmp >= 0,
                "=" => cmp == 0,
                _ => cmp == 0
            };

            if (!match) return false;
        }

        return true;
    }

    private static bool TryParseSemVer(string raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string clean = raw.Trim().TrimStart('v', 'V');
        int dashIdx = clean.IndexOfAny(new[] { '-', '+' });
        if (dashIdx > 0) clean = clean[..dashIdx];

        var parts = clean.Split('.');
        if (parts.Length == 0 || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int major))
        {
            return false;
        }

        int minor = (parts.Length > 1 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int mi)) ? mi : 0;
        int patch = (parts.Length > 2 && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int pa)) ? pa : 0;
        version = new Version(Math.Max(0, major), Math.Max(0, minor), Math.Max(0, patch));
        return true;
    }

    private static bool IsVirtualMarkerPresent(JsonElement elem)
    {
        if (elem.TryGetProperty("__fckCensor", out var marker))
        {
            return marker.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.Object => true,
                JsonValueKind.String => !string.IsNullOrWhiteSpace(marker.GetString()),
                JsonValueKind.Number => marker.TryGetInt64(out long n) && n != 0,
                _ => false
            };
        }
        if (elem.TryGetProperty("isVirtual", out var virt) && virt.ValueKind == JsonValueKind.True)
        {
            return true;
        }
        return false;
    }

    private static List<Artist> ParseArtistsArray(JsonElement arrayElem)
    {
        var artists = new List<Artist>();
        foreach (var item in arrayElem.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                string? name = item.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    artists.Add(new Artist { Name = name });
                }
            }
            else if (item.ValueKind == JsonValueKind.Object)
            {
                string? name = item.TryGetProperty("name", out var nProp) && nProp.ValueKind == JsonValueKind.String
                    ? nProp.GetString()?.Trim()
                    : null;
                long id = 0;
                if (item.TryGetProperty("id", out var idProp))
                {
                    if (idProp.ValueKind == JsonValueKind.Number) idProp.TryGetInt64(out id);
                    else if (idProp.ValueKind == JsonValueKind.String) long.TryParse(idProp.GetString(), out id);
                }
                if (!string.IsNullOrWhiteSpace(name))
                {
                    artists.Add(new Artist { Id = id, Name = name });
                }
            }
        }
        return artists;
    }

    private static TrackSpoof ParseTrackSpoofElement(JsonElement elem)
    {
        var spoof = new TrackSpoof();

        if (elem.TryGetProperty("title", out var titleProp) && titleProp.ValueKind == JsonValueKind.String)
        {
            spoof.Title = titleProp.GetString();
        }
        if (elem.TryGetProperty("version", out var verProp) && verProp.ValueKind == JsonValueKind.String)
        {
            spoof.Version = verProp.GetString();
        }
        if (elem.TryGetProperty("durationMs", out var durProp))
        {
            if (durProp.ValueKind == JsonValueKind.Number && durProp.TryGetInt64(out long dMs) && dMs > 0)
            {
                spoof.DurationMs = dMs;
            }
            else if (durProp.ValueKind == JsonValueKind.String && long.TryParse(durProp.GetString(), out long dStr) && dStr > 0)
            {
                spoof.DurationMs = dStr;
            }
        }
        if (elem.TryGetProperty("coverUri", out var coverProp) && coverProp.ValueKind == JsonValueKind.String)
        {
            spoof.CoverUri = coverProp.GetString();
        }
        if (elem.TryGetProperty("artists", out var artProp) && artProp.ValueKind == JsonValueKind.Array)
        {
            var parsedArtists = ParseArtistsArray(artProp);
            if (parsedArtists.Count > 0) spoof.Artists = parsedArtists;
        }
        if (elem.TryGetProperty("albumIds", out var albumIdsProp) && albumIdsProp.ValueKind == JsonValueKind.Array)
        {
            var ids = new List<long>();
            foreach (var item in albumIdsProp.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Number && item.TryGetInt64(out long aid)) ids.Add(aid);
                else if (item.ValueKind == JsonValueKind.String && long.TryParse(item.GetString(), out long aidStr)) ids.Add(aidStr);
            }
            if (ids.Count > 0) spoof.AlbumIds = ids;
        }
        if (elem.TryGetProperty("albums", out var albumsProp) && albumsProp.ValueKind == JsonValueKind.Array)
        {
            var albums = new List<Album>();
            var ids = spoof.AlbumIds ?? new List<long>();
            foreach (var item in albumsProp.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Number && item.TryGetInt64(out long aid))
                {
                    if (!ids.Contains(aid)) ids.Add(aid);
                }
                else if (item.ValueKind == JsonValueKind.String && long.TryParse(item.GetString(), out long aidStr))
                {
                    if (!ids.Contains(aidStr)) ids.Add(aidStr);
                }
                else if (item.ValueKind == JsonValueKind.Object)
                {
                    var alb = new Album();
                    if (item.TryGetProperty("id", out var idProp))
                    {
                        if (idProp.ValueKind == JsonValueKind.Number && idProp.TryGetInt64(out long objId)) alb.Id = objId;
                        else if (idProp.ValueKind == JsonValueKind.String && long.TryParse(idProp.GetString(), out long objIdStr)) alb.Id = objIdStr;
                    }
                    if (item.TryGetProperty("title", out var atProp) && atProp.ValueKind == JsonValueKind.String)
                    {
                        alb.Title = atProp.GetString() ?? string.Empty;
                    }
                    if (item.TryGetProperty("coverUri", out var acProp) && acProp.ValueKind == JsonValueKind.String)
                    {
                        alb.CoverUri = acProp.GetString();
                    }
                    if (item.TryGetProperty("releaseDate", out var ardProp) && ardProp.ValueKind == JsonValueKind.String)
                    {
                        alb.ReleaseDate = ardProp.GetString();
                    }
                    if (item.TryGetProperty("year", out var ayProp) && ayProp.ValueKind == JsonValueKind.Number && ayProp.TryGetInt32(out int yr))
                    {
                        alb.Year = yr;
                    }
                    if (alb.Id > 0 && !ids.Contains(alb.Id)) ids.Add(alb.Id);
                    if (alb.Id > 0 || !string.IsNullOrWhiteSpace(alb.Title))
                    {
                        albums.Add(alb);
                    }
                }
            }
            if (albums.Count > 0) spoof.Albums = albums;
            if (ids.Count > 0) spoof.AlbumIds = ids;
        }

        spoof.IsVirtual = IsVirtualMarkerPresent(elem);
        return spoof;
    }

    private static string Httpsify(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return string.Empty;
        string normalized = url.Contains("://", StringComparison.Ordinal)
            ? url.Trim()
            : "https://" + url.Trim().TrimStart('/');
        return Uri.TryCreate(normalized, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? uri.ToString()
            : string.Empty;
    }

    private static string NormalizeTrackId(string trackId)
    {
        string clean = trackId.Contains(':') ? trackId.Split(':')[0] : trackId;
        return clean.Trim();
    }

    private static TrackSpoof MergeSpoofs(TrackSpoof? primary, TrackSpoof? fallback, string? fallbackAlbumCover)
    {
        return new TrackSpoof
        {
            Title = !string.IsNullOrWhiteSpace(primary?.Title) ? primary.Title : fallback?.Title,
            Version = primary?.Version ?? fallback?.Version,
            DurationMs = (primary?.DurationMs > 0) ? primary.DurationMs : fallback?.DurationMs,
            CoverUri = !string.IsNullOrWhiteSpace(primary?.CoverUri)
                ? primary.CoverUri
                : (!string.IsNullOrWhiteSpace(fallback?.CoverUri) ? fallback.CoverUri : fallbackAlbumCover),
            Artists = (primary?.Artists is { Count: > 0 }) ? primary.Artists : fallback?.Artists,
            AlbumIds = (primary?.AlbumIds is { Count: > 0 }) ? primary.AlbumIds : fallback?.AlbumIds,
            Albums = (primary?.Albums is { Count: > 0 }) ? primary.Albums : fallback?.Albums,
            IsVirtual = (primary?.IsVirtual ?? false) || (fallback?.IsVirtual ?? false)
        };
    }

    public TrackSpoof? GetLocalTrackSpoof(string trackId)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return null;
        string cleanId = NormalizeTrackId(trackId);
        lock (_lock)
        {
            return _localSpoofs.TryGetValue(cleanId, out var spoof) ? spoof : null;
        }
    }

    public string? GetLocalTrackFilePath(string trackId)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return null;
        string cleanId = NormalizeTrackId(trackId);
        lock (_lock)
        {
            if ((_localTracks.TryGetValue(cleanId, out var path) || _localTracks.TryGetValue(trackId, out path)) &&
                File.Exists(path))
            {
                return path;
            }
            return null;
        }
    }

    public bool HasLocalOverride(string trackId)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return false;
        string cleanId = NormalizeTrackId(trackId);
        lock (_lock)
        {
            return _localTracks.ContainsKey(cleanId) ||
                   _localTracks.ContainsKey(trackId) ||
                   _localSpoofs.ContainsKey(cleanId);
        }
    }

    public TrackSpoof? GetTrackSpoof(string trackId)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return null;
        string cleanId = NormalizeTrackId(trackId);

        lock (_lock)
        {
            _localSpoofs.TryGetValue(cleanId, out var localSpoof);

            bool isRemoteExcluded = _remoteExceptions.Contains(cleanId) || _remoteExceptions.Contains(trackId);
            TrackSpoof? remoteSpoof = null;
            string? albumCover = null;

            if (!isRemoteExcluded)
            {
                if (!_trackSpoofs.TryGetValue(cleanId, out remoteSpoof))
                {
                    _trackSpoofs.TryGetValue(trackId, out remoteSpoof);
                }
                if (!_trackToAlbumCover.TryGetValue(cleanId, out albumCover))
                {
                    _trackToAlbumCover.TryGetValue(trackId, out albumCover);
                }
            }

            if (localSpoof == null && remoteSpoof == null && string.IsNullOrEmpty(albumCover))
            {
                return null;
            }

            if (localSpoof == null && string.IsNullOrEmpty(albumCover))
            {
                return remoteSpoof;
            }

            var merged = MergeSpoofs(localSpoof, remoteSpoof, albumCover);
            return merged.HasAnyMetadata ? merged : null;
        }
    }

    public AlbumSpoof? GetAlbumSpoof(long albumId)
    {
        lock (_lock)
        {
            return _albumSpoofs.TryGetValue(albumId, out var spoof) ? spoof : null;
        }
    }

    public ArtistInsertion? GetArtistInsertions(long artistId)
    {
        lock (_lock)
        {
            return _artistInsertions.TryGetValue(artistId, out var insertion) ? insertion : null;
        }
    }

    public bool IsReplaced(string trackId)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return false;
        string cleanId = NormalizeTrackId(trackId);

        lock (_lock)
        {
            if (_localTracks.ContainsKey(cleanId) || _localTracks.ContainsKey(trackId))
            {
                return true;
            }

            if (_remoteExceptions.Contains(cleanId) || _remoteExceptions.Contains(trackId))
            {
                return false;
            }

            return _remoteTracks.ContainsKey(cleanId) || _remoteTracks.ContainsKey(trackId);
        }
    }

    public string? GetReplacementUrl(string trackId)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return null;
        string cleanId = NormalizeTrackId(trackId);

        lock (_lock)
        {
            if ((_localTracks.TryGetValue(cleanId, out var localPath) || _localTracks.TryGetValue(trackId, out localPath)) &&
                File.Exists(localPath))
            {
                return localPath;
            }

            if (_remoteExceptions.Contains(cleanId) || _remoteExceptions.Contains(trackId))
            {
                return null;
            }

            if (_remoteTracks.TryGetValue(cleanId, out var remoteUrl) || _remoteTracks.TryGetValue(trackId, out remoteUrl))
            {
                return remoteUrl;
            }

            return null;
        }
    }

    public Task<bool> ReplaceTrackWithFileAsync(string trackId, string sourceFilePath) =>
        ReplaceTrackAsync(trackId, sourceFilePath, null);

    public async Task<bool> ReplaceTrackAsync(string trackId, string? sourceFilePath, TrackSpoof? localSpoof)
    {
        if (string.IsNullOrWhiteSpace(trackId))
        {
            return false;
        }

        bool hasAudioFile = !string.IsNullOrWhiteSpace(sourceFilePath);
        bool hasSpoof = localSpoof != null && localSpoof.HasAnyMetadata;
        if (!hasAudioFile && !hasSpoof)
        {
            return false;
        }

        string cleanId = NormalizeTrackId(trackId);
        string safeId = new string(cleanId.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').ToArray());
        if (string.IsNullOrWhiteSpace(safeId))
        {
            return false;
        }

        try
        {
            string? copiedAudioPath = null;
            if (hasAudioFile)
            {
                if (!File.Exists(sourceFilePath))
                {
                    return false;
                }

                copiedAudioPath = await Task.Run(() =>
                {
                    string ext = Path.GetExtension(sourceFilePath!);
                    if (string.IsNullOrWhiteSpace(ext)) ext = ".mp3";

                    string fullTracksDir = Path.GetFullPath(_tracksDir);
                    if (!fullTracksDir.EndsWith(Path.DirectorySeparatorChar))
                    {
                        fullTracksDir += Path.DirectorySeparatorChar;
                    }
                    string destFilePath = Path.GetFullPath(Path.Combine(fullTracksDir, $"{safeId}{ext}"));
                    if (!destFilePath.StartsWith(fullTracksDir, StringComparison.OrdinalIgnoreCase))
                    {
                        return (string?)null;
                    }

                    if (!string.Equals(Path.GetFullPath(sourceFilePath!), destFilePath, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Copy(sourceFilePath!, destFilePath, true);
                    }
                    return destFilePath;
                }).ConfigureAwait(false);

                if (string.IsNullOrEmpty(copiedAudioPath))
                {
                    return false;
                }
            }

            TrackSpoof? normalizedSpoof = null;
            if (hasSpoof && localSpoof != null)
            {
                string? coverUri = localSpoof.CoverUri?.Trim();
                if (!string.IsNullOrWhiteSpace(coverUri) &&
                    !coverUri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !coverUri.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    string candidatePath = coverUri;
                    if (Uri.TryCreate(coverUri, UriKind.Absolute, out var fileUri) && fileUri.IsFile)
                    {
                        candidatePath = fileUri.LocalPath;
                    }

                    if (File.Exists(candidatePath))
                    {
                        coverUri = await Task.Run(() =>
                        {
                            string coverExt = Path.GetExtension(candidatePath);
                            if (string.IsNullOrWhiteSpace(coverExt)) coverExt = ".jpg";
                            string fullCoversDir = Path.GetFullPath(_coversDir);
                            if (!fullCoversDir.EndsWith(Path.DirectorySeparatorChar))
                            {
                                fullCoversDir += Path.DirectorySeparatorChar;
                            }
                            string destCover = Path.GetFullPath(Path.Combine(fullCoversDir, $"{safeId}{coverExt}"));
                            if (!destCover.StartsWith(fullCoversDir, StringComparison.OrdinalIgnoreCase))
                            {
                                return candidatePath;
                            }
                            if (!string.Equals(Path.GetFullPath(candidatePath), destCover, StringComparison.OrdinalIgnoreCase))
                            {
                                File.Copy(candidatePath, destCover, true);
                            }
                            return destCover;
                        }).ConfigureAwait(false);
                    }
                }

                normalizedSpoof = new TrackSpoof
                {
                    Title = string.IsNullOrWhiteSpace(localSpoof.Title) ? null : localSpoof.Title.Trim(),
                    Version = string.IsNullOrWhiteSpace(localSpoof.Version) ? null : localSpoof.Version.Trim(),
                    DurationMs = localSpoof.DurationMs > 0 ? localSpoof.DurationMs : null,
                    CoverUri = string.IsNullOrWhiteSpace(coverUri) ? null : coverUri,
                    Artists = localSpoof.Artists?.Where(a => !string.IsNullOrWhiteSpace(a.Name))
                        .Select(a => new Artist { Id = a.Id, Name = a.Name.Trim() })
                        .ToList(),
                    AlbumIds = localSpoof.AlbumIds,
                    Albums = localSpoof.Albums,
                    IsVirtual = localSpoof.IsVirtual
                };
                if (normalizedSpoof.Artists != null && normalizedSpoof.Artists.Count == 0)
                {
                    normalizedSpoof.Artists = null;
                }
            }

            lock (_lock)
            {
                if (!string.IsNullOrEmpty(copiedAudioPath))
                {
                    _localTracks[cleanId] = copiedAudioPath;
                    _remoteExceptions.Remove(cleanId);
                    SaveLocalTracks();
                    SaveExceptions();
                }

                if (normalizedSpoof != null && normalizedSpoof.HasAnyMetadata)
                {
                    _localSpoofs[cleanId] = normalizedSpoof;
                    SaveLocalSpoofs();
                }
            }

            if (!string.IsNullOrEmpty(copiedAudioPath))
            {
                _ = ReportCensorshipAsync(cleanId, replaced: true);
            }

            TrackReplacementChanged?.Invoke(this, cleanId);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[FckCensor] ReplaceTrackAsync error: {ex.Message}");
            return false;
        }
    }

    public Task<bool> RemoveReplacementAsync(string trackId)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return Task.FromResult(false);
        string cleanId = NormalizeTrackId(trackId);

        lock (_lock)
        {
            bool hadLocalAudio = _localTracks.TryGetValue(cleanId, out var path);
            if (hadLocalAudio)
            {
                _localTracks.Remove(cleanId);
                SaveLocalTracks();
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    try { File.Delete(path); } catch { }
                }
            }

            if (_localSpoofs.TryGetValue(cleanId, out var removedSpoof))
            {
                _localSpoofs.Remove(cleanId);
                SaveLocalSpoofs();
                TryDeleteManagedCoverFile(removedSpoof?.CoverUri);
            }

            if (!hadLocalAudio && _remoteTracks.ContainsKey(cleanId))
            {
                _remoteExceptions.Add(cleanId);
                SaveExceptions();
            }
        }

        TrackReplacementChanged?.Invoke(this, cleanId);
        return Task.FromResult(true);
    }

    public async Task ClearLocalDatabaseAsync()
    {
        await Task.Run(() =>
        {
            List<string> filesToDelete;
            lock (_lock)
            {
                filesToDelete = _localTracks.Values.ToList();
                foreach (var spoof in _localSpoofs.Values)
                {
                    if (!string.IsNullOrWhiteSpace(spoof.CoverUri))
                    {
                        filesToDelete.Add(spoof.CoverUri);
                    }
                }

                _localTracks.Clear();
                _localSpoofs.Clear();
                _remoteExceptions.Clear();

                SaveLocalTracks();
                SaveLocalSpoofs();
                SaveExceptions();
            }

            foreach (var f in filesToDelete)
            {
                TryDeleteManagedFile(f);
            }

            TryCleanDirectory(_tracksDir);
            TryCleanDirectory(_coversDir);
        }).ConfigureAwait(false);

        TrackReplacementChanged?.Invoke(this, string.Empty);
    }

    private void TryDeleteManagedCoverFile(string? coverUri)
    {
        if (string.IsNullOrWhiteSpace(coverUri)) return;
        try
        {
            string fullCoversDir = Path.GetFullPath(_coversDir);
            if (!fullCoversDir.EndsWith(Path.DirectorySeparatorChar))
            {
                fullCoversDir += Path.DirectorySeparatorChar;
            }
            string fullPath = Path.GetFullPath(coverUri);
            if (fullPath.StartsWith(fullCoversDir, StringComparison.OrdinalIgnoreCase) && File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
        }
        catch { }
    }

    private void TryDeleteManagedFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        try
        {
            string fullBaseDir = Path.GetFullPath(_baseDir);
            if (!fullBaseDir.EndsWith(Path.DirectorySeparatorChar))
            {
                fullBaseDir += Path.DirectorySeparatorChar;
            }
            string fullPath = Path.GetFullPath(filePath);
            if (fullPath.StartsWith(fullBaseDir, StringComparison.OrdinalIgnoreCase) && File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
        }
        catch { }
    }

    private static void TryCleanDirectory(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                try { File.Delete(file); } catch { }
            }
        }
        catch { }
    }

    private void SaveLocalSpoofs()
    {
        try
        {
            string json = JsonSerializer.Serialize(_localSpoofs, new JsonSerializerOptions { WriteIndented = true });
            TryWriteFileAtomic(_localSpoofsFile, json);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[FckCensor] Save local_spoofs error: {ex.Message}");
        }
    }

    private static void TryWriteFileAtomic(string filePath, string content)
    {
        try
        {
            string tmpPath = filePath + ".tmp";
            File.WriteAllText(tmpPath, content);
            File.Move(tmpPath, filePath, overwrite: true);
        }
        catch { }
    }

    public async Task<bool> ReportCensorshipAsync(string trackId, bool replaced = false)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return false;
        string cleanId = NormalizeTrackId(trackId);
        if (!long.TryParse(cleanId, out long numericId)) return false;

        lock (_lock)
        {
            if (_reportedTracks.Contains(cleanId))
            {
                return true;
            }
        }

        try
        {
            var payload = new SupabaseReportPayload
            {
                TrackId = numericId,
                Replaced = replaced
            };

            string json = JsonSerializer.Serialize(payload);
            using var request = new HttpRequestMessage(HttpMethod.Post, SupabaseApiUrl)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            request.Headers.Add("apikey", SupabaseKey);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", SupabaseKey);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var response = await _httpClient.SendAsync(request, cts.Token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                lock (_lock)
                {
                    if (_reportedTracks.Count < MaxReportedEntries)
                    {
                        _reportedTracks.Add(cleanId);
                        SaveReported();
                    }
                }
                Debug.WriteLine($"[FckCensor] Successfully reported track {cleanId} (replaced: {replaced})");
                return true;
            }
            else
            {
                Debug.WriteLine($"[FckCensor] Report failed with HTTP {response.StatusCode}");
                return false;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[FckCensor] Report error: {ex.Message}");
            return false;
        }
    }

    public bool IsReported(string trackId)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return false;

        lock (_lock)
        {
            return _reportedTracks.Contains(NormalizeTrackId(trackId));
        }
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }

    private void SaveLocalTracks()
    {
        try
        {
            string json = JsonSerializer.Serialize(_localTracks, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_localTracksFile, json);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[FckCensor] Save local_tracks error: {ex.Message}");
        }
    }

    private void SaveExceptions()
    {
        try
        {
            string json = JsonSerializer.Serialize(_remoteExceptions.ToList(), new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_exceptionsFile, json);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[FckCensor] Save exceptions error: {ex.Message}");
        }
    }

    private void SaveReported()
    {
        try
        {
            string json = JsonSerializer.Serialize(_reportedTracks.ToList(), new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_reportedFile, json);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[FckCensor] Save reported error: {ex.Message}");
        }
    }
}
