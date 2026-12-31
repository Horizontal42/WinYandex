#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI.ViewModels;

public sealed partial class ArtistViewModel : BaseViewModel
{
    private readonly IYandexMusicService _musicService;
    private readonly IAudioPlayerService _audioPlayer;
    private readonly INavigationService _navigationService;
    private readonly ITrackPlaybackCoordinator _playbackCoordinator;

    public BulkObservableCollection<Track> PopularTracks { get; } = new();
    public BulkObservableCollection<Track> AllPopularTracks { get; } = new();
    public List<Track> CollectionTracks { get; } = new();
    public BulkObservableCollection<Track> DisplayCollectionTracks { get; } = new();
    public List<Album> AllAlbums { get; } = new();
    public List<Album> AlsoAlbums { get; } = new();
    public BulkObservableCollection<Album> DisplayAlbums { get; } = new();

    [ObservableProperty]
    private Artist? _artist;

    [ObservableProperty]
    private long _artistId;

    [ObservableProperty]
    private string _artistName = string.Empty;

    [ObservableProperty]
    private string? _avatarUrl;

    [ObservableProperty]
    private string _formattedGenres = string.Empty;

    [ObservableProperty]
    private string _formattedListeners = string.Empty;

    [ObservableProperty]
    private string _descriptionText = string.Empty;

    [ObservableProperty]
    private bool _hasDescription;

    [ObservableProperty]
    private bool _isLiked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BackButtonText))]
    private string? _previousPageTag;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllReleasesFilter))]
    [NotifyPropertyChangedFor(nameof(IsAlbumsFilter))]
    [NotifyPropertyChangedFor(nameof(IsSinglesFilter))]
    [NotifyPropertyChangedFor(nameof(IsCompilationsFilter))]
    private int _selectedAlbumFilterIndex; // 0 = All, 1 = Albums, 2 = Singles & EPs, 3 = Compilations

    public bool IsAllReleasesFilter => SelectedAlbumFilterIndex == 0;
    public bool IsAlbumsFilter => SelectedAlbumFilterIndex == 1;
    public bool IsSinglesFilter => SelectedAlbumFilterIndex == 2;
    public bool IsCompilationsFilter => SelectedAlbumFilterIndex == 3;

    [ObservableProperty]
    private int _tracksCount;

    [ObservableProperty]
    private int _albumsCount;

    private const int PopularTracksPageSize = 100;
    private int _popularTracksPage;
    private int _popularTracksTotal;
    private bool _hasMorePopularTracks;
    private bool _isLoadingMorePopularTracks;
    private bool _isAllTracksViewOpen;
    private bool _isAllTracksLoadedForCurrentArtist;
    private bool _isLoadingAllTracks;

    public bool IsAllTracksViewOpen
    {
        get => _isAllTracksViewOpen;
        private set
        {
            if (SetProperty(ref _isAllTracksViewOpen, value))
            {
                OnPropertyChanged(nameof(IsMainArtistViewVisible));
            }
        }
    }

    public bool IsMainArtistViewVisible => !IsAllTracksViewOpen;

    public bool IsLoadingAllTracks
    {
        get => _isLoadingAllTracks;
        private set => SetProperty(ref _isLoadingAllTracks, value);
    }

    public bool CanShowAllTracksButton => TracksCount > PopularTracks.Count || PopularTracks.Count >= 10;

    public string ShowAllTracksText => Loc?.CurrentLanguage == "en"
        ? (TracksCount > 0 ? $"All tracks ({TracksCount})" : "All tracks")
        : (TracksCount > 0 ? $"Все треки ({TracksCount})" : "Все треки");

    public string AllTracksViewTitle => Loc?.CurrentLanguage == "en" ? "All Tracks" : "Все треки";
    public string BackToArtistText => Loc?.CurrentLanguage == "en"
        ? (!string.IsNullOrWhiteSpace(ArtistName) ? $"Back to {ArtistName}" : "Back to artist")
        : (!string.IsNullOrWhiteSpace(ArtistName) ? $"Назад к {ArtistName}" : "Назад к артисту");

    public bool HasMorePopularTracks
    {
        get => _hasMorePopularTracks;
        private set
        {
            if (SetProperty(ref _hasMorePopularTracks, value))
            {
                OnPropertyChanged(nameof(LoadMorePopularTracksText));
            }
        }
    }

    public bool IsLoadingMorePopularTracks
    {
        get => _isLoadingMorePopularTracks;
        private set
        {
            if (SetProperty(ref _isLoadingMorePopularTracks, value))
            {
                OnPropertyChanged(nameof(CanLoadMorePopularTracks));
                OnPropertyChanged(nameof(LoadMorePopularTracksText));
            }
        }
    }

    public bool CanLoadMorePopularTracks => !IsLoadingMorePopularTracks;

    public string PopularTracksCountText
    {
        get
        {
            int count = IsAllTracksViewOpen ? AllPopularTracks.Count : PopularTracks.Count;
            if (count == 0) return string.Empty;
            bool isEn = Loc?.CurrentLanguage == "en";
            return _popularTracksTotal > count
                ? (isEn ? $"{count} of {_popularTracksTotal}" : $"{count} из {_popularTracksTotal}")
                : Helpers.PluralizationHelper.FormatTrackCount(count);
        }
    }

    public string LoadMorePopularTracksText
    {
        get
        {
            bool isEn = Loc?.CurrentLanguage == "en";
            if (IsLoadingMorePopularTracks)
            {
                return isEn ? "Loading..." : "Загрузка...";
            }
            return _popularTracksTotal > 0
                ? (isEn ? $"Show more ({AllPopularTracks.Count} of {_popularTracksTotal})" : $"Показать ещё ({AllPopularTracks.Count} из {_popularTracksTotal})")
                : (isEn ? "Show more" : "Показать ещё");
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _hasPopularTracks;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CollectionTracksCountText))]
    private bool _hasCollectionTracks;

    [ObservableProperty]
    private bool _isCollectionExpanded;

    public bool CanExpandCollection => CollectionTracks.Count > 3;
    public string CollectionExpandGlyph => IsCollectionExpanded ? "\uE70E" : "\uE70D";
    public string CollectionExpandText
    {
        get
        {
            var isEn = Loc?.CurrentLanguage == "en";
            if (IsCollectionExpanded)
            {
                return isEn ? "Show less" : "Свернуть";
            }

            int remaining = Math.Max(0, CollectionTracks.Count - 3);
            if (isEn)
            {
                return remaining == 1 ? "1 more track" : $"{remaining} more tracks";
            }
            return $"Ещё {remaining} {GetRussianTrackPlural(remaining)}";
        }
    }

    public string CollectionTracksTitle => Loc?.CurrentLanguage == "en" ? "In Your Collection" : "В вашей коллекции";
    public string PlayCollectionTracksText => Loc?.CurrentLanguage == "en" ? "Play" : "Слушать";
    public string CollectionTracksCountText => Loc?.CurrentLanguage == "en"
        ? $"{CollectionTracks.Count} {(CollectionTracks.Count == 1 ? "track" : "tracks")}"
        : $"{CollectionTracks.Count} {GetRussianTrackPlural(CollectionTracks.Count)}";

    private static string GetRussianTrackPlural(int n)
    {
        int mod10 = n % 10;
        int mod100 = n % 100;
        if (mod100 >= 11 && mod100 <= 19) return "треков";
        if (mod10 == 1) return "трек";
        if (mod10 >= 2 && mod10 <= 4) return "трека";
        return "треков";
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _hasAlbums;

    [ObservableProperty]
    private bool _hasAlsoAlbums;

    [ObservableProperty]
    private bool _hasDisplayAlbums;

    private long? _lastMonthListeners;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortOrderText))]
    [NotifyPropertyChangedFor(nameof(SortOrderGlyph))]
    private bool _isSortDescending = true; // Default: true (newest first)

    public string BadgeText => Loc?.CurrentLanguage == "en" ? "ARTIST" : "ИСПОЛНИТЕЛЬ";
    public string PlayPopularTracksText => Loc?.CurrentLanguage == "en" ? "Play" : "Слушать";
    public string LikeArtistTooltip => IsLiked
        ? (Loc?.CurrentLanguage == "en" ? "Remove from favorite artists" : "Удалить из любимых исполнителей")
        : (Loc?.CurrentLanguage == "en" ? "Add to favorite artists" : "Добавить в любимые исполнители");
    public string PopularTracksTitle => Loc?.CurrentLanguage == "en" ? "Popular Tracks" : "Популярные треки";
    public string DiscographyTitle => Loc?.CurrentLanguage == "en" ? "Discography" : "Дискография";
    public string AllReleasesFilterText => Loc?.CurrentLanguage == "en" ? "All Releases" : "Все релизы";
    public string AlbumsFilterText => Loc?.CurrentLanguage == "en" ? "Albums" : "Альбомы";
    public string SinglesFilterText => Loc?.CurrentLanguage == "en" ? "Singles & EPs" : "Синглы и EP";
    public string CompilationsFilterText => Loc?.CurrentLanguage == "en" ? "Compilations" : "Сборники";
    public string SortOrderText => IsSortDescending
        ? (Loc?.CurrentLanguage == "en" ? "Newest first" : "Сначала новые")
        : (Loc?.CurrentLanguage == "en" ? "Oldest first" : "Сначала старые");
    public string SortOrderTooltip => Loc?.CurrentLanguage == "en" ? "Change sort order (by year)" : "Изменить порядок сортировки (по году)";
    public string EmptyCategoryText => Loc?.CurrentLanguage == "en" ? "No releases in this category yet" : "В этой категории пока нет релизов";
    public string AboutArtistTitle => Loc?.CurrentLanguage == "en" ? "About the Artist" : "Об исполнителе";
    public string EmptyStateText => Loc?.CurrentLanguage == "en" ? "This artist has no available tracks or albums yet" : "У этого исполнителя пока нет доступных треков или альбомов";
    public string FckCensorTooltip => Loc?.CurrentLanguage == "en" ? "Track replaced by FckCensor (Uncensored)" : "Трек подменен FckCensor (Uncensored)";

    public string SortOrderGlyph => IsSortDescending ? "\uE74B" : "\uE74A";

    public bool ShowEmptyState => !IsBusy && !HasPopularTracks && !HasAlbums;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy))
        {
            OnPropertyChanged(nameof(ShowEmptyState));
        }
        else if (e.PropertyName == nameof(IsLiked))
        {
            OnPropertyChanged(nameof(LikeArtistTooltip));
        }
    }

    public string BackButtonText
    {
        get
        {
            bool isEn = Loc?.CurrentLanguage == "en";
            return PreviousPageTag switch
            {
                "Search" => isEn ? "Back to Search" : "Назад к поиску",
                "Explore" => isEn ? "Back to Explore" : "Назад на Главную",
                "Likes" => isEn ? "Back to Liked Tracks" : "Назад к Любимым трекам",
                "Wave" => isEn ? "Back to My Wave" : "Назад в Мою волну",
                "Playlists" => isEn ? "Back to Library" : "Назад к Коллекции",
                "Account" => isEn ? "Back" : "Назад",
                _ => isEn ? "Back" : "Назад"
            };
        }
    }

    protected override void OnLanguageChanged()
    {
        base.OnLanguageChanged();
        OnPropertyChanged(nameof(BackButtonText));
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(PlayPopularTracksText));
        OnPropertyChanged(nameof(CollectionTracksTitle));
        OnPropertyChanged(nameof(PlayCollectionTracksText));
        OnPropertyChanged(nameof(CollectionTracksCountText));
        OnPropertyChanged(nameof(CollectionExpandText));
        OnPropertyChanged(nameof(LikeArtistTooltip));
        OnPropertyChanged(nameof(PopularTracksTitle));
        OnPropertyChanged(nameof(PopularTracksCountText));
        OnPropertyChanged(nameof(LoadMorePopularTracksText));
        OnPropertyChanged(nameof(ShowAllTracksText));
        OnPropertyChanged(nameof(AllTracksViewTitle));
        OnPropertyChanged(nameof(BackToArtistText));
        OnPropertyChanged(nameof(CanShowAllTracksButton));
        OnPropertyChanged(nameof(DiscographyTitle));
        OnPropertyChanged(nameof(AllReleasesFilterText));
        OnPropertyChanged(nameof(AlbumsFilterText));
        OnPropertyChanged(nameof(SinglesFilterText));
        OnPropertyChanged(nameof(CompilationsFilterText));
        OnPropertyChanged(nameof(SortOrderText));
        OnPropertyChanged(nameof(SortOrderTooltip));
        OnPropertyChanged(nameof(EmptyCategoryText));
        OnPropertyChanged(nameof(AboutArtistTitle));
        OnPropertyChanged(nameof(EmptyStateText));
        OnPropertyChanged(nameof(FckCensorTooltip));
        foreach (var t in PopularTracks) t.RefreshLocalizedProperties();
        foreach (var t in AllPopularTracks) t.RefreshLocalizedProperties();
        foreach (var t in DisplayCollectionTracks) t.RefreshLocalizedProperties();
        foreach (var a in DisplayAlbums) a.RefreshLocalizedProperties();
        if (_lastMonthListeners != null)
        {
            FormattedListeners = ArtistStats.FormatListeners(_lastMonthListeners, Loc?.CurrentLanguage == "en");
        }
    }

    public ArtistViewModel(
        IYandexMusicService musicService,
        IAudioPlayerService audioPlayer,
        INavigationService navigationService,
        ITrackPlaybackCoordinator playbackCoordinator)
    {
        _musicService = musicService;
        _audioPlayer = audioPlayer;
        _navigationService = navigationService;
        _playbackCoordinator = playbackCoordinator;

        _playbackCoordinator.Register(PopularTracks);
        _playbackCoordinator.Register(AllPopularTracks);
        _playbackCoordinator.Register(DisplayCollectionTracks);

        _musicService.ArtistLikeChanged += (s, args) =>
        {
            if (args.ArtistId == ArtistId)
            {
                RunOnUi(() => IsLiked = args.IsLiked);
            }
        };

        _musicService.TrackLikeChanged += (s, args) =>
        {
            RunOnUi(() =>
            {
                var pop = PopularTracks.FirstOrDefault(t => Track.IsSameTrackId(t.Id, args.TrackId));
                if (pop != null) pop.IsLiked = args.IsLiked;

                var allPop = AllPopularTracks.FirstOrDefault(t => Track.IsSameTrackId(t.Id, args.TrackId));
                if (allPop != null) allPop.IsLiked = args.IsLiked;

                var col = CollectionTracks.FirstOrDefault(t => Track.IsSameTrackId(t.Id, args.TrackId));
                if (col != null)
                {
                    col.IsLiked = args.IsLiked;
                    if (!args.IsLiked)
                    {
                        CollectionTracks.Remove(col);
                        if (CollectionTracks.Count <= 3)
                        {
                            IsCollectionExpanded = false;
                        }
                        HasCollectionTracks = CollectionTracks.Count > 0;
                        UpdateDisplayCollectionTracks();
                        OnPropertyChanged(nameof(CollectionTracksCountText));
                    }
                }
                else if (args.IsLiked && (pop ?? allPop) is { } likedTrack && !CollectionTracks.Any(t => Track.IsSameTrackId(t.Id, likedTrack.Id)))
                {
                    CollectionTracks.Add(likedTrack);
                    HasCollectionTracks = true;
                    UpdateDisplayCollectionTracks();
                    OnPropertyChanged(nameof(CollectionTracksCountText));
                }
            });
        };
    }

    public async Task LoadArtistAsync(Artist artist)
    {
        if (artist == null) return;

        RunOnUi(() =>
        {
            Artist = artist;
            ArtistId = artist.Id;
            ArtistName = !string.IsNullOrWhiteSpace(artist.Name) ? artist.Name : "Artist";
            AvatarUrl = artist.AvatarUrl;
            FormattedGenres = artist.GenresString;
            IsLiked = _musicService.IsArtistLiked(artist.Id);
            DescriptionText = artist.Description?.Text ?? string.Empty;
            HasDescription = !string.IsNullOrWhiteSpace(DescriptionText);
            PopularTracks.Clear();
            AllPopularTracks.Clear();
            IsAllTracksViewOpen = false;
            _isAllTracksLoadedForCurrentArtist = false;
            IsLoadingAllTracks = false;
            _popularTracksPage = 0;
            _popularTracksTotal = 0;
            HasMorePopularTracks = false;
            IsLoadingMorePopularTracks = false;
            OnPropertyChanged(nameof(PopularTracksCountText));
            OnPropertyChanged(nameof(ShowAllTracksText));
            OnPropertyChanged(nameof(BackToArtistText));
            OnPropertyChanged(nameof(CanShowAllTracksButton));
            CollectionTracks.Clear();
            DisplayCollectionTracks.Clear();
            IsCollectionExpanded = false;
            AllAlbums.Clear();
            AlsoAlbums.Clear();
            DisplayAlbums.Clear();
            HasPopularTracks = false;
            HasCollectionTracks = false;
            HasAlbums = false;
            HasAlsoAlbums = false;
            HasDisplayAlbums = false;
            IsSortDescending = true;
        });

        await LoadArtistDetailsAsync(artist.Id).ConfigureAwait(false);
    }

    public async Task LoadArtistByIdAsync(long artistId, string? artistName = null)
    {
        RunOnUi(() =>
        {
            ArtistId = artistId;
            if (!string.IsNullOrWhiteSpace(artistName))
            {
                ArtistName = artistName;
            }
        });

        RunOnUi(() =>
        {
            IsLiked = _musicService.IsArtistLiked(artistId);
            PopularTracks.Clear();
            AllPopularTracks.Clear();
            IsAllTracksViewOpen = false;
            _isAllTracksLoadedForCurrentArtist = false;
            IsLoadingAllTracks = false;
            _popularTracksPage = 0;
            _popularTracksTotal = 0;
            HasMorePopularTracks = false;
            IsLoadingMorePopularTracks = false;
            OnPropertyChanged(nameof(PopularTracksCountText));
            OnPropertyChanged(nameof(ShowAllTracksText));
            OnPropertyChanged(nameof(BackToArtistText));
            OnPropertyChanged(nameof(CanShowAllTracksButton));
            CollectionTracks.Clear();
            DisplayCollectionTracks.Clear();
            IsCollectionExpanded = false;
            AllAlbums.Clear();
            AlsoAlbums.Clear();
            DisplayAlbums.Clear();
            HasPopularTracks = false;
            HasCollectionTracks = false;
            HasAlbums = false;
            HasAlsoAlbums = false;
            HasDisplayAlbums = false;
            IsSortDescending = true;
        });

        await LoadArtistDetailsAsync(artistId).ConfigureAwait(false);
    }

    private CancellationTokenSource? _loadCts;
    private int _loadGeneration;

    private async Task LoadArtistDetailsAsync(long artistId)
    {
        int generation = Interlocked.Increment(ref _loadGeneration);
        var cts = new CancellationTokenSource();
        var oldCts = Interlocked.Exchange(ref _loadCts, cts);
        if (oldCts != null) { try { oldCts.Cancel(); } catch { } }
        var token = cts.Token;

        SetBusy(true);
        ClearError();

        try
        {
            // Start all network calls immediately in parallel instead of waterfalling on EnsureLiked*
            static async Task SafeAsync(Task task)
            {
                try { await task.ConfigureAwait(false); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[ArtistViewModel] EnsureLiked warning: {ex.Message}"); }
            }
            var ensureLikedTracksTask = SafeAsync(_musicService.EnsureLikedTracksLoadedAsync());
            var ensureLikedArtistsTask = SafeAsync(_musicService.EnsureLikedArtistsLoadedAsync());
            var briefInfoTask = _musicService.GetArtistBriefInfoAsync(artistId, token);
            var directAlbumsTask = _musicService.GetArtistDirectAlbumsAsync(artistId, cancellationToken: token);
            var alsoAlbumsTask = _musicService.GetArtistAlsoAlbumsAsync(artistId, cancellationToken: token);
            // Also start loading "In Your Collection" immediately instead of waiting for briefInfo/albums
            _ = LoadCollectionTracksAsync(artistId, generation, token);

            await Task.WhenAll(briefInfoTask, directAlbumsTask, alsoAlbumsTask, ensureLikedTracksTask, ensureLikedArtistsTask).ConfigureAwait(false);
            if (token.IsCancellationRequested || generation != _loadGeneration) return;

            var briefInfo = await briefInfoTask;
            var directAlbums = await directAlbumsTask;
            var alsoAlbums = await alsoAlbumsTask;

            // FckCensor: Fetch inserted / re-uploaded tracks for censored artist profiles
            var fckCensor = App.GetService<YMusic.WinUI.Services.Interfaces.IFckCensorService>();
            var insertions = fckCensor?.GetArtistInsertions(artistId);
            List<Track>? insertedTracks = null;
            if (insertions != null && insertions.Tracks.Count > 0)
            {
                try
                {
                    var ids = insertions.Tracks.Select(t => t.ReleaseId).Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
                    if (ids.Count > 0)
                    {
                        var fetched = await _musicService.GetTracksAsync(ids).ConfigureAwait(false);
                        insertedTracks = fetched.ToList();
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[FckCensor Artist Insertions Warning] {ex.Message}");
                }
            }

            if (token.IsCancellationRequested || generation != _loadGeneration) return;

            // Render artist header, popular tracks, and discography immediately without waiting for full liked-tracks list
            RunOnUi(() =>
            {
                if (token.IsCancellationRequested || generation != _loadGeneration || ArtistId != artistId) return;
                PopularTracks.Clear();
                AllAlbums.Clear();
                AlsoAlbums.Clear();
                DisplayAlbums.Clear();

                if (briefInfo?.Artist != null)
                {
                    Artist = briefInfo.Artist;
                    ArtistName = briefInfo.Artist.Name;
                    AvatarUrl = briefInfo.Artist.AvatarUrl;
                    FormattedGenres = briefInfo.Artist.GenresString;
                    IsLiked = _musicService.IsArtistLiked(artistId);

                    if (briefInfo.Artist.Description != null && !string.IsNullOrWhiteSpace(briefInfo.Artist.Description.Text))
                    {
                        DescriptionText = briefInfo.Artist.Description.Text;
                        HasDescription = true;
                    }
                    else
                    {
                        DescriptionText = string.Empty;
                        HasDescription = false;
                    }

                    if (briefInfo.Artist.Counts != null)
                    {
                        TracksCount = briefInfo.Artist.Counts.Tracks;
                        AlbumsCount = briefInfo.Artist.Counts.DirectAlbums;
                    }
                }

                if (briefInfo?.Stats != null)
                {
                    _lastMonthListeners = briefInfo.Stats.LastMonthListeners;
                    FormattedListeners = ArtistStats.FormatListeners(_lastMonthListeners, Loc?.CurrentLanguage == "en");
                }
                else
                {
                    _lastMonthListeners = null;
                    FormattedListeners = string.Empty;
                }

                var seenTrackIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var mergedPopular = new List<Track>();
                if (briefInfo?.PopularTracks != null)
                {
                    foreach (var track in briefInfo.PopularTracks)
                    {
                        if (seenTrackIds.Add(track.Id))
                        {
                            mergedPopular.Add(track);
                        }
                    }
                }

                // Apply FckCensor artist insertions (banned/re-uploaded tracks)
                if (insertions != null && insertedTracks != null && insertedTracks.Count > 0)
                {
                    var trackMap = insertedTracks.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
                    foreach (var ins in insertions.Tracks)
                    {
                        if (trackMap.TryGetValue(ins.ReleaseId, out var trackToInsert) && seenTrackIds.Add(trackToInsert.Id))
                        {
                            int idx = ins.Index >= 0
                                ? Math.Clamp(ins.Index, 0, mergedPopular.Count)
                                : Math.Clamp(mergedPopular.Count + 1 + ins.Index, 0, mergedPopular.Count);
                            mergedPopular.Insert(idx, trackToInsert);
                        }
                    }
                }

                PopularTracks.ReplaceAll(mergedPopular);
                _popularTracksTotal = TracksCount > mergedPopular.Count ? TracksCount : mergedPopular.Count;
                OnPropertyChanged(nameof(PopularTracksCountText));
                OnPropertyChanged(nameof(ShowAllTracksText));
                OnPropertyChanged(nameof(BackToArtistText));
                OnPropertyChanged(nameof(CanShowAllTracksButton));

                if (PopularTracks.Count > 0)
                {
                    _playbackCoordinator.Sync(PopularTracks);
                }

                // Load upcoming / preorder releases if provided in brief-info
                var upcomingList = new List<Album>();
                if (briefInfo?.UpcomingAlbum != null)
                {
                    briefInfo.UpcomingAlbum.IsPreorder = true;
                    upcomingList.Add(briefInfo.UpcomingAlbum);
                }
                if (briefInfo?.UpcomingAlbums != null)
                {
                    foreach (var ua in briefInfo.UpcomingAlbums)
                    {
                        ua.IsPreorder = true;
                        if (upcomingList.All(x => x.Id != ua.Id))
                        {
                            upcomingList.Add(ua);
                        }
                    }
                }

                // Load all direct releases (albums, singles, EPs). Fallback to briefInfo.Albums if directAlbums is empty.
                var baseAlbums = directAlbums != null && directAlbums.Count > 0
                    ? directAlbums
                    : (briefInfo?.Albums ?? new List<Album>());

                var combinedAlbums = new List<Album>();
                var seenIds = new HashSet<long>();
                foreach (var up in upcomingList)
                {
                    if (seenIds.Add(up.Id))
                    {
                        combinedAlbums.Add(up);
                    }
                }
                foreach (var alb in baseAlbums)
                {
                    if (seenIds.Add(alb.Id))
                    {
                        combinedAlbums.Add(alb);
                    }
                }

                foreach (var album in combinedAlbums)
                {
                    AllAlbums.Add(album);
                }

                if (alsoAlbums != null)
                {
                    foreach (var album in alsoAlbums)
                    {
                        AlsoAlbums.Add(album);
                    }
                }

                HasPopularTracks = PopularTracks.Count > 0;
                HasAlbums = AllAlbums.Count > 0;
                HasAlsoAlbums = AlsoAlbums.Count > 0;

                FilterAlbums(0);
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (generation == _loadGeneration)
            {
                SetError($"Failed to load artist details: {ex.Message}");
            }
            System.Diagnostics.Debug.WriteLine($"[ArtistViewModel Error] {ex}");
        }
        finally
        {
            if (generation == _loadGeneration)
            {
                SetBusy(false);
            }
        }
    }

    [RelayCommand]
    public void SelectAlbumFilter(int index)
    {
        SelectedAlbumFilterIndex = index;
        FilterAlbums(index);
    }

    [RelayCommand]
    public void ToggleSortOrder()
    {
        IsSortDescending = !IsSortDescending;
        FilterAlbums(SelectedAlbumFilterIndex);
    }

    public void FilterAlbums(int filterIndex)
    {
        DisplayAlbums.Clear();

        IEnumerable<Album> filtered = filterIndex switch
        {
            // 1: Albums only (exclude singles & EPs)
            1 => AllAlbums.Where(a => !IsSingleOrEp(a)),
            // 2: Singles & EPs
            2 => AllAlbums.Where(a => IsSingleOrEp(a)),
            // 3: Compilations / Сборники
            3 => AlsoAlbums,
            // 0: All releases
            _ => AllAlbums
        };

        var sorted = (IsSortDescending
            ? filtered
                .OrderByDescending(a => a.IsPreSave ? 1 : 0)
                .ThenByDescending(a => a.Year ?? 0)
                .ThenByDescending(a => a.ParsedReleaseDate ?? DateTime.MinValue)
                .ThenByDescending(a => a.Id)
            : filtered
                .OrderBy(a => a.IsPreSave ? 1 : 0)
                .ThenBy(a => a.Year ?? 9999)
                .ThenBy(a => a.ParsedReleaseDate ?? DateTime.MaxValue)
                .ThenBy(a => a.Id)).ToList();

        DisplayAlbums.ReplaceAll(sorted);

        HasDisplayAlbums = DisplayAlbums.Count > 0;
    }

    private static bool IsSingleOrEp(Album album)
    {
        if (string.Equals(album.Type, "single", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(album.MetaType, "single", StringComparison.OrdinalIgnoreCase)) return true;
        if (album.TrackCount <= 3) return true;
        if (!string.IsNullOrWhiteSpace(album.Genre) &&
            (album.Genre.Contains("single", StringComparison.OrdinalIgnoreCase) ||
             System.Text.RegularExpressions.Regex.IsMatch(album.Genre, @"\bep\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
        {
            return true;
        }
        if (!string.IsNullOrWhiteSpace(album.Description) &&
            (album.Description.Contains("single", StringComparison.OrdinalIgnoreCase) ||
             album.Description.Contains("сингл", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }
        return false;
    }

    private void UpdateDisplayCollectionTracks()
    {
        DisplayCollectionTracks.Clear();
        var items = IsCollectionExpanded ? CollectionTracks : CollectionTracks.Take(3);
        foreach (var track in items)
        {
            DisplayCollectionTracks.Add(track);
        }
        _playbackCoordinator.Sync(DisplayCollectionTracks);
        OnPropertyChanged(nameof(CanExpandCollection));
        OnPropertyChanged(nameof(CollectionExpandText));
        OnPropertyChanged(nameof(CollectionExpandGlyph));
    }

    private async Task LoadCollectionTracksAsync(long artistId, int generation, CancellationToken token)
    {
        try
        {
            var allLiked = await _musicService.GetLikedTracksAsync().ConfigureAwait(false);
            if (token.IsCancellationRequested || generation != _loadGeneration) return;

            var matches = allLiked
                .Where(t => t.Artists != null && t.Artists.Any(a => a.Id == artistId))
                .ToList();

            if (token.IsCancellationRequested || generation != _loadGeneration) return;

            RunOnUi(() =>
            {
                if (token.IsCancellationRequested || generation != _loadGeneration || ArtistId != artistId) return;
                CollectionTracks.Clear();
                CollectionTracks.AddRange(matches);
                HasCollectionTracks = CollectionTracks.Count > 0;
                UpdateDisplayCollectionTracks();
                OnPropertyChanged(nameof(CollectionTracksCountText));
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ArtistViewModel] Collection tracks warning: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task OpenAllTracksViewAsync()
    {
        if (ArtistId <= 0) return;

        long targetArtistId = ArtistId;
        int capturedGeneration = _loadGeneration;
        RunOnUi(() =>
        {
            IsAllTracksViewOpen = true;
            OnPropertyChanged(nameof(PopularTracksCountText));
            OnPropertyChanged(nameof(BackToArtistText));
        });

        if (_isAllTracksLoadedForCurrentArtist && AllPopularTracks.Count > 0)
        {
            return;
        }

        if (IsLoadingAllTracks)
        {
            return;
        }

        var popularSnapshot = PopularTracks.ToList();
        RunOnUi(() =>
        {
            IsLoadingAllTracks = true;
            HasMorePopularTracks = false;
            if (AllPopularTracks.Count == 0 && popularSnapshot.Count > 0)
            {
                AllPopularTracks.ReplaceAll(popularSnapshot);
            }
        });

        try
        {
            var firstPage = await _musicService.GetArtistTracksAsync(targetArtistId, page: 0, pageSize: PopularTracksPageSize).ConfigureAwait(false);
            if (capturedGeneration != _loadGeneration || ArtistId != targetArtistId) return;

            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var merged = new List<Track>();
            foreach (var t in popularSnapshot)
            {
                if (seenIds.Add(t.Id)) merged.Add(t);
            }
            if (firstPage?.Tracks != null)
            {
                foreach (var t in firstPage.Tracks)
                {
                    if (seenIds.Add(t.Id)) merged.Add(t);
                }
            }

            int total = firstPage?.Pager?.Total ?? merged.Count;
            RunOnUi(() =>
            {
                if (capturedGeneration != _loadGeneration || ArtistId != targetArtistId) return;
                AllPopularTracks.ReplaceAll(merged);
                _popularTracksPage = 0;
                _popularTracksTotal = Math.Max(total, merged.Count);
                _playbackCoordinator.Sync(AllPopularTracks);
                OnPropertyChanged(nameof(PopularTracksCountText));
            });

            // Automatically fetch all remaining pages in parallel (up to 4 concurrent requests)
            int totalPages = (total + PopularTracksPageSize - 1) / PopularTracksPageSize;
            if (totalPages > 1 && firstPage?.Tracks != null && firstPage.Tracks.Count >= PopularTracksPageSize)
            {
                const int maxParallel = 4;
                const int maxPages = 50; // Safety cap: 5,000 tracks
                int pageLimit = Math.Min(totalPages, maxPages);
                using var gate = new SemaphoreSlim(maxParallel, maxParallel);
                var pageTasks = new List<Task<(int Page, ArtistTracksResponse? Response)>>(pageLimit - 1);

                for (int p = 1; p < pageLimit; p++)
                {
                    int pageIdx = p;
                    pageTasks.Add(Task.Run(async () =>
                    {
                        await gate.WaitAsync().ConfigureAwait(false);
                        try
                        {
                            if (capturedGeneration != _loadGeneration || ArtistId != targetArtistId)
                                return (pageIdx, (ArtistTracksResponse?)null);
                            var res = await _musicService.GetArtistTracksAsync(targetArtistId, pageIdx, PopularTracksPageSize).ConfigureAwait(false);
                            return (pageIdx, res);
                        }
                        finally
                        {
                            gate.Release();
                        }
                    }));
                }

                var results = await Task.WhenAll(pageTasks).ConfigureAwait(false);
                if (capturedGeneration != _loadGeneration || ArtistId != targetArtistId) return;

                foreach (var (_, resp) in results.OrderBy(r => r.Page))
                {
                    if (resp?.Tracks == null) continue;
                    foreach (var t in resp.Tracks)
                    {
                        if (seenIds.Add(t.Id)) merged.Add(t);
                    }
                }

                RunOnUi(() =>
                {
                    if (capturedGeneration != _loadGeneration || ArtistId != targetArtistId) return;
                    AllPopularTracks.ReplaceAll(merged);
                    _popularTracksTotal = merged.Count;
                    HasMorePopularTracks = false;
                    _playbackCoordinator.Sync(AllPopularTracks);
                    OnPropertyChanged(nameof(PopularTracksCountText));
                });
            }

            if (capturedGeneration == _loadGeneration && ArtistId == targetArtistId)
            {
                _isAllTracksLoadedForCurrentArtist = true;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ArtistViewModel] OpenAllTracksView error: {ex.Message}");
        }
        finally
        {
            if (capturedGeneration == _loadGeneration)
            {
                RunOnUi(() => IsLoadingAllTracks = false);
            }
        }
    }

    [RelayCommand]
    public void CloseAllTracksView()
    {
        if (!IsAllTracksViewOpen) return;
        IsAllTracksViewOpen = false;
        OnPropertyChanged(nameof(PopularTracksCountText));
    }

    [RelayCommand]
    public async Task LoadMorePopularTracksAsync()
    {
        if (IsLoadingMorePopularTracks || !HasMorePopularTracks) return;

        long targetArtistId = ArtistId;
        int capturedGeneration = _loadGeneration;
        int nextPage = _popularTracksPage + 1;
        IsLoadingMorePopularTracks = true;

        try
        {
            var response = await _musicService.GetArtistTracksAsync(targetArtistId, nextPage, PopularTracksPageSize).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (capturedGeneration != _loadGeneration || ArtistId != targetArtistId) return;

                if (response?.Tracks != null && response.Tracks.Count > 0)
                {
                    var existingIds = new HashSet<string>(AllPopularTracks.Select(t => t.Id), StringComparer.OrdinalIgnoreCase);
                    var toAdd = new List<Track>();
                    foreach (var track in response.Tracks)
                    {
                        if (existingIds.Add(track.Id))
                        {
                            toAdd.Add(track);
                        }
                    }
                    if (toAdd.Count > 0)
                    {
                        var combined = new List<Track>(AllPopularTracks.Count + toAdd.Count);
                        combined.AddRange(AllPopularTracks);
                        combined.AddRange(toAdd);
                        AllPopularTracks.ReplaceAll(combined);
                    }
                    _popularTracksPage = nextPage;
                    if (response.Pager != null)
                    {
                        _popularTracksTotal = response.Pager.Total;
                    }
                    HasMorePopularTracks = response.Tracks.Count >= PopularTracksPageSize &&
                                           AllPopularTracks.Count < _popularTracksTotal;
                    _playbackCoordinator.Sync(AllPopularTracks);
                }
                else
                {
                    HasMorePopularTracks = false;
                }
                OnPropertyChanged(nameof(PopularTracksCountText));
                OnPropertyChanged(nameof(LoadMorePopularTracksText));
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ArtistViewModel] LoadMorePopularTracks error: {ex.Message}");
        }
        finally
        {
            if (capturedGeneration == _loadGeneration)
            {
                RunOnUi(() => IsLoadingMorePopularTracks = false);
            }
        }
    }

    [RelayCommand]
    public void ToggleCollectionExpand()
    {
        IsCollectionExpanded = !IsCollectionExpanded;
        UpdateDisplayCollectionTracks();
    }

    [RelayCommand]
    public async Task PlayCollectionTracksAsync()
    {
        if (CollectionTracks.Count == 0) return;

        var playable = CollectionTracks.Where(t => t.Available).ToList();
        if (playable.Count == 0)
        {
            var isEn = Loc?.CurrentLanguage == "en";
            App.GetService<PlayerBarViewModel>()?.ShowToast(isEn ? "No playable tracks available yet" : "Пока нет доступных треков для воспроизведения");
            return;
        }

        _audioPlayer.CurrentPlaybackMode = PlaybackMode.Custom;
        await _audioPlayer.PlayQueueAsync(playable, 0).ConfigureAwait(false);
    }

    [RelayCommand]
    public async Task PlayAllPopularTracksAsync()
    {
        var source = AllPopularTracks.Count > 0 ? AllPopularTracks : PopularTracks;
        if (source.Count == 0) return;

        var playable = source.Where(t => t.Available).ToList();
        if (playable.Count == 0)
        {
            var isEn = Loc?.CurrentLanguage == "en";
            App.GetService<PlayerBarViewModel>()?.ShowToast(isEn ? "No playable tracks available yet" : "Пока нет доступных треков для воспроизведения");
            return;
        }

        _audioPlayer.CurrentPlaybackMode = PlaybackMode.Custom;
        await _audioPlayer.PlayQueueAsync(playable, 0).ConfigureAwait(false);
    }

    [RelayCommand]
    public async Task PlayPopularTracksAsync()
    {
        if (PopularTracks.Count == 0) return;

        var playable = PopularTracks.Where(t => t.Available).ToList();
        if (playable.Count == 0)
        {
            var isEn = Loc?.CurrentLanguage == "en";
            App.GetService<PlayerBarViewModel>()?.ShowToast(isEn ? "No playable tracks available yet" : "Пока нет доступных треков для воспроизведения");
            return;
        }

        _audioPlayer.CurrentPlaybackMode = PlaybackMode.Custom;
        await _audioPlayer.PlayQueueAsync(playable, 0).ConfigureAwait(false);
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

        List<Track> targetQueue;
        int index;

        if (IsAllTracksViewOpen && AllPopularTracks.Any(t => Track.IsSameTrackId(t.Id, track.Id)))
        {
            targetQueue = AllPopularTracks.ToList();
            index = AllPopularTracks.IndexOf(track);
            if (index < 0)
            {
                index = targetQueue.FindIndex(t => Track.IsSameTrackId(t.Id, track.Id));
            }
        }
        else if (PopularTracks.Contains(track))
        {
            targetQueue = PopularTracks.ToList();
            index = PopularTracks.IndexOf(track);
        }
        else if (CollectionTracks.Any(t => Track.IsSameTrackId(t.Id, track.Id)))
        {
            targetQueue = CollectionTracks.ToList();
            index = CollectionTracks.IndexOf(track);
            if (index < 0)
            {
                index = targetQueue.FindIndex(t => Track.IsSameTrackId(t.Id, track.Id));
            }
        }
        else
        {
            targetQueue = PopularTracks.ToList();
            index = targetQueue.FindIndex(t => Track.IsSameTrackId(t.Id, track.Id));
        }

        if (index < 0) index = 0;

        _audioPlayer.CurrentPlaybackMode = PlaybackMode.Custom;
        await _audioPlayer.PlayQueueAsync(targetQueue, index).ConfigureAwait(false);
    }

    [RelayCommand]
    public async Task ToggleLikeArtistAsync()
    {
        if (ArtistId <= 0) return;

        bool targetLiked = !IsLiked;
        IsLiked = targetLiked;

        try
        {
            if (targetLiked)
            {
                await _musicService.LikeArtistAsync(ArtistId).ConfigureAwait(false);
            }
            else
            {
                await _musicService.UnlikeArtistAsync(ArtistId).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ToggleLikeArtist Error] {ex.Message}");
            RunOnUi(() => IsLiked = !targetLiked);
        }
    }

    [RelayCommand]
    public async Task ToggleLikeTrackAsync(Track? track)
    {
        if (track == null) return;

        bool newLiked = !track.IsLiked;
        bool saved = newLiked
            ? await _musicService.LikeTrackAsync(track.LibraryTrackId)
            : await _musicService.UnlikeTrackAsync(track.LibraryTrackId);
        if (saved)
        {
            track.IsLiked = newLiked;
        }
    }

    [RelayCommand]
    public async Task OpenAlbumAsync(Album? album)
    {
        if (album == null) return;
        await _navigationService.NavigateToAlbumAsync(album).ConfigureAwait(false);
    }

    [RelayCommand]
    public void GoBack()
    {
        if (IsAllTracksViewOpen)
        {
            CloseAllTracksView();
            return;
        }
        if (_navigationService.GoBack()) return;
        string? targetTag = PreviousPageTag;
        PreviousPageTag = null;

        if (!string.IsNullOrEmpty(targetTag))
        {
            _navigationService.NavigateToTag(targetTag);
        }
        else
        {
            _navigationService.NavigateToTag("Search");
        }
    }
}
