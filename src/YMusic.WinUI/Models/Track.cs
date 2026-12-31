#nullable enable

using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using YMusic.WinUI.Converters;

namespace YMusic.WinUI.Models;

public sealed partial class Track : ObservableObject
{
    // Called only on freshly deserialized tracks, before UI subscriptions exist.
    // Each occurrence needs its own identity when the menu targets a playlist row.
    internal Track CopyForPlaylist() => (Track)MemberwiseClone();

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(IsCurrentTrack))]
    private bool _isCurrent;

    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isPlaying;

    [JsonIgnore]
    public bool IsCurrentTrack => IsCurrent;

    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isLiked;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(TrackOpacity))]
    [NotifyPropertyChangedFor(nameof(IsDimmed))]
    private bool _isDisliked;

    [JsonIgnore]
    public double TrackOpacity => IsDisliked ? 0.38 : (Available ? 1.0 : 0.45);

    [JsonIgnore]
    public bool IsDimmed => IsDisliked || !Available;

    [JsonIgnore]
    public bool IsActuallyUnreleased =>
        string.IsNullOrWhiteSpace(Error) &&
        (Albums != null && Albums.Count > 0 && Albums.Any(a => a.IsPreSave));

    [JsonIgnore]
    public string UnavailableBadgeText
    {
        get
        {
            if (IsActuallyUnreleased)
            {
                return App.Loc?.CurrentLanguage == "en" ? "UNRELEASED" : "НЕ ВЫШЕЛ";
            }
            return App.Loc?.CurrentLanguage == "en" ? "UNAVAILABLE" : "НЕДОСТУПЕН";
        }
    }

    [JsonIgnore]
    public string UnavailableTooltip
    {
        get
        {
            if (string.Equals(Error, "no-rights", StringComparison.OrdinalIgnoreCase))
            {
                return App.Loc?.CurrentLanguage == "en"
                    ? "Track is unavailable due to rights restrictions"
                    : "Трек недоступен из-за ограничений правообладателя";
            }
            if (!string.IsNullOrWhiteSpace(Error))
            {
                return App.Loc?.CurrentLanguage == "en"
                    ? $"Track is unavailable ({Error})"
                    : $"Трек недоступен ({Error})";
            }
            if (IsActuallyUnreleased)
            {
                return App.Loc?.CurrentLanguage == "en"
                    ? "This track will be available on the album's release day"
                    : "Этот трек станет доступен в день выхода альбома";
            }
            return App.Loc?.CurrentLanguage == "en"
                ? "This track is unavailable in your region or library"
                : "Этот трек недоступен для воспроизведения";
        }
    }

    [JsonIgnore]
    public string UnavailableGlyph
    {
        get
        {
            if (string.Equals(Error, "no-rights", StringComparison.OrdinalIgnoreCase))
            {
                return "\uE897"; // Lock
            }
            if (!string.IsNullOrWhiteSpace(Error))
            {
                return "\uE7BA"; // Warning
            }
            if (IsActuallyUnreleased)
            {
                return "\uE787"; // Calendar
            }
            return "\uE897"; // Lock
        }
    }

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(Available))]
    [NotifyPropertyChangedFor(nameof(TrackOpacity))]
    [NotifyPropertyChangedFor(nameof(IsDimmed))]
    private bool _isReplaced;

    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isAiTrack;

    [ObservableProperty]
    [property: JsonIgnore]
    private int _aiScore;

    [ObservableProperty]
    [property: JsonIgnore]
    private string _aiTooltip = string.Empty;

    [JsonIgnore]
    public string AiBadgeLabel => App.Loc?.CurrentLanguage == "en" ? "AI" : "ИИ";

    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isCached;

    [JsonIgnore]
    public static Func<string, bool>? IsTrackReplacedChecker { get; set; }

    [JsonIgnore]
    public static Func<string, YMusic.WinUI.Services.Interfaces.TrackSpoof?>? TrackSpoofGetter { get; set; }

    [JsonIgnore]
    public static Func<string, bool>? IsTrackCachedChecker { get; set; }

    private string _id = string.Empty;

    [JsonPropertyName("id")]
    [JsonConverter(typeof(StringOrNumberConverter))]
    public string Id
    {
        get => _id;
        set
        {
            if (_id != value)
            {
                _id = value;
                RefreshReplacedStatus();
            }
        }
    }

    [JsonIgnore]
    public string LibraryTrackId
    {
        get
        {
            long albumId = Albums?.FirstOrDefault()?.Id ?? 0;
            return albumId > 0 && !string.IsNullOrWhiteSpace(Id) && !Id.Contains(':')
                ? $"{Id}:{albumId}"
                : Id;
        }
    }

    private YMusic.WinUI.Services.Interfaces.TrackSpoof? _activeSpoof;

    [JsonIgnore]
    public bool IsVirtual => _activeSpoof?.IsVirtual ?? false;

    public void RefreshReplacedStatus()
    {
        if (IsTrackReplacedChecker != null && !string.IsNullOrWhiteSpace(_id))
        {
            IsReplaced = IsTrackReplacedChecker(_id);
        }

        var prevSpoof = _activeSpoof;
        _activeSpoof = (TrackSpoofGetter != null && !string.IsNullOrWhiteSpace(_id))
            ? TrackSpoofGetter(_id)
            : null;

        if (!ReferenceEquals(prevSpoof, _activeSpoof) || _activeSpoof != null || prevSpoof != null)
        {
            _cachedArtistNames = null;
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Version));
            OnPropertyChanged(nameof(FullTitle));
            OnPropertyChanged(nameof(DurationMs));
            OnPropertyChanged(nameof(Duration));
            OnPropertyChanged(nameof(FormattedDuration));
            OnPropertyChanged(nameof(Artists));
            OnPropertyChanged(nameof(ArtistNames));
            OnPropertyChanged(nameof(Albums));
            OnPropertyChanged(nameof(AlbumTitle));
            OnPropertyChanged(nameof(CoverUri));
            OnPropertyChanged(nameof(CoverUrl));
            OnPropertyChanged(nameof(HdCoverUrl));
            OnPropertyChanged(nameof(ThumbnailUrl));
            OnPropertyChanged(nameof(IsVirtual));
        }
    }

    public void RefreshCachedStatus()
    {
        if (IsTrackCachedChecker != null && !string.IsNullOrWhiteSpace(_id))
        {
            IsCached = IsTrackCachedChecker(_id);
        }
    }

    private string _title = string.Empty;

    [JsonPropertyName("title")]
    public string Title
    {
        get => !string.IsNullOrWhiteSpace(_activeSpoof?.Title) ? _activeSpoof.Title : _title;
        set
        {
            if (_title != value)
            {
                _title = value;
                OnPropertyChanged(nameof(Title));
                OnPropertyChanged(nameof(FullTitle));
            }
        }
    }

    private string? _version;

    [JsonPropertyName("version")]
    public string? Version
    {
        get => !string.IsNullOrWhiteSpace(_activeSpoof?.Version) ? _activeSpoof.Version : _version;
        set
        {
            if (_version != value)
            {
                _version = value;
                OnPropertyChanged(nameof(Version));
                OnPropertyChanged(nameof(FullTitle));
            }
        }
    }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("available")]
    public bool Available
    {
        get => _available || IsReplaced;
        set
        {
            if (_available != value)
            {
                _available = value;
                OnPropertyChanged(nameof(Available));
                OnPropertyChanged(nameof(TrackOpacity));
                OnPropertyChanged(nameof(IsDimmed));
            }
        }
    }
    private bool _available = true;

    [JsonPropertyName("lyricsAvailable")]
    public bool LyricsAvailable { get; set; } = false;

    [JsonPropertyName("lyricsInfo")]
    public TrackLyricsInfo? LyricsInfo { get; set; }

    [JsonPropertyName("contentWarning")]
    public string? ContentWarning { get; set; }

    [JsonIgnore]
    public bool HasLyricsOnYandex => LyricsAvailable || (LyricsInfo != null && (LyricsInfo.HasAvailableTextLyrics || LyricsInfo.HasAvailableSyncLyrics));

    private long _durationMs;

    [JsonPropertyName("durationMs")]
    public long DurationMs
    {
        get => (_activeSpoof?.DurationMs is > 0) ? _activeSpoof.DurationMs.Value : _durationMs;
        set
        {
            if (_durationMs != value)
            {
                _durationMs = value;
                OnPropertyChanged(nameof(DurationMs));
                OnPropertyChanged(nameof(Duration));
                OnPropertyChanged(nameof(FormattedDuration));
            }
        }
    }

    private List<Artist> _artists = new();
    private string? _cachedArtistNames;

    [JsonPropertyName("artists")]
    public List<Artist> Artists
    {
        get => (_activeSpoof?.Artists is { Count: > 0 }) ? _activeSpoof.Artists : _artists;
        set
        {
            _artists = value ?? new();
            _cachedArtistNames = null;
            OnPropertyChanged(nameof(Artists));
            OnPropertyChanged(nameof(ArtistNames));
        }
    }

    private List<Album> _albums = new();

    [JsonPropertyName("albums")]
    public List<Album> Albums
    {
        get
        {
            if (_activeSpoof?.Albums is { Count: > 0 })
            {
                return _activeSpoof.Albums;
            }
            if (_albums.Count == 0 && _activeSpoof?.AlbumIds is { Count: > 0 })
            {
                return _activeSpoof.AlbumIds.Select(id => new Album { Id = id }).ToList();
            }
            return _albums;
        }
        set
        {
            _albums = value ?? new();
            OnPropertyChanged(nameof(Albums));
            OnPropertyChanged(nameof(AlbumTitle));
            OnPropertyChanged(nameof(CoverUrl));
            OnPropertyChanged(nameof(HdCoverUrl));
            OnPropertyChanged(nameof(ThumbnailUrl));
        }
    }

    private string? _coverUri;

    [JsonPropertyName("coverUri")]
    public string? CoverUri
    {
        get => !string.IsNullOrWhiteSpace(_activeSpoof?.CoverUri) ? _activeSpoof.CoverUri : _coverUri;
        set
        {
            if (_coverUri != value)
            {
                _coverUri = value;
                OnPropertyChanged(nameof(CoverUri));
                OnPropertyChanged(nameof(CoverUrl));
                OnPropertyChanged(nameof(HdCoverUrl));
                OnPropertyChanged(nameof(ThumbnailUrl));
            }
        }
    }

    [JsonPropertyName("ogImage")]
    public string? OgImage { get; set; }

    [JsonIgnore]
    public string FullTitle => string.IsNullOrWhiteSpace(Version) ? Title : $"{Title} ({Version})";

    [JsonIgnore]
    public string ArtistNames => _cachedArtistNames ??= (Artists.Count > 0
        ? string.Join(", ", Artists.Select(a => a.Name))
        : "Unknown Artist");

    [JsonIgnore]
    public string AlbumTitle => Albums.Count > 0
        ? Albums[0].Title
        : string.Empty;

    [JsonIgnore]
    public TimeSpan Duration => TimeSpan.FromMilliseconds(DurationMs);

    [JsonIgnore]
    public string FormattedDuration
    {
        get
        {
            if (!Available && DurationMs == 0)
            {
                return "--:--";
            }
            return Duration.Hours > 0
                ? Duration.ToString(@"h\:mm\:ss")
                : Duration.ToString(@"m\:ss");
        }
    }

    [JsonIgnore]
    public string FckBadgeTooltip
    {
        get
        {
            var val = App.Loc?["Fck_BadgeTooltip"];
            if (!string.IsNullOrEmpty(val) && val != "Fck_BadgeTooltip") return val;
            return App.Loc?.CurrentLanguage == "en"
                ? "Explicit version restored by FckCensor"
                : "Трек подменен FckCensor (Uncensored)";
        }
    }

    [JsonIgnore]
    public string CachedTooltip
    {
        get
        {
            var val = App.Loc?["Track_CachedTooltip"];
            if (!string.IsNullOrEmpty(val) && val != "Track_CachedTooltip") return val;
            return App.Loc?.CurrentLanguage == "en" ? "Saved in offline cache" : "В офлайн-кэше";
        }
    }

    [JsonIgnore]
    public string MoreOptionsTooltip
    {
        get
        {
            var val = App.Loc?["Track_MoreOptions"];
            if (!string.IsNullOrEmpty(val) && val != "Track_MoreOptions") return val;
            return App.Loc?.CurrentLanguage == "en" ? "More options" : "Ещё действия";
        }
    }

    public void RefreshLocalizedProperties()
    {
        OnPropertyChanged(nameof(FckBadgeTooltip));
        OnPropertyChanged(nameof(CachedTooltip));
        OnPropertyChanged(nameof(MoreOptionsTooltip));
        OnPropertyChanged(nameof(AiBadgeLabel));
        OnPropertyChanged(nameof(UnavailableBadgeText));
        OnPropertyChanged(nameof(UnavailableTooltip));
    }

    [JsonIgnore]
    public string? CoverUrl => GetCoverUrl(200);

    [JsonIgnore]
    public string? HdCoverUrl => GetCoverUrl(800);

    [JsonIgnore]
    public string? ThumbnailUrl => GetCoverUrl(100);

    public string? GetCoverUrl(int size = 200)
    {
        string? raw = CoverUri;
        if (string.IsNullOrWhiteSpace(raw) && Albums.Count > 0)
        {
            raw = Albums[0].CoverUri;
            if (string.IsNullOrWhiteSpace(raw))
            {
                var spoof = Album.AlbumSpoofGetter?.Invoke(Albums[0].Id);
                if (spoof != null && !string.IsNullOrWhiteSpace(spoof.CoverUri))
                {
                    raw = spoof.CoverUri;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(raw) && !string.IsNullOrWhiteSpace(OgImage))
        {
            raw = OgImage;
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string trimmed = raw.Trim();
        if (trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }
        if (Path.IsPathRooted(trimmed) && File.Exists(trimmed))
        {
            return new Uri(trimmed).AbsoluteUri;
        }

        string formatted = trimmed.Replace("%%", $"{size}x{size}");
        if (!formatted.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !formatted.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            formatted = "https://" + formatted;
        }

        return formatted;
    }

    public static bool IsSameTrackId(string? id1, string? id2)
    {
        if (string.IsNullOrWhiteSpace(id1) || string.IsNullOrWhiteSpace(id2))
            return false;

        if (string.Equals(id1, id2, StringComparison.OrdinalIgnoreCase))
            return true;

        ReadOnlySpan<char> s1 = id1.AsSpan();
        int colon1 = s1.IndexOf(':');
        if (colon1 >= 0) s1 = s1[..colon1];

        ReadOnlySpan<char> s2 = id2.AsSpan();
        int colon2 = s2.IndexOf(':');
        if (colon2 >= 0) s2 = s2[..colon2];

        return s1.Equals(s2, StringComparison.OrdinalIgnoreCase);
    }

    [JsonPropertyName("r128")]
    public R128Info? R128 { get; set; }
}

public sealed class R128Info
{
    [JsonPropertyName("i")]
    public double? I { get; set; }

    [JsonPropertyName("tp")]
    public double? Tp { get; set; }
}

