#nullable enable

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YMusic.WinUI.Helpers;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI.ViewModels;

public sealed partial class LikedTracksViewModel : BaseViewModel
{
    private readonly IYandexMusicService _musicService;
    private readonly IAudioPlayerService _audioPlayer;
    private readonly ICredentialStorageService _credentialStorage;
    private readonly ITrackPlaybackCoordinator _playbackCoordinator;

    private readonly List<Track> _allTracks = new();
    private CancellationTokenSource? _loadCts;
    private readonly TrackListFilter _filter;
    [ObservableProperty]
    private int _sortIndex;
    public TrackSortLabels SortLabels => new(Loc);
    private int _loadGeneration;

    public BulkObservableCollection<Track> FilteredTracks { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchFilter))]
    private string _searchFilter = string.Empty;

    public bool HasSearchFilter => !string.IsNullOrWhiteSpace(SearchFilter);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormattedTotalTracks))]
    private int _totalTrackCount;

    public string FormattedTotalTracks => PluralizationHelper.FormatTrackCount(TotalTrackCount);
    public string PageTitle => App.Loc?.GetString("Nav_Likes") ?? (Loc?.CurrentLanguage == "en" ? "Liked Tracks" : "Любимые треки");

    public string PlayAllText => Loc?.CurrentLanguage == "en" ? "Play All" : "Слушать всё";
    public string ShuffleText => Loc?.CurrentLanguage == "en" ? "Shuffle" : "Перемешать";
    public string RefreshTooltip => Loc?.CurrentLanguage == "en" ? "Refresh tracks" : "Обновить треки";
    public string FilterPlaceholder => Loc?.CurrentLanguage == "en" ? "Filter tracks..." : "Поиск по трекам...";
    public string ErrorTitle => Loc?.CurrentLanguage == "en" ? "Error Loading Tracks" : "Ошибка при загрузке треков";

    protected override void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(FormattedTotalTracks));
        OnPropertyChanged(nameof(PlayAllText));
        OnPropertyChanged(nameof(ShuffleText));
        OnPropertyChanged(nameof(RefreshTooltip));
        OnPropertyChanged(nameof(FilterPlaceholder));
        OnPropertyChanged(nameof(SortLabels));
        OnPropertyChanged(nameof(ErrorTitle));
        foreach (var t in FilteredTracks) t.RefreshLocalizedProperties();
    }

    [ObservableProperty]
    private Track? _currentlyPlayingTrack;

    public bool HasLoaded { get; private set; }

    public LikedTracksViewModel(
        IYandexMusicService musicService,
        IAudioPlayerService audioPlayer,
        ICredentialStorageService credentialStorage,
        IAudioCacheService cache,
        ITrackPlaybackCoordinator playbackCoordinator)
    {
        _musicService = musicService;
        _audioPlayer = audioPlayer;
        _credentialStorage = credentialStorage;
        _playbackCoordinator = playbackCoordinator;
        _filter = new TrackListFilter(cache, playbackCoordinator);

        _playbackCoordinator.Register(FilteredTracks);

        _currentlyPlayingTrack = _audioPlayer.CurrentTrack;
        _audioPlayer.CurrentTrackChanged += (_, track) =>
        {
            RunOnUi(() => CurrentlyPlayingTrack = track);
        };

        _musicService.TrackLikeChanged += OnTrackLikeChanged;
    }

    private void OnTrackLikeChanged(object? sender, (string TrackId, bool IsLiked) e)
    {
        _ = HandleTrackLikeChangedAsync(e.TrackId, e.IsLiked);
    }

    private async Task HandleTrackLikeChangedAsync(string trackId, bool isLiked)
    {
        var session = _musicService.SessionToken;
        try
        {
            if (isLiked)
            {
                Track? trackToAdd = null;
                if (_audioPlayer.CurrentTrack != null && Track.IsSameTrackId(_audioPlayer.CurrentTrack.Id, trackId))
                {
                    trackToAdd = _audioPlayer.CurrentTrack;
                }
                else
                {
                    try
                    {
                        var fetched = await _musicService.GetTracksAsync(new[] { trackId }, session).ConfigureAwait(false);
                        trackToAdd = fetched.FirstOrDefault();
                    }
                    catch
                    {
                    }
                }

                if (trackToAdd != null)
                {
                    RunOnUi(() =>
                    {
                        if (session.IsCancellationRequested || !_musicService.IsTrackLiked(trackId)) return;

                        var existing = _allTracks.FirstOrDefault(t => Track.IsSameTrackId(t.Id, trackToAdd.Id));
                        if (existing != null)
                        {
                            _allTracks.Remove(existing);
                        }
                        _allTracks.Insert(0, trackToAdd);
                        TotalTrackCount = _allTracks.Count;

                        ApplyFilter();
                    });
                }
            }
            else
            {
                RunOnUi(() =>
                {
                    if (session.IsCancellationRequested) return;
                    var existing = _allTracks.FirstOrDefault(t => Track.IsSameTrackId(t.Id, trackId));
                    if (existing != null)
                    {
                        _allTracks.Remove(existing);
                        TotalTrackCount = _allTracks.Count;
                    }

                    ApplyFilter();
                });
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[LikedTracksViewModel] TrackLikeChanged error: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task LoadTracksAsync()
    {
        int generation = Interlocked.Increment(ref _loadGeneration);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_musicService.SessionToken);
        var oldCts = Interlocked.Exchange(ref _loadCts, cts);
        if (oldCts != null) { try { oldCts.Cancel(); } catch { } }
        var token = cts.Token;

        SetBusy(true);
        ClearError();
        try
        {
            string? userId = _credentialStorage.GetUserId();
            if (string.IsNullOrWhiteSpace(userId))
            {
                var profile = await _musicService.GetAccountStatusAsync(token);
                if (token.IsCancellationRequested || generation != _loadGeneration) return;
                if (profile == null || string.IsNullOrWhiteSpace(profile.UserId))
                {
                    SetError("User ID not available. Please log in.");
                    return;
                }
                userId = profile.UserId;
                _credentialStorage.SaveUserId(userId);
            }

            var likedIds = await _musicService.GetLikedTrackIdsAsync(userId, token);
            if (token.IsCancellationRequested || generation != _loadGeneration) return;

            if (likedIds.Count == 0)
            {
                RunOnUi(() =>
                {
                    if (generation != _loadGeneration) return;
                    _filter.Invalidate();
                    _allTracks.Clear();
                    FilteredTracks.ReplaceAll(Array.Empty<Track>());
                    TotalTrackCount = 0;
                    HasLoaded = true;
                });
                return;
            }

            var tracks = await _musicService.GetTracksAsync(likedIds, token);
            if (token.IsCancellationRequested || generation != _loadGeneration) return;

            RunOnUi(() =>
            {
                if (generation != _loadGeneration) return;
                _filter.Invalidate();
                _allTracks.Clear();
                _allTracks.AddRange(tracks);
                TotalTrackCount = _allTracks.Count;
                ApplyFilter();
                HasLoaded = true;
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (generation == _loadGeneration)
            {
                SetError($"Failed to load liked tracks: {ex.Message}");
            }
        }
        finally
        {
            if (generation == _loadGeneration)
            {
                SetBusy(false);
            }
            Interlocked.CompareExchange(ref _loadCts, null, cts);
            cts.Dispose();
        }
    }

    public event EventHandler? FilterApplied;

    partial void OnSearchFilterChanged(string value) => ApplyFilter(debounce: true, scrollToTop: true);
    partial void OnSortIndexChanged(int value) => ApplyFilter(scrollToTop: true);

    private void ApplyFilter(bool debounce = false, bool scrollToTop = false)
    {
        Action? onApplied = scrollToTop ? () => FilterApplied?.Invoke(this, EventArgs.Empty) : null;
        _ = _filter.ApplyAsync(_allTracks, FilteredTracks, SearchFilter, SortIndex, debounce, onApplied);
    }

    [RelayCommand]
    private async Task PlayTrackAsync(Track? track)
    {
        if (track == null)
        {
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

        _audioPlayer.CurrentPlaybackMode = PlaybackMode.LikedTracks;
        var queue = FilteredTracks.ToList();
        int idx = queue.FindIndex(t => Track.IsSameTrackId(t.Id, track.Id));
        if (idx < 0) return;
        await _audioPlayer.PlayQueueAsync(queue, idx);
    }

    [RelayCommand]
    private async Task PlayAllAsync()
    {
        if (FilteredTracks.Count > 0)
        {
            _audioPlayer.CurrentPlaybackMode = PlaybackMode.LikedTracks;
            await _audioPlayer.PlayQueueAsync(FilteredTracks, 0);
        }
    }

    [RelayCommand]
    private async Task ShufflePlayAllAsync()
    {
        if (FilteredTracks.Count > 0)
        {
            _audioPlayer.CurrentPlaybackMode = PlaybackMode.LikedTracks;
            _audioPlayer.IsShuffle = true;
            await _audioPlayer.PlayQueueAsync(FilteredTracks, 0);
        }
    }

    [RelayCommand]
    private async Task UnlikeTrackAsync(Track? track)
    {
        if (track == null) return;
        await _musicService.UnlikeTrackAsync(track.LibraryTrackId).ConfigureAwait(false);
    }

    public void Reset()
    {
        Interlocked.Increment(ref _loadGeneration);
        var load = Interlocked.Exchange(ref _loadCts, null);
        try { load?.Cancel(); } catch (ObjectDisposedException) { }
        RunOnUi(() =>
        {
            SetBusy(false);
            SearchFilter = string.Empty;
            ClearError();
            HasLoaded = false;
            _filter.Invalidate();
            _allTracks.Clear();
            FilteredTracks.Clear();
            TotalTrackCount = 0;
        });
    }
}
