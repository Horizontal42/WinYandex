#nullable enable

using System;
using System.Collections.ObjectModel;
using System.IO;
using YMusic.WinUI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI.ViewModels;

public sealed partial class SearchViewModel : BaseViewModel
{
    private readonly IYandexMusicService _musicService;
    private readonly IAudioPlayerService _audioPlayer;
    private readonly INavigationService _navigationService;
    private readonly ITrackPlaybackCoordinator _trackCoordinator;

    private DispatcherQueueTimer? _debounceTimer;
    private DispatcherQueueTimer? _commitHistoryTimer;
    private CancellationTokenSource? _searchCts;
    private readonly SearchHistoryStore _history = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YMusic"));
    private long _historyUser;
    private int _accountGeneration;
    private sealed record PresaveCache(PresavesResult Result, long ExpiresAt);
    private readonly object _presaveLock = new();
    private PresaveCache? _presaves;
    private int _presaveVersion;

    private int _tracksCurrentPage;
    private bool _hasMoreTracks;
    private string? _resultsQuery;
    private int _loadMoreRequestId;

    public BulkObservableCollection<Track> Tracks { get; } = new();
    public ObservableCollection<Track> TopTracks { get; } = new();
    public BulkObservableCollection<Artist> Artists { get; } = new();
    public BulkObservableCollection<Album> Albums { get; } = new();
    public BulkObservableCollection<Playlist> Playlists { get; } = new();
    public ObservableCollection<string> RecentQueries { get; } = new();
    public ObservableCollection<string> SuggestionChips { get; } = new();

    [ObservableProperty]
    private bool _hasRecentQueries;

    public string PageTitle => GetLoc("Search_Title", Loc?.CurrentLanguage == "en" ? "Search" : "Поиск");
    public string SearchPlaceholder => Loc?.CurrentLanguage == "en" 
        ? "What do you want to listen to? (Tracks, artists, albums, playlists)" 
        : "Что хотите послушать? (Треки, артисты, альбомы, плейлисты)";
    public string ClearSearchTooltip => Loc?.CurrentLanguage == "en" ? "Clear search" : "Очистить поиск";
    public string RecentSearchesTitle => GetLoc("Search_History", Loc?.CurrentLanguage == "en" ? "Recent Searches" : "История поиска");
    public string ClearHistoryText => GetLoc("Search_ClearHistory", Loc?.CurrentLanguage == "en" ? "Clear history" : "Очистить историю");
    public string PopularGenresTitle => GetLoc("Search_PopularGenres", Loc?.CurrentLanguage == "en" ? "Explore Popular Genres & Tags" : "Популярные жанры и теги");
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoResultsTitle))]
    [NotifyPropertyChangedFor(nameof(NoResultsSubtitle))]
    private bool _searchFailed;

    private void ReportSearchFailure(CancellationToken token) => RunOnUi(() =>
    {
        if (token.IsCancellationRequested || HasResults) return;
        SearchFailed = true;
        HasSearched = true;
    });

    public string RetryText => Loc?.CurrentLanguage == "en" ? "Retry" : "Повторить";
    public string NoResultsTitle => SearchFailed
        ? (Loc?.CurrentLanguage == "en" ? "Search unavailable" : "Поиск недоступен")
        : Loc?.CurrentLanguage == "en" ? "No results found" : "Ничего не нашлось";
    public string NoResultsSubtitle => SearchFailed
        ? (Loc?.CurrentLanguage == "en" ? "Check your connection and try again." : "Проверьте подключение и повторите поиск.")
        : Loc?.CurrentLanguage == "en" ? "Please check your spelling or try searching with different keywords." : "Проверьте написание или попробуйте изменить поисковый запрос.";
    public string BestResultTitle => Loc?.CurrentLanguage == "en" ? "Best Result" : "Лучший результат";
    public string SongsTitle => Loc?.CurrentLanguage == "en" ? "Songs" : "Треки";
    public string SeeAllSongsText => Loc?.CurrentLanguage == "en" ? "See all songs >" : "Смотреть все треки >";
    public string ArtistsTitle => Loc?.CurrentLanguage == "en" ? "Artists" : "Артисты";
    public string SeeAllArtistsText => Loc?.CurrentLanguage == "en" ? "See all artists >" : "Смотреть всех артистов >";
    public string ArtistSubtitleText => Loc?.CurrentLanguage == "en" ? "Artist" : "Артист";
    public string AlbumsTitle => Loc?.CurrentLanguage == "en" ? "Albums" : "Альбомы";
    public string SeeAllAlbumsText => Loc?.CurrentLanguage == "en" ? "See all albums >" : "Смотреть все альбомы >";
    public string PlaylistsTitle => Loc?.CurrentLanguage == "en" ? "Playlists" : "Плейлисты";
    public string SeeAllPlaylistsText => Loc?.CurrentLanguage == "en" ? "See all playlists >" : "Смотреть все плейлисты >";
    public string LoadMoreTracksText => Loc?.CurrentLanguage == "en" ? "Load More Tracks" : "Загрузить больше треков";

    private void UpdateSuggestionChips()
    {
        SuggestionChips.Clear();
        bool isEn = Loc?.CurrentLanguage == "en";
        var genres = isEn
            ? new[] { "Rock", "Pop", "Hip-Hop", "Electronic", "Metal", "Indie", "Soundtracks", "Jazz", "Classical", "Lo-Fi", "Phonk", "Anime" }
            : new[] { "Рок", "Поп", "Хип-хоп", "Электроника", "Метал", "Инди", "Саундтреки", "Джаз", "Классика", "Лоу-фай", "Фонк", "Аниме" };
        foreach (var g in genres)
        {
            SuggestionChips.Add(g);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSuggestions))]
    [NotifyPropertyChangedFor(nameof(HasQuery))]
    private string _query = string.Empty;

    public bool HasQuery => !string.IsNullOrWhiteSpace(Query);
    public bool ShowSuggestions => string.IsNullOrWhiteSpace(Query);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoResults))]
    private bool _isSearching;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoResults))]
    private bool _hasSearched;

    [ObservableProperty]
    private SearchBestResult? _bestResult;

    public ObservableCollection<SearchPreviewCoverItem> VisiblePreviewCovers { get; } = new();
    private readonly List<SearchPreviewCoverItem> _allBestResultPreviewCovers = new();
    private int _lastMaxIcons = 6;

    [ObservableProperty]
    private bool _hasBestResultPreviewCovers;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllTab))]
    [NotifyPropertyChangedFor(nameof(IsTracksTab))]
    [NotifyPropertyChangedFor(nameof(IsArtistsTab))]
    [NotifyPropertyChangedFor(nameof(IsAlbumsTab))]
    [NotifyPropertyChangedFor(nameof(IsPlaylistsTab))]
    private int _selectedTabIndex; // 0: All, 1: Tracks, 2: Artists, 3: Albums, 4: Playlists

    public bool IsAllTab => SelectedTabIndex == 0;
    public bool IsTracksTab => SelectedTabIndex == 1;
    public bool IsArtistsTab => SelectedTabIndex == 2;
    public bool IsAlbumsTab => SelectedTabIndex == 3;
    public bool IsPlaylistsTab => SelectedTabIndex == 4;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TracksTabHeader))]
    private int _tracksTotal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ArtistsTabHeader))]
    private int _artistsTotal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AlbumsTabHeader))]
    private int _albumsTotal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlaylistsTabHeader))]
    private int _playlistsTotal;

    [ObservableProperty]
    private bool _isLoadingMoreTracks;

    private string GetLoc(string key, string fallback)
    {
        var val = Loc?[key];
        return (!string.IsNullOrEmpty(val) && val != key) ? val : fallback;
    }

    public string AllTabHeader => GetLoc("Search_Tab_All", "Все");
    public string TracksTabHeader => TracksTotal > 0 ? $"{GetLoc("Search_Tab_Tracks", "Треки")} ({TracksTotal:N0})" : GetLoc("Search_Tab_Tracks", "Треки");
    public string ArtistsTabHeader => ArtistsTotal > 0 ? $"{GetLoc("Search_Tab_Artists", "Артисты")} ({ArtistsTotal:N0})" : GetLoc("Search_Tab_Artists", "Артисты");
    public string AlbumsTabHeader => AlbumsTotal > 0 ? $"{GetLoc("Search_Tab_Albums", "Альбомы")} ({AlbumsTotal:N0})" : GetLoc("Search_Tab_Albums", "Альбомы");
    public string PlaylistsTabHeader => PlaylistsTotal > 0 ? $"{GetLoc("Search_Tab_Playlists", "Плейлисты")} ({PlaylistsTotal:N0})" : GetLoc("Search_Tab_Playlists", "Плейлисты");

    protected override void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(SearchPlaceholder));
        OnPropertyChanged(nameof(ClearSearchTooltip));
        OnPropertyChanged(nameof(RecentSearchesTitle));
        OnPropertyChanged(nameof(ClearHistoryText));
        OnPropertyChanged(nameof(PopularGenresTitle));
        OnPropertyChanged(nameof(AllTabHeader));
        OnPropertyChanged(nameof(TracksTabHeader));
        OnPropertyChanged(nameof(ArtistsTabHeader));
        OnPropertyChanged(nameof(AlbumsTabHeader));
        OnPropertyChanged(nameof(PlaylistsTabHeader));
        OnPropertyChanged(nameof(RetryText));
        OnPropertyChanged(nameof(NoResultsTitle));
        OnPropertyChanged(nameof(NoResultsSubtitle));
        OnPropertyChanged(nameof(BestResultTitle));
        OnPropertyChanged(nameof(SongsTitle));
        OnPropertyChanged(nameof(SeeAllSongsText));
        OnPropertyChanged(nameof(ArtistsTitle));
        OnPropertyChanged(nameof(SeeAllArtistsText));
        OnPropertyChanged(nameof(ArtistSubtitleText));
        OnPropertyChanged(nameof(AlbumsTitle));
        OnPropertyChanged(nameof(SeeAllAlbumsText));
        OnPropertyChanged(nameof(PlaylistsTitle));
        OnPropertyChanged(nameof(SeeAllPlaylistsText));
        OnPropertyChanged(nameof(LoadMoreTracksText));
        foreach (var t in Tracks) t.RefreshLocalizedProperties();
        foreach (var t in TopTracks) t.RefreshLocalizedProperties();
        foreach (var a in Albums) a.RefreshLocalizedProperties();
        UpdateSuggestionChips();
    }

    public bool HasResults => BestResult != null || Tracks.Count > 0 || Artists.Count > 0 || Albums.Count > 0 || Playlists.Count > 0;
    public bool ShowNoResults => HasSearched && !IsSearching && !HasResults && !string.IsNullOrWhiteSpace(Query);

    public SearchViewModel(
        IYandexMusicService musicService,
        IAudioPlayerService audioPlayer,
        INavigationService navigationService,
        ITrackPlaybackCoordinator trackCoordinator)
    {
        _musicService = musicService;
        _audioPlayer = audioPlayer;
        _navigationService = navigationService;
        _trackCoordinator = trackCoordinator;

        _trackCoordinator.Register(Tracks);
        _trackCoordinator.Register(TopTracks);

        _musicService.AlbumLikeChanged += (_, _) => InvalidatePresaves();
        UpdateSuggestionChips();

        var dispatcher = App.MainDispatcherQueue;
        if (dispatcher != null)
        {
            _debounceTimer = dispatcher.CreateTimer();
            _debounceTimer.Interval = TimeSpan.FromMilliseconds(240);
            _debounceTimer.Tick += (s, e) =>
            {
                _debounceTimer.Stop();
                if (!string.IsNullOrWhiteSpace(Query))
                {
                    _ = PerformSearchAsync(Query.Trim(), isLiveDebounce: true);
                }
            };

            _commitHistoryTimer = dispatcher.CreateTimer();
            _commitHistoryTimer.Interval = TimeSpan.FromMilliseconds(1400);
            _commitHistoryTimer.Tick += (s, e) =>
            {
                _commitHistoryTimer.Stop();
                if (!string.IsNullOrWhiteSpace(Query) && Query.Trim().Length >= 2 && HasResults)
                {
                    AddRecentQuery(Query.Trim());
                }
            };
        }
    }

    partial void OnQueryChanged(string value)
    {
        _commitHistoryTimer?.Stop();
        _searchCts?.Cancel();
        SearchFailed = false;
        _loadMoreRequestId++;
        IsLoadingMoreTracks = false;
        IsSearching = false;
        HasSearched = false;
        if (string.IsNullOrWhiteSpace(value))
        {
            _debounceTimer?.Stop();
            _searchCts?.Cancel();
            ResetResults();
            HasSearched = false;
            IsSearching = false;
            return;
        }

        _debounceTimer?.Stop();
        _debounceTimer?.Start();
    }

    public void SetQueryAndSearch(string newQuery)
    {
        _debounceTimer?.Stop();
        _commitHistoryTimer?.Stop();
        Query = newQuery;
        // Assigning Query starts the live-search timer; this search runs immediately.
        _debounceTimer?.Stop();
        if (!string.IsNullOrWhiteSpace(newQuery))
        {
            _ = PerformSearchAsync(newQuery.Trim(), isLiveDebounce: false);
        }
    }

    [RelayCommand]
    public void ClearQuery()
    {
        Query = string.Empty;
    }

    [RelayCommand]
    public void SelectTab(int index)
    {
        if (SelectedTabIndex != index)
        {
            SelectedTabIndex = index;
        }
    }

    [RelayCommand]
    public async Task SearchAsync()
    {
        _debounceTimer?.Stop();
        _commitHistoryTimer?.Stop();
        if (!string.IsNullOrWhiteSpace(Query))
        {
            await PerformSearchAsync(Query.Trim(), isLiveDebounce: false);
        }
    }

    [RelayCommand]
    public void UseSuggestionChip(string chip)
    {
        SetQueryAndSearch(chip);
    }

    [RelayCommand]
    public void UseRecentQuery(string recent)
    {
        SetQueryAndSearch(recent);
    }

    public async Task PerformSearchAsync(string text, bool isLiveDebounce = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var token = cts.Token;

        SearchFailed = false;
        HasSearched = false;
        ResetResults();
        IsSearching = true;

        try
        {
            var result = await _musicService.SearchAsync(text, "all", 0, token).ConfigureAwait(false);
            if (token.IsCancellationRequested) return;

            if (result == null)
            {
                ReportSearchFailure(token);
                return;
            }

            // The preview and upcoming releases need the same artist data.
            var bestArtist = result.Best?.Type == "artist" ? result.Best.Artist : null;
            var bestBrief = bestArtist == null ? null : _musicService.GetArtistBriefInfoAsync(bestArtist.Id, token);

            RunOnUi(() =>
            {
                if (token.IsCancellationRequested) return;

                IsSearching = false;
                _resultsQuery = text;
                HasSearched = true;

                if (result != null)
                {
                    BestResult = result?.Best;

                    TracksTotal = result?.Tracks?.Total ?? 0;
                    ArtistsTotal = result?.Artists?.Total ?? 0;
                    AlbumsTotal = result?.Albums?.Total ?? 0;
                    PlaylistsTotal = result?.Playlists?.Total ?? 0;

                    if (result?.Tracks?.Results != null)
                    {
                        foreach (var track in result.Tracks.Results)
                        {
                            Tracks.Add(track);
                        }

                        foreach (var track in Tracks.Take(5))
                        {
                            TopTracks.Add(track);
                        }
                    }

                    if (result?.Artists?.Results != null)
                    {
                        foreach (var artist in result.Artists.Results)
                        {
                            Artists.Add(artist);
                        }
                    }

                    if (result?.Albums?.Results != null)
                    {
                        foreach (var album in result.Albums.Results)
                        {
                            Albums.Add(album);
                        }
                    }

                    if (result?.Playlists?.Results != null)
                    {
                        foreach (var playlist in result.Playlists.Results)
                        {
                            Playlists.Add(playlist);
                        }
                    }

                    _tracksCurrentPage = 0;
                    _hasMoreTracks = Tracks.Count < TracksTotal;

                    _allBestResultPreviewCovers.Clear();
                    VisiblePreviewCovers.Clear();
                    HasBestResultPreviewCovers = false;

                    if (result?.Best?.Type == "artist" && result.Best.Artist != null)
                    {
                        long artistId = result.Best.Artist.Id;
                        var seenCovers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                        if (result.Albums?.Results != null)
                        {
                            foreach (var album in result.Albums.Results)
                            {
                                if (album.Artists.Any(a => a.Id == artistId) && !string.IsNullOrWhiteSpace(album.CoverUrl))
                                {
                                    if (seenCovers.Add(album.CoverUrl))
                                    {
                                        _allBestResultPreviewCovers.Add(new SearchPreviewCoverItem
                                        {
                                            CoverUrl = album.CoverUrl,
                                            Title = album.Title
                                        });
                                    }
                                }
                            }
                        }

                        if (result.Tracks?.Results != null)
                        {
                            foreach (var track in result.Tracks.Results)
                            {
                                if (track.Artists.Any(a => a.Id == artistId) && !string.IsNullOrWhiteSpace(track.CoverUrl))
                                {
                                    if (seenCovers.Add(track.CoverUrl))
                                    {
                                        _allBestResultPreviewCovers.Add(new SearchPreviewCoverItem
                                        {
                                            CoverUrl = track.CoverUrl,
                                            Title = track.FullTitle
                                        });
                                    }
                                }
                            }
                        }

                        UpdateVisiblePreviewCovers(_lastMaxIcons);

                        if (bestBrief != null) _ = LoadArtistBriefPreviewCoversAsync(artistId, bestBrief, token);
                    }
                }

                OnPropertyChanged(nameof(HasResults));
                OnPropertyChanged(nameof(ShowNoResults));

                if (!isLiveDebounce)
                {
                    _commitHistoryTimer?.Stop();
                    AddRecentQuery(text);
                }
                else if (HasResults && text.Trim().Length >= 2)
                {
                    _commitHistoryTimer?.Stop();
                    _commitHistoryTimer?.Start();
                }
            });

            // Find matching upcoming / pre-save albums (since Yandex API search does not index unreleased releases)
            var matchingUpcomingAlbums = new List<Album>();
            var seenUpcomingIds = new HashSet<long>();

            void TryAddUpcomingAlbum(Album? album)
            {
                if (album == null || !seenUpcomingIds.Add(album.Id)) return;

                bool matchesTitle = !string.IsNullOrWhiteSpace(album.Title) &&
                    (album.Title.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                     text.IndexOf(album.Title, StringComparison.OrdinalIgnoreCase) >= 0);

                bool matchesArtist = album.Artists != null && album.Artists.Any(a =>
                    !string.IsNullOrWhiteSpace(a.Name) &&
                    (a.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                     text.IndexOf(a.Name, StringComparison.OrdinalIgnoreCase) >= 0));

                if (matchesTitle || matchesArtist)
                {
                    album.IsPreorder = true;
                    album.IsLiked = _musicService.IsAlbumLiked(album.Id) || _musicService.IsAlbumPresaved(album.Id);
                    matchingUpcomingAlbums.Add(album);
                }
            }

            // 1. Check known upcoming albums cache
            foreach (var alb in _musicService.GetKnownUpcomingAlbums())
            {
                TryAddUpcomingAlbum(alb);
            }

            // 2. Check user's presaved albums
            try
            {
                var presaves = await GetSearchPresavesAsync(token).ConfigureAwait(false);
                if (presaves?.UpcomingAlbums != null)
                {
                    foreach (var alb in presaves.UpcomingAlbums)
                    {
                        TryAddUpcomingAlbum(alb);
                    }
                }
            }
            catch { }

            // 3. If search result contains artists, check their brief-info for upcoming albums (in parallel)
            var candidateArtists = new List<Artist>();
            var candidateIds = new HashSet<long>();
            if (result?.Best?.Type == "artist" && result.Best.Artist != null && candidateIds.Add(result.Best.Artist.Id))
            {
                candidateArtists.Add(result.Best.Artist);
            }
            if (result?.Artists?.Results != null)
            {
                foreach (var a in result.Artists.Results.Take(3))
                {
                    if (candidateIds.Add(a.Id)) candidateArtists.Add(a);
                }
            }

            if (candidateArtists.Count > 0 && !token.IsCancellationRequested)
            {
                var briefTasks = candidateArtists.Select(async artist =>
                {
                    try
                    {
                        var request = bestBrief != null && artist.Id == bestArtist?.Id
                            ? bestBrief : _musicService.GetArtistBriefInfoAsync(artist.Id, token);
                        return await request.ConfigureAwait(false);
                    }
                    catch { return null; }
                }).ToList();
                var briefs = await Task.WhenAll(briefTasks).ConfigureAwait(false);
                foreach (var brief in briefs)
                {
                    if (brief?.UpcomingAlbum != null)
                    {
                        TryAddUpcomingAlbum(brief.UpcomingAlbum);
                    }
                    if (brief?.UpcomingAlbums != null)
                    {
                        foreach (var ua in brief.UpcomingAlbums)
                        {
                            TryAddUpcomingAlbum(ua);
                        }
                    }
                }
            }

            if (token.IsCancellationRequested || matchingUpcomingAlbums.Count == 0) return;
            RunOnUi(() =>
            {
                if (token.IsCancellationRequested) return;
                var existingAlbumIds = new HashSet<long>(Albums.Select(a => a.Id));
                // Add matching pre-save albums to Albums collection!
                foreach (var upcomingAlbum in matchingUpcomingAlbums)
                {
                    if (existingAlbumIds.Add(upcomingAlbum.Id))
                    {
                        AlbumsTotal++;
                        bool isCloseTitleMatch = !string.IsNullOrWhiteSpace(upcomingAlbum.Title) &&
                            (string.Equals(upcomingAlbum.Title, text, StringComparison.OrdinalIgnoreCase) ||
                             upcomingAlbum.Title.StartsWith(text, StringComparison.OrdinalIgnoreCase) ||
                             text.IndexOf(upcomingAlbum.Title, StringComparison.OrdinalIgnoreCase) >= 0);
                        if (isCloseTitleMatch)
                        {
                            Albums.Insert(0, upcomingAlbum);
                        }
                        else
                        {
                            Albums.Add(upcomingAlbum);
                        }
                    }
                }
                // If user searched directly for an album title that matches an upcoming album,
                // and BestResult is not an artist, make the upcoming album the Best Result!
                var bestUpcomingMatch = matchingUpcomingAlbums.FirstOrDefault(ua =>
                    !string.IsNullOrWhiteSpace(ua.Title) &&
                    (string.Equals(ua.Title, text, StringComparison.OrdinalIgnoreCase) ||
                     ua.Title.StartsWith(text, StringComparison.OrdinalIgnoreCase) ||
                     text.IndexOf(ua.Title, StringComparison.OrdinalIgnoreCase) >= 0));
                if (bestUpcomingMatch != null && (BestResult == null || BestResult.Type != "artist"))
                {
                    BestResult = new SearchBestResult
                    {
                        Type = "album",
                        Album = bestUpcomingMatch,
                        Text = text
                    };
                }
                OnPropertyChanged(nameof(HasResults));
                OnPropertyChanged(nameof(ShowNoResults));
            });
        }
        catch (OperationCanceledException)
        {
            // Ignored, user typed further
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) ReportSearchFailure(token);
            System.Diagnostics.Debug.WriteLine($"[Search Error] {ex.Message}");
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                RunOnUi(() =>
                {
                    if (!token.IsCancellationRequested) IsSearching = false;
                });
            }
        }
    }

    [RelayCommand]
    public async Task LoadMoreTracksAsync()
    {
        var currentCts = _searchCts;
        CancellationToken token;
        try
        {
            if (IsLoadingMoreTracks || IsSearching || !_hasMoreTracks ||
                string.IsNullOrWhiteSpace(Query) || _resultsQuery != Query.Trim() ||
                currentCts == null || currentCts.IsCancellationRequested) return;
            token = currentCts.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        var requestId = ++_loadMoreRequestId;
        var query = _resultsQuery;
        IsLoadingMoreTracks = true;
        try
        {
            int nextPage = _tracksCurrentPage + 1;
            var result = await _musicService.SearchAsync(query, "track", nextPage, token).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (token.IsCancellationRequested || requestId != _loadMoreRequestId) return;
                if (result?.Tracks?.Results != null && result.Tracks.Results.Count > 0)
                {
                    var existing = new HashSet<string>(Tracks.Select(t => t.Id), StringComparer.OrdinalIgnoreCase);
                    var added = result.Tracks.Results.Where(t => existing.Add(t.Id)).ToList();
                    if (added.Count > 0)
                    {
                        var combined = new List<Track>(Tracks.Count + added.Count);
                        combined.AddRange(Tracks);
                        combined.AddRange(added);
                        Tracks.ReplaceAll(combined);
                        _trackCoordinator.Sync(Tracks);
                    }
                    _tracksCurrentPage = nextPage;
                    _hasMoreTracks = Tracks.Count < TracksTotal;
                }
                else
                {
                    _hasMoreTracks = false;
                }
            });
        }
        catch (OperationCanceledException)
        {
            // The query changed while the next page was loading.
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[LoadMoreTracks Warning] {ex.Message}");
        }
        finally
        {
            RunOnUi(() =>
            {
                if (requestId == _loadMoreRequestId) IsLoadingMoreTracks = false;
            });
        }
    }

    [RelayCommand]
    public async Task PlayTrackAsync(Track? track)
    {
        if (track == null) return;
        if (!track.Available)
        {
            App.GetService<PlayerBarViewModel>()?.ShowToast(track.UnavailableTooltip);
            return;
        }
        if (Track.IsSameTrackId(track.Id, _audioPlayer.CurrentTrack?.Id))
        {
            if (_audioPlayer.IsPlaying)
            {
                _audioPlayer.Pause();
            }
            else
            {
                _audioPlayer.Play();
            }
            return;
        }
        AddRecentQuery(Query);
        _audioPlayer.CurrentPlaybackMode = PlaybackMode.Custom;
        await _audioPlayer.PlayTrackAsync(track, Tracks.ToList()).ConfigureAwait(false);
    }

    [RelayCommand]
    public async Task ToggleLikeTrackAsync(Track? track)
    {
        if (track == null) return;

        bool newLikedState = !track.IsLiked;
        bool saved = newLikedState
            ? await _musicService.LikeTrackAsync(track.LibraryTrackId)
            : await _musicService.UnlikeTrackAsync(track.LibraryTrackId);
        if (saved)
        {
            track.IsLiked = newLikedState;
        }
    }

    [RelayCommand]
    public async Task OpenArtistAsync(Artist? artist)
    {
        if (artist == null) return;
        AddRecentQuery(Query);
        await _navigationService.NavigateToArtistAsync(artist);
    }

    [RelayCommand]
    public async Task OpenAlbumAsync(Album? album)
    {
        if (album == null) return;
        AddRecentQuery(Query);
        await _navigationService.NavigateToAlbumAsync(album);
    }

    [RelayCommand]
    public async Task OpenPlaylistAsync(Playlist? playlist)
    {
        if (playlist == null) return;
        AddRecentQuery(Query);
        await _navigationService.NavigateToPlaylistAsync(playlist);
    }

    [RelayCommand]
    public async Task PlayBestResultAsync()
    {
        if (BestResult == null) return;
        AddRecentQuery(Query);

        switch (BestResult.Type)
        {
            case "track" when BestResult.Track != null:
                await PlayTrackAsync(BestResult.Track);
                break;
            case "artist" when BestResult.Artist != null:
                await _navigationService.NavigateToArtistAsync(BestResult.Artist);
                break;
            case "album" when BestResult.Album != null:
                await OpenAlbumAsync(BestResult.Album);
                break;
            case "playlist" when BestResult.Playlist != null:
                await OpenPlaylistAsync(BestResult.Playlist);
                break;
        }
    }

    private void ResetResults()
    {
        _resultsQuery = null;
        Tracks.Clear();
        TopTracks.Clear();
        Artists.Clear();
        Albums.Clear();
        Playlists.Clear();
        BestResult = null;
        _allBestResultPreviewCovers.Clear();
        VisiblePreviewCovers.Clear();
        HasBestResultPreviewCovers = false;
        TracksTotal = 0;
        ArtistsTotal = 0;
        AlbumsTotal = 0;
        PlaylistsTotal = 0;
        _tracksCurrentPage = 0;
        _hasMoreTracks = false;
        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(ShowNoResults));
    }

    public void UpdateVisiblePreviewCovers(int maxIcons)
    {
        if (maxIcons <= 0) maxIcons = 1;
        _lastMaxIcons = maxIcons;

        var toShow = _allBestResultPreviewCovers.Take(maxIcons).ToList();
        if (!VisiblePreviewCovers.SequenceEqual(toShow))
        {
            VisiblePreviewCovers.Clear();
            foreach (var item in toShow)
            {
                VisiblePreviewCovers.Add(item);
            }
        }

        HasBestResultPreviewCovers = VisiblePreviewCovers.Count > 0;
    }

    private async Task LoadArtistBriefPreviewCoversAsync(long artistId, Task<ArtistBriefInfoResult?> request, CancellationToken cancellationToken)
    {
        try
        {
            var brief = await request.ConfigureAwait(false);
            if (brief == null || cancellationToken.IsCancellationRequested) return;

            RunOnUi(() =>
            {
                if (cancellationToken.IsCancellationRequested ||
                    BestResult?.Type != "artist" || BestResult.Artist?.Id != artistId) return;

                var seenCovers = new HashSet<string>(_allBestResultPreviewCovers.Select(p => p.CoverUrl ?? string.Empty), StringComparer.OrdinalIgnoreCase);
                bool addedNew = false;

                if (brief.PopularTracks != null)
                {
                    foreach (var track in brief.PopularTracks)
                    {
                        if (!string.IsNullOrWhiteSpace(track.CoverUrl) && seenCovers.Add(track.CoverUrl))
                        {
                            _allBestResultPreviewCovers.Add(new SearchPreviewCoverItem
                            {
                                CoverUrl = track.CoverUrl,
                                Title = track.FullTitle
                            });
                            addedNew = true;
                        }
                    }
                }

                if (brief.Albums != null)
                {
                    foreach (var album in brief.Albums)
                    {
                        if (!string.IsNullOrWhiteSpace(album.CoverUrl) && seenCovers.Add(album.CoverUrl))
                        {
                            _allBestResultPreviewCovers.Add(new SearchPreviewCoverItem
                            {
                                CoverUrl = album.CoverUrl,
                                Title = album.Title
                            });
                            addedNew = true;
                        }
                    }
                }

                if (addedNew)
                {
                    UpdateVisiblePreviewCovers(_lastMaxIcons);
                }
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SearchViewModel] LoadArtistBriefPreviewCovers warning: {ex.Message}");
        }
    }

    public void AddRecentQuery(string? q)
    {
        if (string.IsNullOrWhiteSpace(q)) return;
        q = q.Trim();
        if (q.Length < 2) return;

        int generation = _accountGeneration;
        RunOnUi(() =>
        {
            if (_historyUser <= 0 || generation != _accountGeneration) return;
            // If the latest query was an incomplete prefix of the new one (e.g. "que" before "queen"), replace it
            if (RecentQueries.Count > 0 && q.StartsWith(RecentQueries[0], StringComparison.OrdinalIgnoreCase))
            {
                RecentQueries.RemoveAt(0);
            }

            for (int i = RecentQueries.Count - 1; i >= 0; i--)
            {
                if (string.Equals(RecentQueries[i], q, StringComparison.OrdinalIgnoreCase))
                {
                    RecentQueries.RemoveAt(i);
                }
            }

            RecentQueries.Insert(0, q);
            while (RecentQueries.Count > 15)
            {
                RecentQueries.RemoveAt(RecentQueries.Count - 1);
            }

            HasRecentQueries = RecentQueries.Count > 0;
            SaveRecentQueries();
        });
    }

    [RelayCommand]
    public void RemoveRecentQuery(string? q)
    {
        if (string.IsNullOrWhiteSpace(q)) return;
        q = q.Trim();

        int generation = _accountGeneration;
        RunOnUi(() =>
        {
            if (_historyUser <= 0 || generation != _accountGeneration) return;
            for (int i = RecentQueries.Count - 1; i >= 0; i--)
            {
                if (string.Equals(RecentQueries[i], q, StringComparison.OrdinalIgnoreCase))
                {
                    RecentQueries.RemoveAt(i);
                }
            }

            HasRecentQueries = RecentQueries.Count > 0;
            SaveRecentQueries();
        });
    }

    [RelayCommand]
    public void ClearRecentQueries()
    {
        int generation = _accountGeneration;
        RunOnUi(() =>
        {
            if (_historyUser <= 0 || generation != _accountGeneration) return;
            RecentQueries.Clear();
            HasRecentQueries = false;
            SaveRecentQueries();
        });
    }

    public void SwitchAccount(string? userId)
    {
        _debounceTimer?.Stop();
        _commitHistoryTimer?.Stop();
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        _accountGeneration++;
        InvalidatePresaves();
        Query = string.Empty;
        IsSearching = HasSearched = SearchFailed = IsLoadingMoreTracks = false;
        ResetResults();
        RecentQueries.Clear();
        _historyUser = long.TryParse(userId, out long id) && id > 0 ? id : 0;
        foreach (var query in _history.Load(_historyUser)) RecentQueries.Add(query);
        HasRecentQueries = RecentQueries.Count > 0;
    }

    private void SaveRecentQueries() => _ = _history.SaveAsync(_historyUser, RecentQueries);

    internal void FlushHistory() => _history.Flush();

    private void InvalidatePresaves()
    {
        lock (_presaveLock)
        {
            _presaveVersion++;
            _presaves = null;
        }
    }

    private async Task<PresavesResult?> GetSearchPresavesAsync(CancellationToken token)
    {
        int version;
        lock (_presaveLock)
        {
            version = _presaveVersion;
            if (_presaves != null && _presaves.ExpiresAt > Environment.TickCount64)
                return _presaves.Result;
        }

        var result = await _musicService.GetPresavesAsync(token).ConfigureAwait(false);
        lock (_presaveLock)
        {
            if (result != null && !token.IsCancellationRequested && version == _presaveVersion)
                _presaves = new(result, Environment.TickCount64 + 30_000);
        }
        return result;
    }
}
