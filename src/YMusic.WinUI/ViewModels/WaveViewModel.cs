#nullable enable

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI.ViewModels;

public sealed partial class WaveViewModel : BaseViewModel
{
    private readonly IYandexMusicService _musicService;
    private readonly IAudioPlayerService _audioPlayer;
    private readonly ITrackPlaybackCoordinator _playbackCoordinator;

    private string? _currentBatchId;
    private string? _currentRadioSessionId;
    private volatile bool _isWaveActive;
    private int _isReplenishing;
    private CancellationTokenSource _waveCts = new();
    private string? _lastFeedbackSentTrackId;
    private readonly object _historyLock = new();
    private readonly Queue<string> _recentTrackIdOrder = new();
    private readonly HashSet<string> _recentTrackIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _sessionQueueRotorIds = new();
    private readonly Dictionary<string, string> _trackBatchIds = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxRecentTrackHistory = 200;
    private const int MaxSessionQueueIds = 30;

    public ObservableCollection<WavePreset> Presets { get; } = new();
    public BulkObservableCollection<Track> UpcomingTracks { get; } = new();

    [ObservableProperty]
    private WavePreset _selectedPreset;

    partial void OnSelectedPresetChanged(WavePreset value)
    {
        if (value != null)
        {
            foreach (var p in Presets)
            {
                p.IsSelected = (p == value || (!string.IsNullOrEmpty(p.Id) && string.Equals(p.Id, value.Id, StringComparison.OrdinalIgnoreCase)));
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LikeGlyph))]
    [NotifyPropertyChangedFor(nameof(LikeTooltip))]
    private bool _isCurrentTrackLiked;

    public string LikeGlyph => IsCurrentTrackLiked ? "\uEB52" : "\uEB51";

    private string GetLoc(string key, string fallback)
    {
        var val = Loc?[key];
        return (!string.IsNullOrEmpty(val) && val != key) ? val : fallback;
    }

    public string LikeTooltip => IsCurrentTrackLiked ? GetLoc("Common_RemoveFavorite", "Удалить из избранного") : GetLoc("Common_AddFavorite", "В избранное (Обучать волну)");

    public string WaveTitleText => GetLoc("Wave_Title", "Моя волна");
    public string WaveSubtitleText => GetLoc("Wave_Subtitle", "Бесконечный персональный поток музыки");

    public string MoodAndActivityTitle => Loc?.CurrentLanguage == "en" ? "Mood & Activity" : "Настроение и занятия";
    public string UpNextTitle => Loc?.CurrentLanguage == "en" ? "Up Next in My Wave" : "Следующие треки в Моей волне";
    public string PlayPauseTooltip => Loc?.CurrentLanguage == "en" ? "Play / Pause" : "Воспроизведение / Пауза";
    public string NextTrackTooltip => Loc?.CurrentLanguage == "en" ? "Next Track" : "Следующий трек";
    public string DislikeTooltip => Loc?.CurrentLanguage == "en" ? "Dislike & Skip" : "Не нравится (пропустить)";

    [ObservableProperty]
    private Track? _currentTrack;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayPauseGlyph))]
    private bool _isPlaying;

    public bool IsWavePlaying => _isWaveActive && IsPlaying && _audioPlayer.CurrentPlaybackMode == PlaybackMode.Wave;

    public string PlayPauseGlyph => IsWavePlaying ? "\uE769" : "\uE768";

    [ObservableProperty]
    private bool _isWaveActiveState;

    [ObservableProperty]
    private string _statusText = (App.Loc?.CurrentLanguage == "en")
        ? "Press Play to start your infinite personalized stream"
        : "Нажмите Play для запуска бесконечного персонального потока";

    public WaveViewModel(
        IYandexMusicService musicService,
        IAudioPlayerService audioPlayer,
        ITrackPlaybackCoordinator playbackCoordinator)
    {
        _musicService = musicService;
        _audioPlayer = audioPlayer;
        _playbackCoordinator = playbackCoordinator;

        _playbackCoordinator.Register(UpcomingTracks);

        InitializePresets();
        _selectedPreset = Presets[0];
        Presets[0].IsSelected = true;

        _currentTrack = _audioPlayer.CurrentTrack;
        _isCurrentTrackLiked = _currentTrack != null && _musicService.IsTrackLiked(_currentTrack.Id);
        _isPlaying = _audioPlayer.IsPlaying;

        _audioPlayer.CurrentTrackChanged += OnAudioPlayerCurrentTrackChanged;
        _audioPlayer.TrackEnded += OnAudioPlayerTrackEnded;
        _audioPlayer.QueueChanged += OnQueueChanged;
        _audioPlayer.IsPlayingChanged += (_, playing) => RunOnUi(() =>
        {
            IsPlaying = playing;
            OnPropertyChanged(nameof(IsWavePlaying));
            OnPropertyChanged(nameof(PlayPauseGlyph));
        });

        _audioPlayer.PlaybackModeChanged += OnPlaybackModeChanged;

        _musicService.TrackLikeChanged += (_, e) =>
        {
            RunOnUi(() =>
            {
                if (Track.IsSameTrackId(CurrentTrack?.Id, e.TrackId))
                {
                    IsCurrentTrackLiked = e.IsLiked;
                }
            });
        };

        _musicService.LikedTracksLoaded += (_, _) =>
        {
            RunOnUi(() =>
            {
                if (CurrentTrack != null)
                {
                    IsCurrentTrackLiked = _musicService.IsTrackLiked(CurrentTrack.Id);
                }
            });
        };
    }

    private void OnPlaybackModeChanged(object? sender, PlaybackMode mode)
    {
        if (mode != PlaybackMode.Wave) DeactivateWave();
    }

    public void DeactivateWave()
    {
        var (gen, _) = BeginWaveSession();
        RunOnUi(() =>
        {
            if (gen != _waveStartGeneration) return;
            SetBusy(false);
            IsWaveActiveState = false;
            UpcomingTracks.Clear();
            StatusText = Loc?.CurrentLanguage == "en"
                ? "Press Play to start your infinite personalized stream"
                : "Нажмите Play для запуска бесконечного персонального потока";
            OnPropertyChanged(nameof(IsWavePlaying));
            OnPropertyChanged(nameof(PlayPauseGlyph));
        });
    }

    public void SyncPlayerState()
    {
        CurrentTrack = _audioPlayer.CurrentTrack;
        IsPlaying = _audioPlayer.IsPlaying;
        IsCurrentTrackLiked = CurrentTrack != null && _musicService.IsTrackLiked(CurrentTrack.Id);

        if (_audioPlayer.CurrentPlaybackMode != PlaybackMode.Wave)
        {
            if (_isWaveActive) DeactivateWave();
            return;
        }
        else
        {
            _isWaveActive = true;
            IsWaveActiveState = true;
            SyncUpcomingTracks();
            StatusText = Loc?.CurrentLanguage == "en"
                ? $"\"{SelectedPreset.Title}\" wave active"
                : $"Волна «{SelectedPreset.Title}» активна";
        }

        OnPropertyChanged(nameof(IsWavePlaying));
        OnPropertyChanged(nameof(PlayPauseGlyph));
    }

    private void InitializePresets()
    {
        Presets.Clear();

        // 1. Характер и Главное
        Presets.Add(new WavePreset
        {
            Id = "onyourwave",
            Title = "My Wave",
            Description = "Personal stream tailored to your music taste",
            StationType = "user",
            StationTag = "onyourwave",
            Glyph = "\uE93E",
            Category = "diversity",
            GradientStart = "#FF0844",
            GradientEnd = "#FFB199"
        });

        Presets.Add(new WavePreset
        {
            Id = "favorite",
            Title = "Favorites",
            Description = "Familiar tracks you already love and listen to",
            StationType = "personal",
            StationTag = "collection",
            Glyph = "\uEB52",
            Category = "diversity",
            GradientStart = "#FF416C",
            GradientEnd = "#FF4B2B"
        });

        Presets.Add(new WavePreset
        {
            Id = "discover",
            Title = "Discover",
            Description = "Fresh tracks and unexpected musical discoveries",
            StationType = "personal",
            StationTag = "never-heard",
            Glyph = "\uE774",
            Category = "diversity",
            GradientStart = "#8A2387",
            GradientEnd = "#E94057"
        });

        Presets.Add(new WavePreset
        {
            Id = "popular",
            Title = "Popular",
            Description = "Mainstream trending hits and chart toppers",
            StationType = "personal",
            StationTag = "hits",
            Glyph = "\uE735",
            Category = "diversity",
            GradientStart = "#F7971E",
            GradientEnd = "#FFD200"
        });

        // 2. Настроение
        Presets.Add(new WavePreset
        {
            Id = "energetic",
            Title = "Energetic",
            Description = "Upbeat drive and high energy rhythms",
            StationType = "mood",
            StationTag = "energetic",
            Glyph = "\uE8EC",
            Category = "mood",
            GradientStart = "#F857A6",
            GradientEnd = "#FF5858"
        });

        Presets.Add(new WavePreset
        {
            Id = "calm",
            Title = "Calm",
            Description = "Relaxing chill, soft ambient and melodic vibes",
            StationType = "mood",
            StationTag = "calm",
            Glyph = "\uE945",
            Category = "mood",
            GradientStart = "#00C9FF",
            GradientEnd = "#92FE9D"
        });

        Presets.Add(new WavePreset
        {
            Id = "fun",
            Title = "Cheerful",
            Description = "Feel-good joyful melodies and positive vibes",
            StationType = "mood",
            StationTag = "happy",
            Glyph = "\uE170",
            Category = "mood",
            GradientStart = "#FFB75E",
            GradientEnd = "#ED8F03"
        });

        Presets.Add(new WavePreset
        {
            Id = "sad",
            Title = "Melancholic",
            Description = "Deep emotional and melancholic compositions",
            StationType = "mood",
            StationTag = "sad",
            Glyph = "\uE1B8",
            Category = "mood",
            GradientStart = "#3A6073",
            GradientEnd = "#3A7BD5"
        });

        // 3. Занятие
        Presets.Add(new WavePreset
        {
            Id = "work",
            Title = "Focus",
            Description = "Deep focus, concentration and flow for work",
            StationType = "activity",
            StationTag = "work-background",
            Glyph = "\uE82D",
            Category = "activity",
            GradientStart = "#654EA3",
            GradientEnd = "#EAAFC8"
        });

        // 4. Язык
        Presets.Add(new WavePreset
        {
            Id = "without-words",
            Title = "Instrumental",
            Description = "Atmospheric tracks without vocals or lyrics",
            StationType = "local-language",
            StationTag = "instrumental",
            Glyph = "\uE8D6",
            Category = "language",
            GradientStart = "#11998E",
            GradientEnd = "#38EF7D"
        });

        Presets.Add(new WavePreset
        {
            Id = "russian",
            Title = "Russian",
            Description = "Only Russian language music and artists",
            StationType = "local-language",
            StationTag = "russian",
            Glyph = "\uE774",
            Category = "language",
            GradientStart = "#0052D4",
            GradientEnd = "#4364F7"
        });

        Presets.Add(new WavePreset
        {
            Id = "not-russian",
            Title = "International",
            Description = "Worldwide global hits and foreign languages",
            StationType = "local-language",
            StationTag = "english",
            Glyph = "\uE774",
            Category = "language",
            GradientStart = "#7F00FF",
            GradientEnd = "#E100FF"
        });

        // 5. Популярные жанры
        Presets.Add(new WavePreset
        {
            Id = "rock",
            Title = "Rock",
            Description = "Drive, guitar riffs and rock anthems",
            StationType = "genre",
            StationTag = "allrock",
            Glyph = "\uE8D6",
            Category = "genre",
            GradientStart = "#EB3349",
            GradientEnd = "#F45C43"
        });

        Presets.Add(new WavePreset
        {
            Id = "electronic",
            Title = "Electronic",
            Description = "Synth, house, techno and EDM beats",
            StationType = "genre",
            StationTag = "electronic",
            Glyph = "\uE8EC",
            Category = "genre",
            GradientStart = "#4E54C8",
            GradientEnd = "#8F94FB"
        });

        Presets.Add(new WavePreset
        {
            Id = "hiphop",
            Title = "Hip-Hop",
            Description = "Rap beats, trap rhythms and urban flow",
            StationType = "genre",
            StationTag = "rap",
            Glyph = "\uE720",
            Category = "genre",
            GradientStart = "#11998E",
            GradientEnd = "#38EF7D"
        });

        Presets.Add(new WavePreset
        {
            Id = "indie",
            Title = "Indie",
            Description = "Original independent indie rock and pop",
            StationType = "genre",
            StationTag = "indie",
            Glyph = "\uE790",
            Category = "genre",
            GradientStart = "#D31027",
            GradientEnd = "#EA384D"
        });

        RefreshPresetNames();
    }

    private void RefreshPresetNames()
    {
        bool isEn = Loc?.CurrentLanguage == "en";
        foreach (var p in Presets)
        {
            var key = !string.IsNullOrEmpty(p.Id) ? p.Id : p.StationTag;
            switch (key)
            {
                case "onyourwave":
                    p.Title = isEn ? "My Wave" : "Моя волна";
                    p.Description = isEn ? "Personal stream tailored to your music taste" : "Персональный поток по вашему вкусу";
                    break;
                case "favorite":
                case "collection":
                    p.Title = isEn ? "Favorites" : "Любимое";
                    p.Description = isEn ? "Familiar tracks you already love and listen to" : "Знакомые треки из вашей коллекции и лайков";
                    break;
                case "discover":
                case "never-heard":
                    p.Title = isEn ? "Discover" : "Незнакомое";
                    p.Description = isEn ? "Fresh tracks and unexpected musical discoveries" : "Новая музыка и неожиданные открытия";
                    break;
                case "popular":
                case "hits":
                    p.Title = isEn ? "Popular" : "Популярное";
                    p.Description = isEn ? "Mainstream trending hits and chart toppers" : "Главные тренды и громкие хиты";
                    break;
                case "energetic":
                    p.Title = isEn ? "Energetic" : "Бодрое";
                    p.Description = isEn ? "Upbeat drive and high energy rhythms" : "Энергичный бит и танцевальный ритм";
                    break;
                case "calm":
                    p.Title = isEn ? "Calm" : "Спокойное";
                    p.Description = isEn ? "Relaxing chill, soft ambient and melodic vibes" : "Расслабляющий чилл, мягкий эмбиент и уют";
                    break;
                case "fun":
                case "happy":
                    p.Title = isEn ? "Cheerful" : "Весёлое";
                    p.Description = isEn ? "Feel-good joyful melodies and positive vibes" : "Позитивное настроение и праздничный вайб";
                    break;
                case "sad":
                    p.Title = isEn ? "Melancholic" : "Грустное";
                    p.Description = isEn ? "Deep emotional and melancholic compositions" : "Светлая меланхолия и глубокие треки";
                    break;
                case "workbackground":
                case "work":
                case "work-background":
                    p.Title = isEn ? "Focus" : "Работа";
                    p.Description = isEn ? "Deep focus, concentration and flow for work" : "Концентрация, фокус и продуктивность";
                    break;
                case "without-words":
                case "instrumental":
                    p.Title = isEn ? "Instrumental" : "Без слов";
                    p.Description = isEn ? "Atmospheric tracks without vocals or lyrics" : "Инструментальные треки без вокала";
                    break;
                case "russian":
                    p.Title = isEn ? "Russian" : "На русском";
                    p.Description = isEn ? "Only Russian language music and artists" : "Только русскоязычные исполнители";
                    break;
                case "not-russian":
                case "english":
                    p.Title = isEn ? "International" : "Иностранное";
                    p.Description = isEn ? "Worldwide global hits and foreign languages" : "Музыка на иностранных языках";
                    break;
                case "rock":
                case "allrock":
                    p.Title = isEn ? "Rock" : "Рок";
                    p.Description = isEn ? "Drive, guitar riffs and rock anthems" : "Драйв, гитарные риффы и рок-хиты";
                    break;
                case "electronic":
                    p.Title = isEn ? "Electronic" : "Электроника";
                    p.Description = isEn ? "Synth, house, techno and EDM beats" : "Синты, хаус, техно и клубный бит";
                    break;
                case "hiphop":
                case "rap":
                    p.Title = isEn ? "Hip-Hop" : "Хип-хоп";
                    p.Description = isEn ? "Rap beats, trap rhythms and urban flow" : "Рэп-биты, трэп и уличный флоу";
                    break;
                case "indie":
                    p.Title = isEn ? "Indie" : "Инди";
                    p.Description = isEn ? "Original independent indie rock and pop" : "Самобытный инди-рок и независимая сцена";
                    break;
            }
        }
        OnPropertyChanged(nameof(SelectedPreset));
    }

    protected override void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(WaveTitleText));
        OnPropertyChanged(nameof(WaveSubtitleText));
        OnPropertyChanged(nameof(MoodAndActivityTitle));
        OnPropertyChanged(nameof(UpNextTitle));
        OnPropertyChanged(nameof(PlayPauseTooltip));
        OnPropertyChanged(nameof(NextTrackTooltip));
        OnPropertyChanged(nameof(DislikeTooltip));
        OnPropertyChanged(nameof(LikeTooltip));
        foreach (var t in UpcomingTracks) t.RefreshLocalizedProperties();
        RefreshPresetNames();
        if (!_isWaveActive)
        {
            StatusText = Loc?.CurrentLanguage == "en"
                ? "Press Play to start your infinite personalized stream"
                : "Нажмите Play для запуска бесконечного персонального потока";
        }
        else
        {
            StatusText = Loc?.CurrentLanguage == "en"
                ? $"\"{SelectedPreset.Title}\" wave active"
                : $"Волна «{SelectedPreset.Title}» активна";
        }
    }

    private volatile int _waveStartGeneration;

    // Both initial requests and continuations belong to one station generation.
    private (int Generation, CancellationToken Token) BeginWaveSession()
    {
        CancellationTokenSource old;
        (int, CancellationToken) session;
        lock (_historyLock)
        {
            old = _waveCts;
            _waveCts = new CancellationTokenSource();
            session = (++_waveStartGeneration, _waveCts.Token);
            _isWaveActive = false;
            _isReplenishing = 0;
        }
        old.Cancel();
        old.Dispose();
        return session;
    }

    [RelayCommand]
    public async Task StartWaveAsync(WavePreset? preset = null)
    {
        var (gen, token) = BeginWaveSession();
        var targetPreset = preset ?? SelectedPreset;
        SelectedPreset = targetPreset;

        SetBusy(true);
        ClearError();
        RunOnUi(() => StatusText = Loc?.CurrentLanguage == "en"
            ? $"Tuning tracks for \"{targetPreset.Title}\"..."
            : $"Подбираем треки для «{targetPreset.Title}»...");

        try
        {
            var seeds = BuildPresetSeeds(targetPreset);
            var stationResult = await FetchInitialWaveTracksAsync(targetPreset.StationType, targetPreset.StationTag, seeds, token).ConfigureAwait(false);
            if (gen != _waveStartGeneration) return;

            if (stationResult?.Sequence == null || stationResult.Sequence.Count == 0)
            {
                SetError("Could not retrieve tracks from station. Please try again.");
                RunOnUi(() => StatusText = Loc?.CurrentLanguage == "en" ? "Ready to play" : "Готово к запуску");
                return;
            }

            var tracks = FilterWaveTracks(stationResult.Sequence, targetPreset.StationTag, allowRecentFallback: true);
            if (tracks.Count == 0)
            {
                SetError("No playable tracks received in station response.");
                RunOnUi(() => StatusText = Loc?.CurrentLanguage == "en" ? "Ready to play" : "Готово к запуску");
                return;
            }

            if (!TryActivateStation(gen, stationResult, tracks)) return;

            RunOnUi(() =>
            {
                if (gen != _waveStartGeneration) return;
                UpcomingTracks.Clear();
                foreach (var t in tracks.Skip(1))
                {
                    UpcomingTracks.Add(t);
                }
                IsWaveActiveState = true;
                StatusText = Loc?.CurrentLanguage == "en"
                    ? $"\"{targetPreset.Title}\" wave active"
                    : $"Волна «{targetPreset.Title}» активна";
                OnPropertyChanged(nameof(IsWavePlaying));
                OnPropertyChanged(nameof(PlayPauseGlyph));
            });

            await PlayStationQueueAsync(gen, tracks).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (gen == _waveStartGeneration)
            {
                SetError($"Error starting My Wave: {ex.Message}");
                RunOnUi(() => StatusText = Loc?.CurrentLanguage == "en" ? "Ready to play" : "Готово к запуску");
            }
        }
        finally
        {
            if (gen == _waveStartGeneration)
            {
                SetBusy(false);
            }
        }
    }

    [RelayCommand]
    public async Task StartWaveForTrackAsync(Track? track = null)
    {
        track ??= _audioPlayer.CurrentTrack;
        if (track == null) return;

        var (gen, token) = BeginWaveSession();
        var isEn = Loc?.CurrentLanguage == "en";
        var trackTitle = !string.IsNullOrWhiteSpace(track.Title) ? track.Title : "Трек";
        var trackPreset = new WavePreset
        {
            Title = isEn ? $"Wave by \"{trackTitle}\"" : $"Волна по треку «{trackTitle}»",
            Description = track.ArtistNames ?? (isEn ? "Personal stream" : "Персональный поток"),
            StationType = "track",
            StationTag = track.Id,
            Glyph = "\uE93E",
            GradientStart = "#FF512F",
            GradientEnd = "#DD2476"
        };

        SelectedPreset = trackPreset;

        SetBusy(true);
        ClearError();
        StatusText = isEn
            ? $"Tuning tracks for \"{trackTitle}\"..."
            : $"Подбираем треки для «{trackTitle}»...";

        try
        {
            var stationResult = await FetchInitialWaveTracksAsync("track", track.Id, new[] { $"track:{track.Id}" }, token).ConfigureAwait(false);
            if (gen != _waveStartGeneration) return;

            if (stationResult?.Sequence == null || stationResult.Sequence.Count == 0)
            {
                SetError(isEn ? "Could not retrieve tracks for this wave." : "Не удалось получить треки для волны.");
                return;
            }

            var tracks = FilterWaveTracks(stationResult.Sequence, track.Id, allowRecentFallback: true);
            if (tracks.Count == 0)
            {
                SetError(isEn ? "No playable tracks received in station response." : "В ответе станции нет доступных треков.");
                return;
            }

            if (!TryActivateStation(gen, stationResult, tracks)) return;

            if (_audioPlayer.CurrentTrack != null && Track.IsSameTrackId(_audioPlayer.CurrentTrack.Id, track.Id))
            {
                // Current track is already playing; keep it playing seamlessly and replace the upcoming queue
                var upcoming = tracks.Where(t => !Track.IsSameTrackId(t.Id, track.Id)).ToList();
                lock (_historyLock)
                {
                    if (gen != _waveStartGeneration) return;
                    _audioPlayer.ReplaceUpcomingQueue(upcoming);
                    RecordRecentTrack(track);
                }

                RunOnUi(() =>
                {
                    if (gen != _waveStartGeneration) return;
                    UpcomingTracks.Clear();
                    foreach (var t in upcoming)
                    {
                        UpcomingTracks.Add(t);
                    }
                    IsWaveActiveState = true;
                    StatusText = isEn
                        ? $"\"{trackPreset.Title}\" active"
                        : $"«{trackPreset.Title}» активна";
                    OnPropertyChanged(nameof(IsWavePlaying));
                    OnPropertyChanged(nameof(PlayPauseGlyph));
                });

                if (gen != _waveStartGeneration) return;
                if (!_audioPlayer.IsPlaying)
                {
                    _audioPlayer.Play();
                }

                // CurrentTrackChanged will not fire for an already-playing track, so send trackStarted here
                SendWaveFeedback("trackStarted", _audioPlayer.CurrentTrack, explicitBatchId: _currentBatchId);
            }
            else
            {
                // Different track or player was empty: start playback from the first track in sequence
                RunOnUi(() =>
                {
                    if (gen != _waveStartGeneration) return;
                    UpcomingTracks.Clear();
                    foreach (var t in tracks.Skip(1))
                    {
                        UpcomingTracks.Add(t);
                    }
                    IsWaveActiveState = true;
                    StatusText = isEn
                        ? $"\"{trackPreset.Title}\" active"
                        : $"«{trackPreset.Title}» активна";
                    OnPropertyChanged(nameof(IsWavePlaying));
                    OnPropertyChanged(nameof(PlayPauseGlyph));
                });

                await PlayStationQueueAsync(gen, tracks).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            if (gen == _waveStartGeneration) SetError($"Error starting track wave: {ex.Message}");
        }
        finally
        {
            if (gen == _waveStartGeneration) SetBusy(false);
        }
    }

    [RelayCommand]
    public void TogglePlayPause()
    {
        if (!_isWaveActive || _audioPlayer.CurrentPlaybackMode != PlaybackMode.Wave)
        {
            _ = StartWaveAsync();
            return;
        }

        _audioPlayer.TogglePlayPause();
    }

    [RelayCommand]
    public async Task NextWaveTrackAsync()
    {
        // AudioPlayerService.TrackEnded emits skip telemetry with exact played seconds
        await _audioPlayer.NextAsync().ConfigureAwait(false);
    }

    [RelayCommand]
    public async Task ToggleLikeAsync()
    {
        var track = _audioPlayer.CurrentTrack;
        if (track == null) return;

        if (IsCurrentTrackLiked)
        {
            await _musicService.UnlikeTrackAsync(track.LibraryTrackId);
            return;
        }

        bool saved = await _musicService.LikeTrackAsync(track.LibraryTrackId);
        if (saved && _isWaveActive && _audioPlayer.CurrentPlaybackMode == PlaybackMode.Wave &&
            ReferenceEquals(track, _audioPlayer.CurrentTrack))
        {
            SendWaveFeedback("like", track);
        }
    }

    [RelayCommand]
    public async Task PlayUpcomingTrackAsync(Track? track)
    {
        if (track == null) return;

        int index = UpcomingTracks.IndexOf(track);
        if (index < 0) return;

        // Tracks starting from the clicked track
        var tracksToPlay = UpcomingTracks.Skip(index).ToList();

        // Send skip feedback for the track currently playing
        if (_audioPlayer.CurrentTrack != null && _isWaveActive && _audioPlayer.CurrentPlaybackMode == PlaybackMode.Wave)
        {
            _lastFeedbackSentTrackId = _audioPlayer.CurrentTrack.Id;
            SendWaveFeedback("skip", _audioPlayer.CurrentTrack, totalPlayedSeconds: _audioPlayer.Position.TotalSeconds);
        }

        // Remove tracks up to and including the clicked one from UpcomingTracks
        RunOnUi(() =>
        {
            if (index + 1 >= UpcomingTracks.Count)
                UpcomingTracks.ReplaceAll(Array.Empty<Track>());
            else
                UpcomingTracks.ReplaceAll(UpcomingTracks.Skip(index + 1).ToList());
        });

        _isWaveActive = true;
        _audioPlayer.CurrentPlaybackMode = PlaybackMode.Wave;
        RunOnUi(() =>
        {
            IsWaveActiveState = true;
            OnPropertyChanged(nameof(IsWavePlaying));
            OnPropertyChanged(nameof(PlayPauseGlyph));
        });

        // Play the remaining queue starting with the clicked track (OnAudioPlayerCurrentTrackChanged sends trackStarted & replenishes)
        await _audioPlayer.PlayQueueAsync(tracksToPlay, 0).ConfigureAwait(false);
    }

    public void NotifyTrackDisliked(Track track)
    {
        if (track == null) return;
        _lastFeedbackSentTrackId = track.Id;
        SendWaveFeedback("dislike", track, totalPlayedSeconds: _audioPlayer.Position.TotalSeconds);
    }

    [RelayCommand]
    public async Task SendDislikeAndSkipAsync()
    {
        if (!_isWaveActive || _audioPlayer.CurrentPlaybackMode != PlaybackMode.Wave)
        {
            return;
        }

        if (_audioPlayer.CurrentTrack == null)
        {
            return;
        }

        var player = App.GetService<PlayerBarViewModel>();
        if (ReferenceEquals(player.CurrentTrack, _audioPlayer.CurrentTrack) && player.DislikeAndSkipCommand.CanExecute(null))
            await player.DislikeAndSkipCommand.ExecuteAsync(null);
    }

    private void OnQueueChanged(object? sender, EventArgs args)
    {
        if (!_isWaveActive || _audioPlayer.CurrentPlaybackMode != PlaybackMode.Wave) return;
        lock (_historyLock)
        {
            var retained = _audioPlayer.Queue.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var id in _trackBatchIds.Keys.Where(id => !retained.Contains(id)).ToArray())
                _trackBatchIds.Remove(id);
        }
        RunOnUi(SyncUpcomingTracks);
    }

    private void SyncUpcomingTracks()
    {
        if (!_isWaveActive || _audioPlayer.CurrentPlaybackMode != PlaybackMode.Wave) return;
        UpcomingTracks.ReplaceAll(_audioPlayer.UpcomingQueue.Select(entry => entry.Track));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _audioPlayer.QueueChanged -= OnQueueChanged;
            _audioPlayer.PlaybackModeChanged -= OnPlaybackModeChanged;
            _audioPlayer.TrackEnded -= OnAudioPlayerTrackEnded;
            _audioPlayer.CurrentTrackChanged -= OnAudioPlayerCurrentTrackChanged;
            lock (_historyLock)
            {
                _isWaveActive = false;
                _waveStartGeneration++;
            }
            _waveCts.Cancel();
            _waveCts.Dispose();
        }
        base.Dispose(disposing);
    }

    private void OnAudioPlayerTrackEnded(object? sender, (Track Track, double PlayedSeconds, bool WasSkipped) e)
    {
        if (!_isWaveActive || _audioPlayer.CurrentPlaybackMode != PlaybackMode.Wave)
        {
            return;
        }

        if (Track.IsSameTrackId(_lastFeedbackSentTrackId, e.Track.Id))
        {
            _lastFeedbackSentTrackId = null;
            return;
        }

        _lastFeedbackSentTrackId = e.Track.Id;
        var eventType = e.WasSkipped ? "skip" : "trackFinished";
        SendWaveFeedback(eventType, e.Track, totalPlayedSeconds: e.PlayedSeconds);
    }

    private void OnAudioPlayerCurrentTrackChanged(object? sender, Track? track)
    {
        if (_audioPlayer.CurrentPlaybackMode != PlaybackMode.Wave)
        {
            if (_isWaveActive || track == null)
            {
                DeactivateWave();
            }
            RunOnUi(() =>
            {
                CurrentTrack = track;
                IsCurrentTrackLiked = track != null && _musicService.IsTrackLiked(track.Id);
                OnPropertyChanged(nameof(IsWavePlaying));
                OnPropertyChanged(nameof(PlayPauseGlyph));
            });
            return;
        }

        RunOnUi(() =>
        {
            CurrentTrack = track;
            IsCurrentTrackLiked = track != null && _musicService.IsTrackLiked(track.Id);
            OnPropertyChanged(nameof(IsWavePlaying));
            OnPropertyChanged(nameof(PlayPauseGlyph));

            if (_isWaveActive && track != null)
            {
                SyncUpcomingTracks();
            }
        });

        if (!_isWaveActive || track == null)
        {
            return;
        }

        if (Track.IsSameTrackId(_lastFeedbackSentTrackId, track.Id))
        {
            _lastFeedbackSentTrackId = null;
        }

        RecordRecentTrack(track);
        SendWaveFeedback("trackStarted", track);

        // Check if we need to replenish the queue
        CheckReplenishWave();
    }

    private void CheckReplenishWave()
    {
        // CurrentIndex addresses the unshuffled list. Count remaining entries in play order.
        if (_isWaveActive && _audioPlayer.UpcomingQueue.Count <= 3)
        {
            int capturedGeneration;
            CancellationToken token;
            lock (_historyLock)
            {
                if (!_isWaveActive || _isReplenishing != 0) return;
                _isReplenishing = 1;
                capturedGeneration = _waveStartGeneration;
                token = _waveCts.Token;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    const int maxAttempts = 2;
                    for (int attempt = 0; attempt < maxAttempts; attempt++)
                    {
                        if (!_isWaveActive || _waveStartGeneration != capturedGeneration)
                        {
                            return;
                        }

                        var result = await FetchNextWaveBatchAsync(attempt > 0, token).ConfigureAwait(false);
                        if (!_isWaveActive || _waveStartGeneration != capturedGeneration)
                        {
                            return;
                        }

                        if (result?.Sequence == null || result.Sequence.Count == 0)
                        {
                            continue;
                        }

                        var existingIds = new HashSet<string>(_audioPlayer.Queue.Select(t => t.Id), StringComparer.OrdinalIgnoreCase);
                        var newTracks = FilterWaveTracks(
                            result.Sequence,
                            SelectedPreset.StationTag,
                            allowRecentFallback: attempt == maxAttempts - 1,
                            extraExcludedIds: existingIds);

                        if (newTracks.Count == 0) continue;
                        lock (_historyLock)
                        {
                            if (!_isWaveActive || _waveStartGeneration != capturedGeneration ||
                                _audioPlayer.CurrentPlaybackMode != PlaybackMode.Wave) return;
                            if (!string.IsNullOrEmpty(result.RadioSessionId)) _currentRadioSessionId = result.RadioSessionId;
                            if (!string.IsNullOrEmpty(result.BatchId)) _currentBatchId = result.BatchId;
                            RegisterBatchTracks(newTracks, result.BatchId ?? _currentBatchId);
                            _audioPlayer.AppendToQueue(newTracks);
                            break;
                        }
                    }
                }
                catch
                {
                    // Non-fatal, will retry on next track change
                }
                finally
                {
                    lock (_historyLock)
                        if (_waveStartGeneration == capturedGeneration) _isReplenishing = 0;
                }
            });
        }
    }

    private static List<string> BuildPresetSeeds(WavePreset preset)
    {
        if (preset.Seeds != null && preset.Seeds.Count > 0)
        {
            return preset.Seeds.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        }
        return new List<string> { $"{preset.StationType}:{preset.StationTag}" };
    }

    private static string FormatRotorTrackId(Track track)
    {
        if (track.Albums != null && track.Albums.Count > 0 && track.Albums[0].Id > 0)
        {
            return $"{track.Id}:{track.Albums[0].Id}";
        }
        return track.Id;
    }

    private async Task<RotorStationResult?> FetchInitialWaveTracksAsync(string stationType, string stationTag, IEnumerable<string> seeds, CancellationToken token)
    {
        var sessionResult = await _musicService.StartRotorSessionAsync(seeds, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (sessionResult?.Sequence != null && sessionResult.Sequence.Count > 0)
        {
            return sessionResult;
        }

        return await _musicService.GetRotorStationTracksAsync(stationType, stationTag, cancellationToken: token).ConfigureAwait(false);
    }

    private async Task<RotorStationResult?> FetchNextWaveBatchAsync(bool preferLegacyFallback, CancellationToken token)
    {
        if (!preferLegacyFallback && !string.IsNullOrWhiteSpace(_currentRadioSessionId))
        {
            List<string> queueSnapshot;
            lock (_historyLock)
            {
                queueSnapshot = _sessionQueueRotorIds.ToList();
            }

            if (queueSnapshot.Count == 0 && _audioPlayer.Queue.Count > 0)
            {
                queueSnapshot = _audioPlayer.Queue
                    .TakeLast(MaxSessionQueueIds)
                    .Select(FormatRotorTrackId)
                    .ToList();
            }

            var sessionResult = await _musicService.GetRotorSessionTracksAsync(_currentRadioSessionId, queueSnapshot, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (sessionResult?.Sequence != null && sessionResult.Sequence.Count > 0)
            {
                return sessionResult;
            }
        }

        // Use the LAST track in the active queue as the continuation cursor, not the currently playing track
        var lastQueueTrack = _audioPlayer.Queue.Count > 0
            ? _audioPlayer.Queue[^1]
            : _audioPlayer.CurrentTrack;
        var cursorId = lastQueueTrack != null ? FormatRotorTrackId(lastQueueTrack) : null;

        return await _musicService.GetRotorStationTracksAsync(
            SelectedPreset.StationType,
            SelectedPreset.StationTag,
            cursorId, cancellationToken: token).ConfigureAwait(false);
    }

    private bool TryActivateStation(int gen, RotorStationResult result, List<Track> tracks)
    {
        lock (_historyLock)
        {
            if (gen != _waveStartGeneration) return false;
            _currentRadioSessionId = result.RadioSessionId;
            _currentBatchId = result.BatchId;
            _lastFeedbackSentTrackId = null;
            _sessionQueueRotorIds.Clear();
            _trackBatchIds.Clear();
            _isWaveActive = true;
            _audioPlayer.CurrentPlaybackMode = PlaybackMode.Wave;
            RegisterBatchTracks(tracks, result.BatchId);
            SendWaveFeedback("radioStarted", track: null);
            return true;
        }
    }

    private Task PlayStationQueueAsync(int gen, List<Track> tracks)
    {
        lock (_historyLock)
            return gen == _waveStartGeneration ? _audioPlayer.PlayQueueAsync(tracks, 0) : Task.CompletedTask;
    }

    private void RegisterBatchTracks(IEnumerable<Track> tracks, string? batchId)
    {
        lock (_historyLock)
        {
            foreach (var t in tracks)
            {
                if (!string.IsNullOrWhiteSpace(batchId))
                {
                    _trackBatchIds[t.Id] = batchId;
                }

                var rotorId = FormatRotorTrackId(t);
                if (!_sessionQueueRotorIds.Contains(rotorId, StringComparer.OrdinalIgnoreCase))
                {
                    _sessionQueueRotorIds.Add(rotorId);
                    if (_sessionQueueRotorIds.Count > MaxSessionQueueIds)
                    {
                        _sessionQueueRotorIds.RemoveAt(0);
                    }
                }
            }
        }
    }

    private void RecordRecentTrack(Track track)
    {
        lock (_historyLock)
        {
            if (_recentTrackIds.Add(track.Id))
            {
                _recentTrackIdOrder.Enqueue(track.Id);
                while (_recentTrackIdOrder.Count > MaxRecentTrackHistory)
                {
                    var evicted = _recentTrackIdOrder.Dequeue();
                    _recentTrackIds.Remove(evicted);
                }
            }
        }
    }

    private List<Track> FilterWaveTracks(
        IEnumerable<RotorTrackItem> sequence,
        string stationTag,
        bool allowRecentFallback,
        HashSet<string>? extraExcludedIds = null)
    {
        bool isInstrumental = string.Equals(stationTag, "instrumental", StringComparison.OrdinalIgnoreCase);
        var candidates = new List<Track>();
        var seenInBatch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in sequence)
        {
            var t = item.Track;
            if (t == null || string.IsNullOrWhiteSpace(t.Id) || !t.Available)
            {
                continue;
            }
            if (!seenInBatch.Add(t.Id))
            {
                continue;
            }
            if (extraExcludedIds != null && extraExcludedIds.Contains(t.Id))
            {
                continue;
            }
            if (_musicService.IsTrackDisliked(t.Id))
            {
                continue;
            }
            if (isInstrumental && t.HasLyricsOnYandex)
            {
                continue;
            }
            candidates.Add(t);
        }

        List<Track> fresh;
        lock (_historyLock)
        {
            fresh = candidates.Where(t => !_recentTrackIds.Contains(t.Id)).ToList();
        }

        if (fresh.Count > 0 || !allowRecentFallback)
        {
            return fresh;
        }

        return candidates;
    }

    private void SendWaveFeedback(
        string eventType,
        Track? track,
        string? explicitBatchId = null,
        double? totalPlayedSeconds = null)
    {
        string? batchId = explicitBatchId;
        if (batchId == null && track != null)
        {
            lock (_historyLock)
            {
                _trackBatchIds.TryGetValue(track.Id, out batchId);
            }
            batchId ??= _currentBatchId;
        }

        string? rotorTrackId = track != null ? FormatRotorTrackId(track) : null;
        string from = $"desktop-home-rup_main-radio-{SelectedPreset.StationTag}";

        if (!string.IsNullOrWhiteSpace(_currentRadioSessionId))
        {
            _ = _musicService.SendRotorSessionFeedbackAsync(
                _currentRadioSessionId,
                eventType,
                rotorTrackId,
                batchId,
                totalPlayedSeconds,
                from);
        }
        else
        {
            _ = _musicService.SendRotorFeedbackAsync(
                eventType,
                SelectedPreset.StationType,
                SelectedPreset.StationTag,
                rotorTrackId,
                batchId,
                totalPlayedSeconds,
                from);
        }
    }
}
