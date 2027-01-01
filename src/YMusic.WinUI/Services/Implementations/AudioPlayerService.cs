#nullable enable

using System.Diagnostics;
using System.Security.Cryptography;
using Windows.Media;
using Windows.Media.Audio;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.Render;
using Windows.Storage.Streams;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI.Services.Implementations;

public sealed partial class AudioPlayerService : IAudioPlayerService
{
    private readonly IYandexMusicService _yandexMusicService;
    private readonly IEqualizerService _equalizerService;
    private readonly IPlaybackStateStorageService _playbackStateStorage;
    private readonly IFckCensorService _fckCensorService;
    private readonly IAudioCacheService _audioCacheService;
    private readonly ISettingsService _settingsService;
    private readonly ISloplessService _sloplessService;
    private readonly IPlaybackStatisticsService? _statisticsService;
    private readonly MediaPlayer _mediaPlayer;
    private readonly SystemMediaTransportControls _smtc;
    private readonly System.Timers.Timer _positionTimer;

    private AudioGraph? _audioGraph;
    private AudioDeviceOutputNode? _deviceOutput;
    private MediaSourceAudioInputNode? _currentInputNode;
    private MediaSourceAudioInputNode? _fadingOutNode;
    private MediaSource? _currentMediaSource;
    private MediaSource? _fadingOutMediaSource;
    private CancellationTokenSource? _crossfadeCts;
    private bool _isCrossfading => Volatile.Read(ref _crossfadeCts) != null;
    private EqualizerEffectDefinition? _eq1;
    private EqualizerEffectDefinition? _eq2;
    private EqualizerEffectDefinition? _eq3;

    private readonly object _queueLock = new();
    private readonly List<Track> _queue = new();
    private List<int> _playOrder = new();
    private int _orderIndex = -1;

    private Track? _currentTrack;
    private StreamAudioQuality? _currentQuality;
    private sealed record PreloadedTrack(string TrackId, string StreamUrl, StreamAudioQuality? Quality, AudioQualityPreference Preference);
    private volatile PreloadedTrack? _preloadedTrack;
    private string? _preloadTriggeredForTrackId;
    private volatile bool _isPreloading;
    private int _playRequestId = 0;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _preloadCts;
    private string? _losslessMediaFallbackTrackId;
    private EventHandler<string>? _settingChangedHandler;
    private EventHandler<string>? _trackReplacementChangedHandler;
    private EventHandler? _equalizerChangedHandler;
    private bool _isPlaying;
    private RepeatMode _repeatMode = RepeatMode.None;
    private bool _isShuffle;
    private volatile bool _isDisposed;
    private double _volume = 80.0;
    private double _currentTrackNormalizationGain = 1.0;
    private bool _isMuted;
    private TimeSpan _restoredPosition = TimeSpan.Zero;
    private DateTime _lastPeriodicSaveTime = DateTime.UtcNow;
    private readonly object _saveLock = new();
    private readonly object _saveTimerLock = new();
    private System.Threading.Timer? _debouncedSaveTimer;
    private int _consecutivePlaybackFailures = 0;

    public Track? CurrentTrack => _currentTrack;
    public StreamAudioQuality? CurrentQuality => _currentQuality;
    public bool IsPreloadingEnabled { get; set; } = true;
    private int _loadingRequestId;
    private bool _buffering;
    private long _lastAdvance;
    private long _lastSmtcTimelineTicks;
    private TimeSpan _lastPosition;
    private bool HasPendingLoad => Volatile.Read(ref _loadingRequestId) != 0;
    public bool IsTrackLoading => HasPendingLoad || _buffering;

    private void SetBuffering(bool value)
    {
        if (_buffering == value) return;
        _buffering = value;
        if (value) Interlocked.Increment(ref _stallCount);
        AudioDiagnosticsChanged?.Invoke(this, EventArgs.Empty);
        TrackLoadingChanged?.Invoke(this, EventArgs.Empty);
    }
    public event EventHandler? TrackLoadingChanged;

    private CancellationToken ResetLoadCts(bool createNew)
    {
        var next = createNew ? new CancellationTokenSource() : null;
        var prev = Interlocked.Exchange(ref _loadCts, next);
        if (prev != null)
        {
            try { prev.Cancel(); } catch { }
            try { prev.Dispose(); } catch { }
        }
        return next?.Token ?? CancellationToken.None;
    }

    private void CancelPendingPlayback()
    {
        SetBuffering(false);
        _lastAdvance = 0;
        Interlocked.Increment(ref _playRequestId);
        ResetLoadCts(createNew: false);
        if (Interlocked.Exchange(ref _loadingRequestId, 0) != 0)
            TrackLoadingChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool IsPreviousTrackTransition { get; private set; }
    public bool IsPlaying => _isPlaying;
    public TimeSpan Position
    {
        get
        {
            if (_currentInputNode is { } node)
            {
                try { return node.Position; }
                catch (Exception) when (_isDisposed || node != _currentInputNode || _recovering) { return _lastKnownPosition; }
            }
            if (_mediaPlayer.PlaybackSession.Position > TimeSpan.Zero)
            {
                return _mediaPlayer.PlaybackSession.Position;
            }
            return _restoredPosition;
        }
    }

    public TimeSpan Duration
    {
        get
        {
            if (_currentInputNode is { } node)
            {
                try { return node.Duration; }
                catch (Exception) when (_isDisposed || node != _currentInputNode || _recovering) { return _currentTrack?.Duration ?? TimeSpan.Zero; }
            }
            if (_currentTrack != null && _currentTrack.Duration > TimeSpan.Zero)
            {
                return _currentTrack.Duration;
            }
            return _mediaPlayer.PlaybackSession.NaturalDuration;
        }
    }

    private volatile bool _pauseAtTrackEnd;
    public bool PauseAtTrackEnd
    {
        get => _pauseAtTrackEnd;
        set => _pauseAtTrackEnd = value;
    }

    private double _sleepGain = 1;
    private double OutputGain => _isMuted ? 0 : _volume / 100 * _sleepGain;
    private double MediaGain => Math.Clamp(_volume / 100 * _currentTrackNormalizationGain, 0, 1) * _sleepGain;

    public void SetSleepGain(double gain)
    {
        _sleepGain = Math.Clamp(gain, 0, 1);
        if (_isDisposed) return;
        if (_deviceOutput is { } output) output.OutgoingGain = OutputGain;
        if (_currentInputNode == null) _mediaPlayer.Volume = MediaGain;
    }

    public double Volume
    {
        get => _volume;
        set
        {
            double clamped = Math.Clamp(value, 0.0, 100.0);
            if (Math.Abs(_volume - clamped) < 0.01) return;
            _volume = clamped;
            if (_currentInputNode == null) Interlocked.Increment(ref _gainVersion);
            _mediaPlayer.Volume = MediaGain;
            if (_deviceOutput != null)
            {
                _deviceOutput.OutgoingGain = OutputGain;
            }
            VolumeChanged?.Invoke(this, _volume);
            RequestSaveState();
        }
    }

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            _isMuted = value;
            _mediaPlayer.IsMuted = value;
            if (_deviceOutput != null)
            {
                _deviceOutput.OutgoingGain = OutputGain;
            }
            MuteChanged?.Invoke(this, value);
            RequestSaveState();
        }
    }

    public RepeatMode RepeatMode
    {
        get => _repeatMode;
        set
        {
            if (_repeatMode != value)
            {
                _repeatMode = value;
                RepeatModeChanged?.Invoke(this, value);
                RequestSaveState();
            }
        }
    }

    public bool IsShuffle
    {
        get => _isShuffle;
        set
        {
            if (_isShuffle != value)
            {
                _isShuffle = value;
                lock (_queueLock)
                {
                    RebuildPlayOrder();
                    _preloadedTrack = null;
                    _preloadTriggeredForTrackId = null;
                }
                IsShuffleChanged?.Invoke(this, value);
                QueueChanged?.Invoke(this, EventArgs.Empty);
                RequestSaveState();
            }
        }
    }

    public IReadOnlyList<Track> Queue
    {
        get
        {
            lock (_queueLock)
            {
                return _queue.ToList();
            }
        }
    }
    public int CurrentIndex
    {
        get
        {
            lock (_queueLock)
            {
                return (_orderIndex >= 0 && _orderIndex < _playOrder.Count)
                    ? _playOrder[_orderIndex]
                    : -1;
            }
        }
    }

    private PlaybackMode _currentPlaybackMode = PlaybackMode.None;

    public PlaybackMode CurrentPlaybackMode
    {
        get => _currentPlaybackMode;
        set
        {
            if (_currentPlaybackMode != value)
            {
                _currentPlaybackMode = value;
                PlaybackModeChanged?.Invoke(this, value);
                RequestSaveState();
            }
        }
    }

    public event EventHandler<Track?>? CurrentTrackChanged;
    public event EventHandler<(Track Track, double PlayedSeconds, bool WasSkipped)>? TrackEnded;
    event EventHandler<StreamAudioQuality?>? IAudioPlayerService.CurrentQualityChanged
    {
        add => CurrentQualityChanged += value;
        remove => CurrentQualityChanged -= value;
    }
    public event EventHandler<StreamAudioQuality?>? CurrentQualityChanged;
    public event EventHandler<bool>? IsPlayingChanged;
    public event EventHandler<TimeSpan>? PositionChanged;
    public event EventHandler<TimeSpan>? DurationChanged;
    public event EventHandler<double>? VolumeChanged;
    public event EventHandler<bool>? MuteChanged;
    public event EventHandler<RepeatMode>? RepeatModeChanged;
    public event EventHandler<bool>? IsShuffleChanged;
    public event EventHandler? QueueChanged;
    public event EventHandler<PlaybackMode>? PlaybackModeChanged;
    public event EventHandler<string>? PlaybackFailed;
    public event EventHandler<string>? TrackSkippedWithReason;

    public AudioPlayerService(
        IYandexMusicService yandexMusicService,
        IEqualizerService equalizerService,
        IPlaybackStateStorageService playbackStateStorage,
        IFckCensorService fckCensorService,
        IAudioCacheService audioCacheService,
        ISettingsService settingsService,
        ISloplessService sloplessService,
        IPlaybackStatisticsService? statisticsService = null)
    {
        _yandexMusicService = yandexMusicService;
        _equalizerService = equalizerService;
        _playbackStateStorage = playbackStateStorage;
        _fckCensorService = fckCensorService;
        _audioCacheService = audioCacheService;
        _settingsService = settingsService;
        _sloplessService = sloplessService;
        _statisticsService = statisticsService;

        IsPreloadingEnabled = _settingsService.GaplessPreloadEnabled;
        _settingChangedHandler = async (_, prop) =>
        {
            try
            {
                if (prop == nameof(ISettingsService.PreferredAudioOutputDeviceId))
                {
                    await RecoverOutputAsync().ConfigureAwait(false);
                }
                else if (prop == nameof(ISettingsService.PlaybackRate))
                {
                    ApplyPlaybackRate();
                }
                else if (prop == nameof(ISettingsService.GaplessPreloadEnabled))
                {
                    IsPreloadingEnabled = _settingsService.GaplessPreloadEnabled;
                }
                else if (prop == nameof(ISettingsService.PreferredQuality))
                {
                    _preloadCts?.Cancel();
                    _preloadedTrack = null;
                    _preloadTriggeredForTrackId = null;
                    await ReloadCurrentTrackQualityAsync().ConfigureAwait(false);
                }
                else if (prop == nameof(ISettingsService.NormalizeVolume) || prop == nameof(ISettingsService.LoudnessTargetLufs))
                {
                    UpdateCurrentTrackNormalizationGain();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AudioPlayer] SettingChanged error: {ex.Message}");
            }
        };
        _settingsService.SettingChanged += _settingChangedHandler;

        _trackReplacementChangedHandler = async (_, changedTrackId) =>
        {
            try
            {
                var track = _currentTrack;
                if (track != null && (Track.IsSameTrackId(track.Id, changedTrackId) || (string.IsNullOrEmpty(changedTrackId) && _fckCensorService.IsReplaced(track.Id))))
                {
                    await ReloadCurrentTrackQualityAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AudioPlayer] TrackReplacementChanged error: {ex.Message}");
            }
        };
        _fckCensorService.TrackReplacementChanged += _trackReplacementChangedHandler;

        _mediaPlayer = new MediaPlayer
        {
            AudioCategory = MediaPlayerAudioCategory.Media
        };
        _mediaPlayer.CommandManager.IsEnabled = true;

        _mediaPlayer.CommandManager.PlayReceived += (cmd, args) =>
        {
            var deferral = args.GetDeferral();
            args.Handled = true;
            Play();
            deferral.Complete();
        };
        _mediaPlayer.CommandManager.PauseReceived += (cmd, args) =>
        {
            var deferral = args.GetDeferral();
            args.Handled = true;
            Pause();
            deferral.Complete();
        };
        _mediaPlayer.CommandManager.NextReceived += (cmd, args) =>
        {
            var deferral = args.GetDeferral();
            args.Handled = true;
            if (CheckNavDebounce())
            {
                _ = NextAsync();
            }
            deferral.Complete();
        };
        _mediaPlayer.CommandManager.PreviousReceived += (cmd, args) =>
        {
            var deferral = args.GetDeferral();
            args.Handled = true;
            if (CheckNavDebounce())
            {
                _ = PreviousAsync();
            }
            deferral.Complete();
        };

        _mediaPlayer.CommandManager.PlayBehavior.EnablingRule = MediaCommandEnablingRule.Always;
        _mediaPlayer.CommandManager.PauseBehavior.EnablingRule = MediaCommandEnablingRule.Always;
        _mediaPlayer.CommandManager.NextBehavior.EnablingRule = MediaCommandEnablingRule.Always;
        _mediaPlayer.CommandManager.PreviousBehavior.EnablingRule = MediaCommandEnablingRule.Always;

        _mediaPlayer.PlaybackSession.PlaybackStateChanged += OnPlaybackStateChanged;
        _mediaPlayer.PlaybackSession.NaturalDurationChanged += OnNaturalDurationChanged;
        _mediaPlayer.MediaEnded += OnMediaEnded;
        _mediaPlayer.MediaFailed += (s, e) =>
        {
            RecordAudioError(e.Error.ToString());
            System.Diagnostics.Debug.WriteLine($"[AudioPlayer] Media failed: {e.Error} - {e.ErrorMessage}");
            if (_audioGraph != null && _currentInputNode != null) return;

            var failedTrack = _currentTrack;
            if (_currentQuality?.IsLossless == true &&
                failedTrack != null &&
                !Track.IsSameTrackId(_losslessMediaFallbackTrackId, failedTrack.Id))
            {
                _losslessMediaFallbackTrackId = failedTrack.Id;
                _audioCacheService?.RemoveCachedTrack(failedTrack.Id, AudioQualityPreference.Lossless);
                RecordAudioError("LosslessMediaFailedFallback");
                _ = LoadAndPlayTrackAsync(failedTrack, Position, forceRefresh: true, forceHqFallback: true);
                return;
            }

            _isPlaying = false;
            IsPlayingChanged?.Invoke(this, false);
            _consecutivePlaybackFailures++;
            if (_consecutivePlaybackFailures >= 3)
            {
                _consecutivePlaybackFailures = 0;
                PlaybackFailed?.Invoke(this, e.ErrorMessage ?? "MediaPlaybackError");
            }
            else
            {
                _ = NextInternalAsync(isNaturalEnd: false);
            }
        };

        _smtc = _mediaPlayer.SystemMediaTransportControls;
        _smtc.IsPlayEnabled = true;
        _smtc.IsPauseEnabled = true;
        _smtc.IsNextEnabled = true;
        _smtc.IsPreviousEnabled = true;
        _smtc.PlaybackPositionChangeRequested += OnSmtcPlaybackPositionChangeRequested;

        _positionTimer = new System.Timers.Timer(250);
        int positionTickBusy = 0;
        _positionTimer.Elapsed += (_, _) =>
        {
            if (!_isPlaying || Interlocked.CompareExchange(ref positionTickBusy, 1, 0) != 0)
            {
                return;
            }
            try
            {
                var pos = Position;
                _lastKnownPosition = pos;
                bool posChanged = pos != _lastPosition || _lastAdvance == 0;
                // AudioGraph lacks a buffering event. Ignore brief timing jitter.
                if (_currentInputNode != null)
                {
                    long now = Environment.TickCount64;
                    if (posChanged)
                    {
                        _lastPosition = pos;
                        _lastAdvance = now;
                    }
                    SetBuffering(_isPlaying && now - _lastAdvance >= 1250);
                }
                if (posChanged)
                {
                    PositionChanged?.Invoke(this, pos);
                }
                CheckPreloadNextTrack(pos);
                CheckCrossfade(pos);

                var dur = Duration;
                _statisticsService?.RecordProgress(_currentTrack?.Id ?? string.Empty, pos, dur, _isPlaying);
                if (dur > TimeSpan.Zero && (_currentTrack == null || _currentTrack.DurationMs <= 0))
                {
                    var ct = _currentTrack;
                    if (ct != null)
                    {
                        long durMs = (long)dur.TotalMilliseconds;
                        var dq = App.MainDispatcherQueue;
                        if (dq != null && !dq.HasThreadAccess)
                            dq.TryEnqueue(() => ct.DurationMs = durMs);
                        else
                            ct.DurationMs = durMs;
                    }
                    DurationChanged?.Invoke(this, dur);
                }

                if ((DateTime.UtcNow - _lastPeriodicSaveTime).TotalSeconds >= 15.0)
                {
                    _lastPeriodicSaveTime = DateTime.UtcNow;
                    // Track/queue changes already schedule full snapshots. Persist only the
                    // current playhead here, under the same lock as logout and full saves.
                    lock (_saveLock)
                    {
                        if (!_isDisposed && !HasPendingLoad && _currentTrack is { } track)
                        {
                            int order;
                            lock (_queueLock) order = _orderIndex;
                            _playbackStateStorage.SavePlaybackPosition(track.Id, order, Position.TotalSeconds);
                        }
                    }
                }

                long nowTicks = Environment.TickCount64;
                if (nowTicks - Interlocked.Read(ref _lastSmtcTimelineTicks) >= 1000)
                {
                    UpdateSmtcTimeline(pos, dur);
                }
            }
            finally
            {
                Interlocked.Exchange(ref positionTickBusy, 0);
            }
        };

        _equalizerChangedHandler = (_, _) => ApplyEqualizerGains();
        _equalizerService.EqualizerChanged += _equalizerChangedHandler;
        RestoreSavedState();
        Windows.Media.Devices.MediaDevice.DefaultAudioRenderDeviceChanged += OnOutputChanged;
        WatchOutputDevices();
        _ = InitializeAudioGraphAsync();
    }

    private void RestoreSavedState()
    {
        try
        {
            var saved = _playbackStateStorage.LoadPlaybackState();
            if (saved == null) return;

            _volume = Math.Clamp(saved.Volume, 0.0, 100.0);
            _mediaPlayer.Volume = _volume / 100.0;
            _isMuted = saved.IsMuted;
            _mediaPlayer.IsMuted = _isMuted;
            _repeatMode = saved.RepeatMode;
            _isShuffle = saved.IsShuffle;
            _currentPlaybackMode = saved.PlaybackMode;

            if (saved.Queue != null && saved.Queue.Count > 0)
            {
                lock (_queueLock)
                {
                    _queue.Clear();
                    _queue.AddRange(saved.Queue);

                    if (saved.PlayOrder != null &&
                        saved.PlayOrder.Count == saved.Queue.Count &&
                        saved.PlayOrder.All(idx => idx >= 0 && idx < saved.Queue.Count) &&
                        saved.PlayOrder.Distinct().Count() == saved.Queue.Count)
                    {
                        _playOrder = new List<int>(saved.PlayOrder);
                    }
                    else
                    {
                        RebuildPlayOrder();
                    }

                    _orderIndex = Math.Clamp(saved.OrderIndex, 0, _playOrder.Count - 1);
                    if (_currentPlaybackMode == PlaybackMode.Wave)
                        PlaybackOrder.TrimWaveHistory(_queue, _playOrder, ref _orderIndex);
                }
            }

            if (saved.CurrentTrack != null)
            {
                _currentTrack = saved.CurrentTrack;
                _restoredPosition = TimeSpan.FromSeconds(Math.Max(0, saved.PositionSeconds));
                UpdateSmtcMetadata(_currentTrack);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AudioPlayerService] Failed to restore state: {ex.Message}");
        }
    }

    public void SaveCurrentState()
    {
        lock (_saveTimerLock)
        {
            _debouncedSaveTimer?.Change(System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
        }

        lock (_saveLock)
        {
            try
            {
                List<Track> queueCopy;
                List<int> orderCopy;
                int orderIndexCopy;
                lock (_queueLock)
                {
                    if (_currentTrack == null && _queue.Count == 0)
                    {
                        _playbackStateStorage.ClearPlaybackState();
                        return;
                    }
                    queueCopy = new List<Track>(_queue);
                    orderCopy = new List<int>(_playOrder);
                    orderIndexCopy = _orderIndex;
                }

                var state = new PlaybackSessionState
                {
                    Volume = _volume,
                    IsMuted = _isMuted,
                    RepeatMode = _repeatMode,
                    IsShuffle = _isShuffle,
                    PlaybackMode = _currentPlaybackMode,
                    OrderIndex = orderIndexCopy,
                    PositionSeconds = Position.TotalSeconds,
                    CurrentTrack = _currentTrack,
                    Queue = queueCopy,
                    PlayOrder = orderCopy
                };

                _playbackStateStorage.SavePlaybackState(state);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AudioPlayerService] Failed to save state: {ex.Message}");
            }
        }
    }

    public void RequestSaveState()
    {
        lock (_saveTimerLock)
        {
            if (_debouncedSaveTimer == null)
            {
                _debouncedSaveTimer = new System.Threading.Timer(_ =>
                {
                    SaveCurrentState();
                }, null, 1000, System.Threading.Timeout.Infinite);
            }
            else
            {
                _debouncedSaveTimer.Change(1000, System.Threading.Timeout.Infinite);
            }
        }
    }

    private void SetupEqualizerFrequencies()
    {
        if (_eq1 == null || _eq2 == null || _eq3 == null) return;

        // 10 bands mapped across 3 4-band equalizer definitions:
        // eq1: 32Hz, 64Hz, 125Hz, 250Hz
        _eq1.Bands[0].FrequencyCenter = 32;
        _eq1.Bands[0].Bandwidth = 1.0;
        _eq1.Bands[1].FrequencyCenter = 64;
        _eq1.Bands[1].Bandwidth = 1.0;
        _eq1.Bands[2].FrequencyCenter = 125;
        _eq1.Bands[2].Bandwidth = 1.0;
        _eq1.Bands[3].FrequencyCenter = 250;
        _eq1.Bands[3].Bandwidth = 1.0;

        // eq2: 500Hz, 1kHz, 2kHz, 4kHz
        _eq2.Bands[0].FrequencyCenter = 500;
        _eq2.Bands[0].Bandwidth = 1.0;
        _eq2.Bands[1].FrequencyCenter = 1000;
        _eq2.Bands[1].Bandwidth = 1.0;
        _eq2.Bands[2].FrequencyCenter = 2000;
        _eq2.Bands[2].Bandwidth = 1.0;
        _eq2.Bands[3].FrequencyCenter = 4000;
        _eq2.Bands[3].Bandwidth = 1.0;

        // eq3: 8kHz, 16kHz
        _eq3.Bands[0].FrequencyCenter = 8000;
        _eq3.Bands[0].Bandwidth = 1.0;
        _eq3.Bands[1].FrequencyCenter = 16000;
        _eq3.Bands[1].Bandwidth = 1.0;
        _eq3.Bands[2].FrequencyCenter = 16000;
        _eq3.Bands[2].Bandwidth = 1.0;
        _eq3.Bands[2].Gain = 1.0;
        _eq3.Bands[3].FrequencyCenter = 16000;
        _eq3.Bands[3].Bandwidth = 1.0;
        _eq3.Bands[3].Gain = 1.0;
    }

    private void ApplyEqualizerGains()
    {
        if (_eq1 == null || _eq2 == null || _eq3 == null || _deviceOutput == null) return;

        try
        {
            if (!_equalizerService.IsEnabled)
            {
                if (_limiter != null) _deviceOutput.EffectDefinitions.Remove(_limiter);
                // Remove equalizer effects completely from the output node when disabled
                // to bypass all 12 IIR filters and preserve bit-perfect phase linearity & transients.
                if (_deviceOutput.EffectDefinitions.Contains(_eq1))
                {
                    _deviceOutput.EffectDefinitions.Remove(_eq1);
                }
                if (_deviceOutput.EffectDefinitions.Contains(_eq2))
                {
                    _deviceOutput.EffectDefinitions.Remove(_eq2);
                }
                if (_deviceOutput.EffectDefinitions.Contains(_eq3))
                {
                    _deviceOutput.EffectDefinitions.Remove(_eq3);
                }
                return;
            }

            // Ensure effects are attached when enabled
            if (!_deviceOutput.EffectDefinitions.Contains(_eq1))
            {
                _deviceOutput.EffectDefinitions.Add(_eq1);
            }
            if (!_deviceOutput.EffectDefinitions.Contains(_eq2))
            {
                _deviceOutput.EffectDefinitions.Add(_eq2);
            }
            if (!_deviceOutput.EffectDefinitions.Contains(_eq3))
            {
                _deviceOutput.EffectDefinitions.Add(_eq3);
            }

            if (_limiter != null && !_deviceOutput.EffectDefinitions.Contains(_limiter))
                _deviceOutput.EffectDefinitions.Add(_limiter);

            var bands = _equalizerService.Bands;
            if (bands.Count >= 10)
            {
                _eq1.Bands[0].Gain = ToLinearGain(bands[0].Gain);
                _eq1.Bands[1].Gain = ToLinearGain(bands[1].Gain);
                _eq1.Bands[2].Gain = ToLinearGain(bands[2].Gain);
                _eq1.Bands[3].Gain = ToLinearGain(bands[3].Gain);

                _eq2.Bands[0].Gain = ToLinearGain(bands[4].Gain);
                _eq2.Bands[1].Gain = ToLinearGain(bands[5].Gain);
                _eq2.Bands[2].Gain = ToLinearGain(bands[6].Gain);
                _eq2.Bands[3].Gain = ToLinearGain(bands[7].Gain);

                _eq3.Bands[0].Gain = ToLinearGain(bands[8].Gain);
                _eq3.Bands[1].Gain = ToLinearGain(bands[9].Gain);
                _eq3.Bands[2].Gain = 1.0;
                _eq3.Bands[3].Gain = 1.0;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ApplyEqualizerGains Error] {ex.Message}");
        }
    }

    private static double ToLinearGain(double gainDb)
    {
        if (!double.IsFinite(gainDb)) return 1.0;
        // 0 dB = 1.0 (unity gain)
        // Valid range for Windows.Media.Audio.EqualizerBand.Gain is [0.158, 7.079] (-16 dB to +17 dB)
        double clampedDb = Math.Clamp(gainDb, -15.0, 15.0);
        return Math.Pow(10.0, clampedDb / 20.0);
    }

    private static bool IsSameQueue(List<Track> current, IList<Track> incoming)
    {
        if (ReferenceEquals(current, incoming)) return true;
        if (current.Count == 0 || incoming.Count == 0) return false;
        if (current.Count != incoming.Count) return false;

        // Sorting can leave the first, middle and last tracks unchanged.
        for (int i = 0; i < current.Count; i++)
        {
            if (!ReferenceEquals(current[i], incoming[i]) &&
                !Track.IsSameTrackId(current[i].Id, incoming[i].Id)) return false;
        }
        return true;
    }

    public async Task PlayTrackAsync(Track track, IEnumerable<Track>? newQueue = null)
    {
        if (track == null || !track.Available) return;
        _consecutivePlaybackFailures = 0;

        bool raiseQueueChanged = false;
        lock (_queueLock)
        {
            if (newQueue != null)
            {
                var newQueueList = newQueue as IList<Track> ?? newQueue.ToList();
                bool isSame = IsSameQueue(_queue, newQueueList);

                if (!isSame)
                {
                    _queue.Clear();
                    _queue.AddRange(newQueueList);
                    RebuildPlayOrder();
                    raiseQueueChanged = true;
                }

                int trackIndex = _queue.FindIndex(t => Track.IsSameTrackId(t.Id, track.Id));
                if (trackIndex >= 0)
                {
                    _orderIndex = _playOrder.IndexOf(trackIndex);
                }
                else
                {
                    _queue.Insert(0, track);
                    RebuildPlayOrder();
                    _orderIndex = _playOrder.IndexOf(0);
                    raiseQueueChanged = true;
                }
            }
            else
            {
                int existing = _queue.FindIndex(t => Track.IsSameTrackId(t.Id, track.Id));
                if (existing >= 0)
                {
                    _orderIndex = _playOrder.IndexOf(existing);
                }
                else
                {
                    _queue.Add(track);
                    RebuildPlayOrder();
                    _orderIndex = _playOrder.IndexOf(_queue.Count - 1);
                    raiseQueueChanged = true;
                }
            }
        }

        if (raiseQueueChanged)
        {
            QueueChanged?.Invoke(this, EventArgs.Empty);
        }

        await LoadAndPlayTrackAsync(track).ConfigureAwait(false);
    }

    public Task PlayQueueAsync(IEnumerable<Track> queue, int startIndex = 0) =>
        PlayQueueCoreAsync(queue, startIndex, shuffleAll: false);

    public Task ShuffleQueueAsync(IEnumerable<Track> queue) =>
        PlayQueueCoreAsync(queue, 0, shuffleAll: true);

    private async Task PlayQueueCoreAsync(IEnumerable<Track> queue, int startIndex, bool shuffleAll)
    {
        var tracks = queue as IList<Track> ?? queue.ToList();
        if (tracks.Count == 0)
        {
            return;
        }
        _consecutivePlaybackFailures = 0;

        bool raiseQueueChanged = false;
        bool shuffleChanged = false;
        Track? trackToPlay = null;
        lock (_queueLock)
        {
            if (shuffleAll && !_isShuffle)
            {
                _isShuffle = true;
                shuffleChanged = true;
            }
            if (shuffleAll || !IsSameQueue(_queue, tracks))
            {
                _queue.Clear();
                _queue.AddRange(tracks);
                RebuildPlayOrder();
                raiseQueueChanged = true;
            }

            if (shuffleAll)
            {
                _orderIndex = PlaybackOrder.FirstAvailable(_playOrder, i => _queue[i].Available);
            }
            else
            {
                int targetIndex = Math.Clamp(startIndex, 0, _queue.Count - 1);
                int firstAvailable = _queue.FindIndex(targetIndex, t => t.Available);
                if (firstAvailable < 0) firstAvailable = _queue.FindIndex(t => t.Available);
                _orderIndex = _playOrder.IndexOf(firstAvailable);
            }
            if (_orderIndex >= 0) trackToPlay = _queue[_playOrder[_orderIndex]];
        }

        if (shuffleChanged) IsShuffleChanged?.Invoke(this, true);
        if (raiseQueueChanged)
        {
            QueueChanged?.Invoke(this, EventArgs.Empty);
        }

        if (trackToPlay != null)
        {
            await LoadAndPlayTrackAsync(trackToPlay).ConfigureAwait(false);
        }
    }

    public void AppendToQueue(IEnumerable<Track> tracks)
    {
        var list = tracks.ToList();
        if (list.Count == 0) return;

        lock (_queueLock)
        {
            if (CurrentPlaybackMode == PlaybackMode.Wave)
                PlaybackOrder.TrimWaveHistory(_queue, _playOrder, ref _orderIndex);
            int previousCount = _queue.Count;
            _queue.AddRange(list);

            if (_isShuffle)
            {
                var newIndices = Enumerable.Range(previousCount, list.Count).ToList();
                for (int i = newIndices.Count - 1; i > 0; i--)
                {
                    int j = RandomNumberGenerator.GetInt32(i + 1);
                    (newIndices[i], newIndices[j]) = (newIndices[j], newIndices[i]);
                }
                _playOrder.AddRange(newIndices);
            }
            else
            {
                for (int i = previousCount; i < _queue.Count; i++)
                {
                    _playOrder.Add(i);
                }
            }
        }

        QueueChanged?.Invoke(this, EventArgs.Empty);
        RequestSaveState();
    }

    public void PlayNext(Track track)
    {
        bool emptyQueue;
        lock (_queueLock)
        {
            emptyQueue = _queue.Count == 0 || _orderIndex < 0;
            if (!emptyQueue)
            {
                int currentTrackQueueIndex = (_orderIndex >= 0 && _orderIndex < _playOrder.Count)
                    ? _playOrder[_orderIndex]
                    : -1;

                int insertQueueIndex = currentTrackQueueIndex >= 0 ? currentTrackQueueIndex + 1 : _queue.Count;
                if (insertQueueIndex > _queue.Count) insertQueueIndex = _queue.Count;

                _queue.Insert(insertQueueIndex, track);

                for (int i = 0; i < _playOrder.Count; i++)
                {
                    if (_playOrder[i] >= insertQueueIndex)
                    {
                        _playOrder[i]++;
                    }
                }

                int insertOrderIndex = _orderIndex + 1;
                if (insertOrderIndex > _playOrder.Count) insertOrderIndex = _playOrder.Count;
                _playOrder.Insert(insertOrderIndex, insertQueueIndex);

                _preloadedTrack = null;
                _preloadTriggeredForTrackId = null;
            }
        }

        if (emptyQueue)
        {
            _ = PlayTrackAsync(track);
            return;
        }

        QueueChanged?.Invoke(this, EventArgs.Empty);
        RequestSaveState();
    }

    public void ReplaceUpcomingQueue(IEnumerable<Track> newUpcomingTracks)
    {
        var list = newUpcomingTracks.ToList();
        if (_currentTrack == null)
        {
            if (list.Count > 0)
            {
                _ = PlayQueueAsync(list, 0);
            }
            return;
        }

        lock (_queueLock)
        {
            _queue.Clear();
            _queue.Add(_currentTrack);
            _queue.AddRange(list);

            _playOrder = Enumerable.Range(0, _queue.Count).ToList();
            if (_isShuffle && _playOrder.Count > 2)
            {
                for (int i = _playOrder.Count - 1; i > 1; i--)
                {
                    int j = RandomNumberGenerator.GetInt32(1, i + 1);
                    (_playOrder[i], _playOrder[j]) = (_playOrder[j], _playOrder[i]);
                }
            }
            _orderIndex = 0;
            _preloadedTrack = null;
            _preloadTriggeredForTrackId = null;
        }

        QueueChanged?.Invoke(this, EventArgs.Empty);
        RequestSaveState();
    }

    private readonly object _crossfadeLock = new();

    public void Play()
    {
        if (_isDisposed) return;
        if (_currentInputNode != null && _audioGraph != null)
        {
            _currentInputNode.Start();
            _fadingOutNode?.Start();
            _audioGraph.Start();
            _isPlaying = true;
            _smtc.PlaybackStatus = MediaPlaybackStatus.Playing;
            UpdateSmtcTimeline(Position, Duration);
            IsPlayingChanged?.Invoke(this, true);
            _positionTimer.Start();
            return;
        }

        if (_currentInputNode == null && _mediaPlayer.Source == null && _currentTrack != null)
        {
            _ = LoadAndPlayTrackAsync(_currentTrack, _restoredPosition, restoringOutput: _pausedOutputChanged);
            return;
        }

        _mediaPlayer.Play();
    }

    public void Pause()
    {
        if (_isDisposed) return;
        CancelPendingPlayback();
        CancelActiveCrossfade();
        if (_currentInputNode != null && _audioGraph != null)
        {
            _currentInputNode.Stop();
            _fadingOutNode?.Stop();
            _isPlaying = false;
            _smtc.PlaybackStatus = MediaPlaybackStatus.Paused;
            UpdateSmtcTimeline(Position, Duration);
            IsPlayingChanged?.Invoke(this, false);
            _positionTimer.Stop();
            RequestSaveState();
            return;
        }

        _mediaPlayer.Pause();
        _mediaPlayer.Volume = MediaGain;
        RequestSaveState();
    }

    public void TogglePlayPause()
    {
        if (!CheckPlayPauseDebounce()) return;

        if (IsTrackLoading || _isPlaying)
        {
            Pause();
        }
        else
        {
            Play();
        }
    }

    public void StopAndClear()
    {
        CancelPendingPlayback();
        CancelActiveCrossfade();
        CurrentPlaybackMode = PlaybackMode.None;
        var oldPreload = Interlocked.Exchange(ref _preloadCts, null);
        oldPreload?.Cancel();
        oldPreload?.Dispose();
        lock (_saveLock)
        {
            try
            {
                _positionTimer.Stop();

                var oldNode = Interlocked.Exchange(ref _currentInputNode, null);
                if (oldNode != null)
                {
                    try { oldNode.Stop(); } catch { }
                    if (_deviceOutput != null)
                    {
                        try { oldNode.RemoveOutgoingConnection(_deviceOutput); } catch { }
                    }
                    oldNode.MediaSourceCompleted -= OnInputNodeMediaCompleted;
                    try { oldNode.Dispose(); } catch { }
                }
                var oldSrc = Interlocked.Exchange(ref _currentMediaSource, null);
                if (oldSrc != null)
                {
                    try { oldSrc.Dispose(); } catch { }
                }

                if (_audioGraph != null)
                {
                    try { _audioGraph.Stop(); } catch { }
                }

                try
                {
                    _mediaPlayer.Pause();
                    _mediaPlayer.Source = null;
                }
                catch { }

                _currentTrack = null;
                _currentQuality = null;
                _preloadedTrack = null;
                _preloadTriggeredForTrackId = null;
                _isPlaying = false;
                lock (_queueLock)
                {
                    _queue.Clear();
                    _playOrder.Clear();
                    _history.Clear();
                    _orderIndex = -1;
                }
                _restoredPosition = TimeSpan.Zero;

                try
                {
                    _smtc.PlaybackStatus = MediaPlaybackStatus.Stopped;
                    _smtc.DisplayUpdater.ClearAll();
                    _smtc.DisplayUpdater.Update();
                }
                catch { }

                _playbackStateStorage.ClearPlaybackState();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AudioPlayerService] StopAndClear error: {ex.Message}");
            }
        }

        PlayHistoryChanged?.Invoke(this, EventArgs.Empty);
        CurrentTrackChanged?.Invoke(this, null);
        CurrentQualityChanged?.Invoke(this, null);
        IsPlayingChanged?.Invoke(this, false);
        PositionChanged?.Invoke(this, TimeSpan.Zero);
        DurationChanged?.Invoke(this, TimeSpan.Zero);
        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task NextAsync() => NextInternalAsync(isNaturalEnd: false);

    private async Task NextInternalAsync(bool isNaturalEnd)
    {
        var endedTrack = _currentTrack;
        double playedSeconds = isNaturalEnd
            ? (Duration.TotalSeconds > 0 ? Duration.TotalSeconds : Position.TotalSeconds)
            : Position.TotalSeconds;

        CancelActiveCrossfade();
        bool hasQueue;
        lock (_queueLock)
        {
            hasQueue = _queue.Count > 0 && _playOrder.Count > 0;
        }
        if (!hasQueue)
        {
            return;
        }

        if (endedTrack != null)
        {
            TrackEnded?.Invoke(this, (endedTrack, Math.Max(0, playedSeconds), !isNaturalEnd));
        }

        Track? nextTrack = null;
        bool needEndHandling = false;

        lock (_queueLock)
        {
            int count = _playOrder.Count;
            if (count == 0 || _queue.Count == 0) return;

            int candidateOrder = _orderIndex + 1;
            int checkedCount = 0;
            while (checkedCount < count)
            {
                if (candidateOrder >= count)
                {
                    if (_repeatMode == RepeatMode.All && CurrentPlaybackMode != PlaybackMode.Wave)
                    {
                        candidateOrder = 0;
                    }
                    else
                    {
                        needEndHandling = true;
                        break;
                    }
                }

                int qIdx = _playOrder[candidateOrder];
                if (qIdx >= 0 && qIdx < _queue.Count && _queue[qIdx].Available)
                {
                    _orderIndex = candidateOrder;
                    nextTrack = _queue[qIdx];
                    break;
                }

                candidateOrder++;
                checkedCount++;
            }

            if (nextTrack == null)
            {
                needEndHandling = true;
            }
        }

        if (needEndHandling)
        {
            int endRequest = Interlocked.Increment(ref _playRequestId);
            if (_settingsService.AutoplayWaveOnAlbumEnd && await TryStartAlbumWaveOnQueueEndAsync(endRequest).ConfigureAwait(false))
            {
                return;
            }

            if (endRequest != _playRequestId) return;
            Pause();
            Seek(TimeSpan.Zero);
            return;
        }

        if (nextTrack != null)
        {
            await LoadAndPlayTrackAsync(nextTrack).ConfigureAwait(false);
        }
    }

    private async Task<bool> TryStartAlbumWaveOnQueueEndAsync(int endRequest)
    {
        try
        {
            Track? lastTrack = _currentTrack;
            if (lastTrack == null)
            {
                lock (_queueLock)
                {
                    if (_queue.Count > 0) lastTrack = _queue[^1];
                }
            }
            if (lastTrack == null) return false;

            // Determine target station: album station if available, otherwise track station
            string stationType = "album";
            string stationTag = string.Empty;

            if (lastTrack.Albums.Count > 0 && lastTrack.Albums[0].Id > 0)
            {
                stationType = "album";
                stationTag = lastTrack.Albums[0].Id.ToString();
            }
            else if (!string.IsNullOrWhiteSpace(lastTrack.Id))
            {
                stationType = "track";
                stationTag = lastTrack.Id;
            }
            else
            {
                stationType = "user";
                stationTag = "onyourwave";
            }

            Debug.WriteLine($"[AudioPlayerService] Album ended. Starting Wave for {stationType}:{stationTag}...");
            var stationResult = await _yandexMusicService.StartRotorSessionAsync(new[] { $"{stationType}:{stationTag}" }).ConfigureAwait(false)
                ?? await _yandexMusicService.GetRotorStationTracksAsync(stationType, stationTag).ConfigureAwait(false);

            if (endRequest != _playRequestId) return false;

            // If album station returned no tracks, fallback to track wave or user onyourwave
            if ((stationResult?.Sequence == null || stationResult.Sequence.Count == 0) && stationType == "album")
            {
                stationType = "track";
                stationTag = lastTrack.Id;
                stationResult = await _yandexMusicService.StartRotorSessionAsync(new[] { $"{stationType}:{stationTag}" }).ConfigureAwait(false)
                    ?? await _yandexMusicService.GetRotorStationTracksAsync(stationType, stationTag).ConfigureAwait(false);
            }

            if (stationResult?.Sequence != null && stationResult.Sequence.Count > 0)
            {
                var existingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                lock (_queueLock)
                {
                    foreach (var t in _queue) existingIds.Add(t.Id);
                }
                var waveTracks = stationResult.Sequence
                    .Where(i => i.Track != null
                        && i.Track.Available
                        && !existingIds.Contains(i.Track.Id)
                        && !_yandexMusicService.IsTrackDisliked(i.Track.Id))
                    .Select(i => i.Track!)
                    .ToList();

                if (waveTracks.Count > 0)
                {
                    if (endRequest != _playRequestId) return false;
                    CurrentPlaybackMode = PlaybackMode.Wave;
                    AppendToQueue(waveTracks);

                    Track? nextTrack = null;
                    lock (_queueLock)
                    {
                        int newOrderIndex = _orderIndex + 1;
                        if (newOrderIndex < _playOrder.Count)
                        {
                            _orderIndex = newOrderIndex;
                            int trackIdx = _playOrder[_orderIndex];
                            if (trackIdx >= 0 && trackIdx < _queue.Count)
                            {
                                nextTrack = _queue[trackIdx];
                            }
                        }
                    }
                    if (nextTrack != null)
                    {
                        await LoadAndPlayTrackAsync(nextTrack).ConfigureAwait(false);
                        return true;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AudioPlayerService] Failed to autoplay wave on album end: {ex.Message}");
        }

        return false;
    }

    public async Task PreviousAsync()
    {
        CancelActiveCrossfade();
        bool hasQueue;
        lock (_queueLock)
        {
            hasQueue = _queue.Count > 0 && _playOrder.Count > 0;
        }
        if (!hasQueue)
        {
            return;
        }

        // If played more than 3 seconds, restart current track
        if (Position.TotalSeconds > 3.0)
        {
            Seek(TimeSpan.Zero);
            Play();
            return;
        }

        Track? track = null;
        lock (_queueLock)
        {
            int count = _playOrder.Count;
            int prevOrderIndex = _orderIndex - 1;
            int checkedCount = 0;
            while (checkedCount < count)
            {
                if (prevOrderIndex < 0)
                {
                    if (_repeatMode == RepeatMode.All)
                    {
                        prevOrderIndex = count - 1;
                    }
                    else
                    {
                        break;
                    }
                }

                int qIdx = _playOrder[prevOrderIndex];
                if (qIdx >= 0 && qIdx < _queue.Count && _queue[qIdx].Available)
                {
                    _orderIndex = prevOrderIndex;
                    track = _queue[qIdx];
                    break;
                }

                prevOrderIndex--;
                checkedCount++;
            }
        }

        if (track == null)
        {
            Seek(TimeSpan.Zero);
            Play();
            return;
        }

        await LoadAndPlayTrackAsync(track, previous: true).ConfigureAwait(false);
    }

    public void Seek(TimeSpan position)
    {
        if (_isDisposed) return;
        CancelActiveCrossfade();
        var duration = Duration;
        double maxSec = duration.TotalSeconds > 0 ? duration.TotalSeconds : double.MaxValue;
        var clamped = TimeSpan.FromSeconds(Math.Clamp(position.TotalSeconds, 0, maxSec));
        _restoredPosition = clamped;
        UpdateSmtcTimeline(clamped, duration);

        if (_currentInputNode != null)
        {
            try
            {
                _currentInputNode.Seek(clamped);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AudioPlayer Seek Warning] {ex.Message}");
            }
            PositionChanged?.Invoke(this, clamped);
            RequestSaveState();
            return;
        }

        try
        {
            _mediaPlayer.PlaybackSession.Position = clamped;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MediaPlayer Seek Warning] {ex.Message}");
        }
        PositionChanged?.Invoke(this, clamped);
        RequestSaveState();
    }

    public async Task ReloadCurrentTrackQualityAsync()
    {
        var track = _currentTrack;
        if (track == null)
        {
            return;
        }

        if (HasPendingLoad && _isPlaying) return; // Pending switch resolves the latest preference.
        if (HasPendingLoad)
        {
            await LoadAndPlayTrackAsync(track, _restoredPosition, forceRefresh: true).ConfigureAwait(false);
            return;
        }

        CancelActiveCrossfade();
        int requestId = Interlocked.Increment(ref _playRequestId);
        Interlocked.Exchange(ref _loadingRequestId, requestId);
        var loadToken = ResetLoadCts(createNew: true);

        try
        {
            var (streamUrl, quality) = await ResolveTrackStreamAsync(track.Id, forceRefresh: true, cancellationToken: loadToken).ConfigureAwait(false);
            if (requestId != _playRequestId || loadToken.IsCancellationRequested || string.IsNullOrWhiteSpace(streamUrl))
            {
                return;
            }

            var (source, inputNode, effectiveQuality) = await OpenPlayableSourceAsync(
                track.Id,
                streamUrl,
                quality,
                requestId,
                requireAudioGraph: false,
                loadToken).ConfigureAwait(false);

            if (requestId != _playRequestId || loadToken.IsCancellationRequested || source == null)
            {
                inputNode?.Dispose();
                source?.Dispose();
                return;
            }

            var graph = _audioGraph;
            var deviceOutput = _deviceOutput;
            if (inputNode != null && graph != null && deviceOutput != null)
            {
                var graphPosition = Position;
                var graphPlaying = _isPlaying;
                try
                {
                    _mediaPlayer.Pause();
                    _mediaPlayer.Source = null;
                }
                catch { }

                if (_currentInputNode != null)
                {
                    _currentInputNode.Stop();
                    _currentInputNode.RemoveOutgoingConnection(deviceOutput);
                    _currentInputNode.MediaSourceCompleted -= OnInputNodeMediaCompleted;
                    _currentInputNode.Dispose();
                    _currentInputNode = null;
                }
                _currentMediaSource?.Dispose();
                _currentMediaSource = source;

                _currentInputNode = inputNode;
                _currentInputNode.PlaybackSpeedFactor = PlaybackRate;
                _currentInputNode.OutgoingGain = _currentTrackNormalizationGain;
                _currentInputNode.AddOutgoingConnection(deviceOutput);
                _currentInputNode.MediaSourceCompleted += OnInputNodeMediaCompleted;
                try { _currentInputNode.Seek(graphPosition); } catch { }
                _currentQuality = effectiveQuality;
                CurrentQualityChanged?.Invoke(this, effectiveQuality);
                if (graphPlaying)
                {
                    _currentInputNode.Start();
                    graph.Start();
                    _isPlaying = true;
                    _smtc.PlaybackStatus = MediaPlaybackStatus.Playing;
                    IsPlayingChanged?.Invoke(this, true);
                    _positionTimer.Start();
                }
                return;
            }

            var resumePosition = Position;
            var resumePlayback = _isPlaying;
            if (_currentInputNode != null)
            {
                try
                {
                    _currentInputNode.Stop();
                    if (_deviceOutput != null)
                    {
                        try { _currentInputNode.RemoveOutgoingConnection(_deviceOutput); } catch { }
                    }
                    _currentInputNode.MediaSourceCompleted -= OnInputNodeMediaCompleted;
                    _currentInputNode.Dispose();
                }
                catch { }
                _currentInputNode = null;
            }
            _currentMediaSource?.Dispose();
            _currentMediaSource = source;

            _mediaPlayer.Source = source;
            _mediaPlayer.Volume = MediaGain;
            _mediaPlayer.PlaybackSession.PlaybackRate = PlaybackRate;
            Seek(resumePosition);
            _currentQuality = effectiveQuality;
            CurrentQualityChanged?.Invoke(this, effectiveQuality);
            if (resumePlayback)
            {
                _mediaPlayer.Play();
            }
        }
        finally
        {
            Interlocked.CompareExchange(ref _loadingRequestId, 0, requestId);
        }
    }

    private void TriggerUpcomingTracksPreload()
    {
        if (!IsPreloadingEnabled)
        {
            return;
        }

        _preloadTriggeredForTrackId = _currentTrack?.Id;
        var newCts = new CancellationTokenSource();
        var oldCts = Interlocked.Exchange(ref _preloadCts, newCts);
        if (oldCts != null)
        {
            try { oldCts.Cancel(); } catch { }
            try { oldCts.Dispose(); } catch { }
        }
        var token = newCts.Token;

        _ = Task.Run(async () =>
        {
            _isPreloading = true;
            try
            {
                // Debounce slightly (1000 ms) so rapid skipping doesn't thrash network
                await Task.Delay(1000, token).ConfigureAwait(false);
                if (token.IsCancellationRequested) return;

                await PreloadUpcomingTracksInternalAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AudioPlayerService] Preload error: {ex.Message}");
            }
            finally
            {
                _isPreloading = false;
            }
        }, token);
    }

    private async Task PreloadUpcomingTracksInternalAsync(CancellationToken token)
    {
        Track? nextTrack = null;
        Track? nextNextTrack = null;

        lock (_queueLock)
        {
            if (_queue.Count == 0 || _playOrder.Count == 0) return;

            int nextOrderIndex = _orderIndex + 1;
            if (nextOrderIndex >= _playOrder.Count)
            {
                if (_repeatMode == RepeatMode.All)
                {
                    nextOrderIndex = 0;
                }
                else
                {
                    return;
                }
            }

            if (nextOrderIndex < 0 || nextOrderIndex >= _playOrder.Count) return;

            int nextTrackIndex = _playOrder[nextOrderIndex];
            if (nextTrackIndex < 0 || nextTrackIndex >= _queue.Count) return;

            nextTrack = _queue[nextTrackIndex];

            int nextNextOrderIndex = nextOrderIndex + 1;
            if (nextNextOrderIndex >= _playOrder.Count && _repeatMode == RepeatMode.All)
            {
                nextNextOrderIndex = 0;
            }

            if (nextNextOrderIndex >= 0 && nextNextOrderIndex < _playOrder.Count && nextNextOrderIndex != _orderIndex)
            {
                int nextNextTrackIndex = _playOrder[nextNextOrderIndex];
                if (nextNextTrackIndex >= 0 && nextNextTrackIndex < _queue.Count)
                {
                    nextNextTrack = _queue[nextNextTrackIndex];
                }
            }
        }

        if (nextTrack == null || token.IsCancellationRequested) return;

        // Prefetch lyrics in background
        _ = _yandexMusicService.GetTrackLyricsAsync(
            nextTrack.Id,
            nextTrack.FullTitle,
            nextTrack.ArtistNames,
            nextTrack.Duration.TotalSeconds,
            nextTrack.HasLyricsOnYandex,
            token);

        var preference = _settingsService.PreferredQuality;
        var (url, quality) = await ResolveTrackStreamAsync(nextTrack.Id, cancellationToken: token).ConfigureAwait(false);
        if (token.IsCancellationRequested) return;
        if (!string.IsNullOrEmpty(url) && quality?.IsReplacement != true && quality?.IsEncrypted != true)
            _preloadedTrack = new PreloadedTrack(nextTrack.Id, url, quality, preference);

        // 2. Resolve upcoming track 2 (orderIndex + 2) to pre-cache as well (skip eager N+2 for large Lossless files)
        if (nextNextTrack != null &&
            preference != AudioQualityPreference.Lossless &&
            _audioCacheService != null &&
            !_audioCacheService.IsTrackCached(nextNextTrack.Id))
        {
            _ = ResolveTrackStreamAsync(nextNextTrack.Id, cancellationToken: token);
        }
    }

    private void CheckPreloadNextTrack(TimeSpan pos)
    {
        if (!IsPreloadingEnabled || _isPreloading)
        {
            return;
        }

        var duration = Duration;
        if (duration.TotalSeconds < 10)
        {
            return;
        }

        // Position and duration use the same media clock at every speed.
        // At 80% mark, verify preload is fresh and lyrics are loaded (at most once per track)
        if (pos.TotalSeconds >= duration.TotalSeconds * 0.80)
        {
            string? curId = _currentTrack?.Id;
            if (_preloadedTrack == null && !string.Equals(_preloadTriggeredForTrackId, curId, StringComparison.OrdinalIgnoreCase))
            {
                TriggerUpcomingTracksPreload();
            }
        }
    }

    private void CancelActiveCrossfade()
    {
        var oldCts = Interlocked.Exchange(ref _crossfadeCts, null);
        if (oldCts != null)
        {
            try { oldCts.Cancel(); } catch (ObjectDisposedException) { }
        }
        FinishCrossfade();
    }

    private void FinishCrossfade()
    {
        lock (_crossfadeLock)
        {
            if (_fadingOutNode != null)
            {
                try
                {
                    _fadingOutNode.Stop();
                    if (_deviceOutput != null)
                    {
                        _fadingOutNode.RemoveOutgoingConnection(_deviceOutput);
                    }
                    _fadingOutNode.Dispose();
                }
                catch { }
                _fadingOutNode = null;
            }
            _fadingOutMediaSource?.Dispose();
            _fadingOutMediaSource = null;

            if (_currentInputNode != null)
            {
                try
                {
                    _currentInputNode.OutgoingGain = _currentTrackNormalizationGain;
                }
                catch { }
            }
        }
    }

    private string? _crossfadeAttemptedForTrackId;

    private void CheckCrossfade(TimeSpan pos)
    {
        if (PauseAtTrackEnd || !_settingsService.CrossfadeEnabled) return;
        if (_isCrossfading || HasPendingLoad) return;
        if (!_isPlaying) return;
        if (_currentInputNode == null || _audioGraph == null || _deviceOutput == null) return;
        if (_repeatMode == RepeatMode.One) return;

        var currentId = _currentTrack?.Id;
        if (string.IsNullOrEmpty(currentId) || string.Equals(_crossfadeAttemptedForTrackId, currentId, StringComparison.Ordinal))
        {
            return;
        }

        var dur = Duration;
        if (dur <= TimeSpan.FromSeconds(5)) return;

        int configuredSeconds = _settingsService.CrossfadeDurationSeconds;
        // Don't crossfade more than 40% of the entire track duration
        double rate = PlaybackRate;
        double maxAllowedSeconds = dur.TotalSeconds / rate * 0.4;
        double crossfadeSec = Math.Min(configuredSeconds, maxAllowedSeconds);
        if (crossfadeSec < 1.0) return;

        var remaining = (dur - pos) / rate;
        if (remaining.TotalSeconds <= crossfadeSec && remaining.TotalSeconds > 0.3 && pos.TotalSeconds / rate > 3.0)
        {
            _crossfadeAttemptedForTrackId = currentId;
            _ = TryStartCrossfadeAsync(crossfadeSec);
        }
    }

    private async Task TryStartCrossfadeAsync(double crossfadeSeconds)
    {
        using var owner = new CancellationTokenSource();
        var ct = owner.Token;
        if (Interlocked.CompareExchange(ref _crossfadeCts, owner, null) != null) return;
        int baseRequestId = _playRequestId;

        try
        {
            int nextOrderIndex;
            Track? nextTrack = null;

            lock (_queueLock)
            {
                if (_queue.Count == 0 || _playOrder.Count == 0)
                {
                    return;
                }

                nextOrderIndex = _orderIndex + 1;
                if (nextOrderIndex >= _playOrder.Count)
                {
                    if (_repeatMode == RepeatMode.All)
                    {
                        nextOrderIndex = 0;
                    }
                    else
                    {
                        return;
                    }
                }

                if (nextOrderIndex < 0 || nextOrderIndex >= _playOrder.Count)
                {
                    return;
                }

                int nextTrackIndex = _playOrder[nextOrderIndex];
                if (nextTrackIndex < 0 || nextTrackIndex >= _queue.Count)
                {
                    return;
                }

                nextTrack = _queue[nextTrackIndex];
                if (nextTrack == null || !nextTrack.Available)
                {
                    return;
                }
            }

            var (streamUrl, quality) = await ResolveTrackStreamAsync(nextTrack.Id, usePreload: true, cancellationToken: ct).ConfigureAwait(false);

            if (baseRequestId != _playRequestId || ct.IsCancellationRequested || string.IsNullOrWhiteSpace(streamUrl) || _audioGraph == null || _deviceOutput == null)
            {
                return;
            }

            var (nextSource, nextNode, effectiveQuality) = await OpenPlayableSourceAsync(
                nextTrack.Id,
                streamUrl,
                quality,
                baseRequestId,
                requireAudioGraph: true,
                ct).ConfigureAwait(false);
            if (baseRequestId != _playRequestId || ct.IsCancellationRequested || nextSource == null || nextNode == null)
            {
                nextNode?.Dispose();
                nextSource?.Dispose();
                return;
            }

            quality = effectiveQuality;
            double oldTrackGain = _currentTrackNormalizationGain;
            double nextTrackGain = CalculateNormalizationGain(nextTrack);
            if (ct.IsCancellationRequested || baseRequestId != _playRequestId)
            {
                nextNode.Dispose();
                nextSource.Dispose();
                return;
            }
            // A rate change while opening the stream may have moved the overlap into the future.
            if (_currentInputNode is { } playing &&
                (playing.Duration - playing.Position).TotalSeconds / PlaybackRate > crossfadeSeconds)
            {
                _crossfadeAttemptedForTrackId = null;
                nextNode.Dispose();
                nextSource.Dispose();
                return;
            }
            // A queue edit or a sleep request may have arrived while opening the stream.
            bool canAdvance;
            lock (_queueLock)
            {
                int expected = _orderIndex + 1;
                if (expected >= _playOrder.Count && _repeatMode == RepeatMode.All) expected = 0;
                canAdvance = !PauseAtTrackEnd && !ct.IsCancellationRequested && baseRequestId == _playRequestId &&
                    expected == nextOrderIndex && expected < _playOrder.Count &&
                    ReferenceEquals(_queue[_playOrder[expected]], nextTrack);
                if (canAdvance) _orderIndex = expected;
            }
            if (!canAdvance)
            {
                nextNode.Dispose();
                nextSource.Dispose();
                return;
            }

            MediaSourceAudioInputNode? oldNode;
            lock (_crossfadeLock)
            {
                if (ct.IsCancellationRequested || baseRequestId != _playRequestId || _deviceOutput == null)
                {
                    nextNode.Dispose();
                    nextSource.Dispose();
                    return;
                }
                nextNode.OutgoingGain = 0.0;
                nextNode.AddOutgoingConnection(_deviceOutput);
                _currentTrackNormalizationGain = nextTrackGain;

                oldNode = _currentInputNode;
                if (oldNode != null)
                {
                    oldNode.MediaSourceCompleted -= OnInputNodeMediaCompleted;
                }
                _fadingOutNode = oldNode;
                _fadingOutMediaSource = _currentMediaSource;
                _currentInputNode = nextNode;
                _currentMediaSource = nextSource;
                nextNode.MediaSourceCompleted += OnInputNodeMediaCompleted;
                nextNode.PlaybackSpeedFactor = PlaybackRate;
                nextNode.Start();
            }

            var finishedTrack = _currentTrack;
            double finishedPlayedSeconds = oldNode != null
                ? Math.Max(0, oldNode.Position.TotalSeconds)
                : Math.Max(0, Position.TotalSeconds);
            if (finishedTrack != null)
            {
                TrackEnded?.Invoke(this, (finishedTrack, finishedPlayedSeconds, false));
            }

            _lastKnownPosition = TimeSpan.Zero;
            _stallCount = 0;
            IsPreviousTrackTransition = false;
            _currentTrack = nextTrack;
            _currentQuality = quality;
            _preloadedTrack = null;
            _preloadTriggeredForTrackId = null;
            CurrentTrackChanged?.Invoke(this, nextTrack);
            OnTrackStarted(nextTrack, baseRequestId);
            CurrentQualityChanged?.Invoke(this, quality);
            UpdateSmtcMetadata(nextTrack);
            RequestSaveState();

            if (nextNode.Duration > TimeSpan.Zero)
            {
                DurationChanged?.Invoke(this, nextNode.Duration);
            }
            PositionChanged?.Invoke(this, TimeSpan.Zero);

            // Opening the next source can consume most of the overlap.
            double remainingMs = oldNode == null ? 0 : (oldNode.Duration - oldNode.Position).TotalMilliseconds;
            double overlapMs = Math.Clamp(remainingMs, 1, crossfadeSeconds * 1000 * PlaybackRate);
            long started = Environment.TickCount64;
            if (nextTrack.R128 == null)
            {
                _ = FetchTrackR128Async(nextTrack);
            }

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(20, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                // Follow media time if the listener changes speed mid-fade. Bound stalled streams.
                double elapsedMs = oldNode == null ? overlapMs :
                    remainingMs - (oldNode.Duration - oldNode.Position).TotalMilliseconds;
                double t = Environment.TickCount64 - started >= overlapMs / 0.5
                    ? 1 : Math.Clamp(elapsedMs / overlapMs, 0, 1);
                var (gainOut, gainIn) = AudioGain.Crossfade(t);
                nextTrackGain += (_currentTrackNormalizationGain - nextTrackGain) * 0.25;

                lock (_crossfadeLock)
                {
                    if (ct.IsCancellationRequested) break;
                    if (_fadingOutNode != null)
                    {
                        _fadingOutNode.OutgoingGain = gainOut * oldTrackGain;
                    }
                    if (ReferenceEquals(_currentInputNode, nextNode))
                    {
                        nextNode.OutgoingGain = gainIn * nextTrackGain;
                    }
                }
                if (t >= 1) break;
            }

            if (ct.IsCancellationRequested)
            {
                return;
            }

            TriggerUpcomingTracksPreload();
        }
        catch (OperationCanceledException)
        {
            // Expected when user pauses or skips
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Crossfade Error] {ex.Message}");
        }
        finally
        {
            if (Interlocked.CompareExchange(ref _crossfadeCts, null, owner) == owner)
                FinishCrossfade();
        }
    }

    private async Task<(string? Url, StreamAudioQuality? Quality)> ResolveTrackStreamAsync(
        string trackId,
        bool forceRefresh = false,
        bool usePreload = false,
        AudioQualityPreference? overridePreference = null,
        CancellationToken cancellationToken = default)
    {
        if (_fckCensorService != null && _fckCensorService.IsReplaced(trackId))
        {
            var replacementUrl = _fckCensorService.GetReplacementUrl(trackId);
            if (!string.IsNullOrEmpty(replacementUrl))
            {
                return (replacementUrl, new StreamAudioQuality
                    { IsReplacement = true, IsLocalFile = new Uri(replacementUrl).IsFile });
            }
        }

        var preference = overridePreference ?? _settingsService.PreferredQuality;

        // Instant local playback from LRU Audio Disk Cache (0 ms network latency)
        if (!forceRefresh &&
            _audioCacheService != null &&
            _audioCacheService.TryGetCachedTrack(trackId, preference, out var cachedPath, out var cachedQuality))
        {
            return (cachedPath, cachedQuality);
        }

        if (!forceRefresh &&
            usePreload &&
            overridePreference == null &&
            _preloadedTrack is { } ready &&
            ready.Preference == preference &&
            ready.Quality?.IsEncrypted != true &&
            Track.IsSameTrackId(ready.TrackId, trackId))
        {
            if (!IsLocalFilePath(ready.StreamUrl) || File.Exists(ready.StreamUrl))
            {
                return (ready.StreamUrl, ready.Quality);
            }
        }

        (string? Url, StreamAudioQuality? Quality) streamInfo;
        try
        {
            streamInfo = await _yandexMusicService.GetTrackStreamInfoAsync(trackId, preference, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                RecordAudioError(ex.GetType().Name);
            }
            return (null, null);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return (null, null);
        }

        // Never pass an encraw URL directly to MediaPlayer / AudioGraph:
        // download and AES-128-CTR decrypt into local cache or managed temp file first.
        if (streamInfo.Quality?.IsEncrypted == true)
        {
            string? decryptedPath = null;
            if (!string.IsNullOrWhiteSpace(streamInfo.Url) && _audioCacheService != null)
            {
                decryptedPath = await _audioCacheService.PrepareEncryptedStreamAsync(
                    trackId,
                    streamInfo.Url,
                    streamInfo.Quality,
                    preference,
                    cancellationToken).ConfigureAwait(false);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return (null, null);
            }

            if (!string.IsNullOrEmpty(decryptedPath))
            {
                return (decryptedPath, streamInfo.Quality.CloneDecrypted(isCached: _settingsService.AudioCacheEnabled));
            }

            RecordAudioError("LosslessDecryptFallback");
            if (overridePreference != AudioQualityPreference.HighestBitrate &&
                (preference == AudioQualityPreference.Lossless || streamInfo.Quality.IsLossless))
            {
                return await ResolveTrackStreamAsync(
                    trackId,
                    forceRefresh: false,
                    usePreload: false,
                    overridePreference: AudioQualityPreference.HighestBitrate,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            return (null, null);
        }

        if (string.IsNullOrEmpty(streamInfo.Url))
        {
            if (preference == AudioQualityPreference.Lossless && overridePreference == null)
            {
                return await ResolveTrackStreamAsync(
                    trackId,
                    forceRefresh: false,
                    usePreload: false,
                    overridePreference: AudioQualityPreference.HighestBitrate,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            return (null, null);
        }

        // If Lossless fell back to a lossy HQ stream on the server, reuse an existing HQ disk cache entry if present.
        if (!forceRefresh &&
            preference == AudioQualityPreference.Lossless &&
            streamInfo.Quality != null &&
            !streamInfo.Quality.IsLossless &&
            _audioCacheService != null)
        {
            var fallbackPref = streamInfo.Quality.Codec.Contains("mp3", StringComparison.OrdinalIgnoreCase)
                ? AudioQualityPreference.Mp3Preferred
                : AudioQualityPreference.AacPreferred;
            if (_audioCacheService.TryGetCachedTrack(trackId, fallbackPref, out var cachedFallbackPath, out var cachedFallbackQuality))
            {
                return (cachedFallbackPath, cachedFallbackQuality);
            }
        }

        if ((overridePreference != null || preference == _settingsService.PreferredQuality) && _audioCacheService != null)
        {
            // Non-blocking background caching to disk for subsequent instant replays
            _audioCacheService.EnqueueDownload(trackId, streamInfo.Url, streamInfo.Quality, preference);
        }

        return streamInfo;
    }

    private static bool IsLocalFilePath(string path) =>
        path.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
        (path.Length > 2 && path[1] == ':');

    private async Task<(MediaSource? Source, MediaSourceAudioInputNode? InputNode, StreamAudioQuality? Quality)> OpenPlayableSourceAsync(
        string trackId,
        string streamUrl,
        StreamAudioQuality? quality,
        int requestId,
        bool requireAudioGraph,
        CancellationToken cancellationToken)
    {
        var (source, node, cancelled) = await TryOpenSingleSourceAsync(streamUrl, quality, requestId, requireAudioGraph, cancellationToken)
            .ConfigureAwait(false);
        if (cancelled)
        {
            return (null, null, null);
        }

        if (source != null)
        {
            return (source, node, quality);
        }

        if (quality?.IsLossless == true)
        {
            _audioCacheService?.RemoveCachedTrack(trackId, AudioQualityPreference.Lossless);
            RecordAudioError("LosslessDecodeFallback");

            var (hqUrl, hqQuality) = await ResolveTrackStreamAsync(
                trackId,
                forceRefresh: false,
                usePreload: false,
                overridePreference: AudioQualityPreference.HighestBitrate,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (requestId != _playRequestId || cancellationToken.IsCancellationRequested || string.IsNullOrWhiteSpace(hqUrl))
            {
                return (null, null, null);
            }

            var (fbSource, fbNode, fbCancelled) = await TryOpenSingleSourceAsync(hqUrl, hqQuality, requestId, requireAudioGraph, cancellationToken)
                .ConfigureAwait(false);
            if (fbCancelled || fbSource == null)
            {
                fbNode?.Dispose();
                fbSource?.Dispose();
                return (null, null, null);
            }

            return (fbSource, fbNode, hqQuality);
        }

        return (null, null, null);
    }

    private async Task<(MediaSource? Source, MediaSourceAudioInputNode? InputNode, bool Cancelled)> TryOpenSingleSourceAsync(
        string streamUrl,
        StreamAudioQuality? quality,
        int requestId,
        bool requireAudioGraph,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(streamUrl) || quality?.IsEncrypted == true)
        {
            return (null, null, false);
        }

        MediaSource source;
        try
        {
            source = MediaSource.CreateFromUri(new Uri(streamUrl));
        }
        catch (Exception ex)
        {
            RecordAudioError(ex.GetType().Name);
            return (null, null, false);
        }

        source.OpenOperationCompleted += (s, _) =>
        {
            if (requestId != _playRequestId) return;
            if (s.Duration.HasValue && s.Duration.Value > TimeSpan.Zero)
            {
                var realDur = s.Duration.Value;
                if (_currentTrack != null && _currentTrack.DurationMs <= 0)
                {
                    _currentTrack.DurationMs = (long)realDur.TotalMilliseconds;
                }
                DurationChanged?.Invoke(this, realDur);
            }
        };

        var graph = _audioGraph;
        var output = _deviceOutput;
        if (graph != null && output != null)
        {
            try
            {
                var inputResult = await graph.CreateMediaSourceAudioInputNodeAsync(source);
                if (requestId != _playRequestId || cancellationToken.IsCancellationRequested)
                {
                    inputResult.Node?.Dispose();
                    source.Dispose();
                    return (null, null, true);
                }

                if (inputResult.Status == MediaSourceAudioInputNodeCreationStatus.Success && inputResult.Node != null)
                {
                    return (source, inputResult.Node, false);
                }

                RecordAudioError($"AudioGraphOpen:{inputResult.Status}");
                inputResult.Node?.Dispose();

                if (requireAudioGraph || quality?.IsLossless == true)
                {
                    source.Dispose();
                    return (null, null, false);
                }
            }
            catch (Exception ex)
            {
                RecordAudioError(ex.GetType().Name);
                Debug.WriteLine($"[AudioGraph Playback Fallback] {ex.Message}");
                if (requireAudioGraph || quality?.IsLossless == true)
                {
                    source.Dispose();
                    return (null, null, false);
                }
            }
        }
        else if (requireAudioGraph)
        {
            source.Dispose();
            return (null, null, false);
        }

        if (requestId != _playRequestId || cancellationToken.IsCancellationRequested)
        {
            source.Dispose();
            return (null, null, true);
        }

        // In MediaPlayer-only mode, proactively validate lossless containers before switching playback so
        // undecodable FLAC/flac-mp4 streams seamlessly fall back to HQ instead of stopping playback.
        if (quality?.IsLossless == true)
        {
            try
            {
                await source.OpenAsync();
                if (requestId != _playRequestId || cancellationToken.IsCancellationRequested)
                {
                    source.Dispose();
                    return (null, null, true);
                }
            }
            catch (Exception ex)
            {
                RecordAudioError($"LosslessOpen:{ex.GetType().Name}");
                source.Dispose();
                return (null, null, false);
            }
        }

        return (source, null, false);
    }

    private async Task LoadAndPlayTrackAsync(
        Track track,
        TimeSpan? startPosition = null,
        bool forceRefresh = false,
        bool previous = false,
        bool restoringOutput = false,
        bool forceHqFallback = false)
    {
        CancelActiveCrossfade();
        int requestId = Interlocked.Increment(ref _playRequestId);
        var loadToken = ResetLoadCts(createNew: true);

        _pausedOutputChanged = false;
        Interlocked.Exchange(ref _loadingRequestId, requestId);
        _crossfadeAttemptedForTrackId = null;
        SetBuffering(false);
        _lastAdvance = 0;
        try
        {
            TrackLoadingChanged?.Invoke(this, EventArgs.Empty);
            await LoadTrackCoreAsync(track, startPosition, requestId, forceRefresh, previous, restoringOutput, forceHqFallback, loadToken).ConfigureAwait(false);
        }
        finally
        {
            if (Interlocked.CompareExchange(ref _loadingRequestId, 0, requestId) == requestId)
                TrackLoadingChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task LoadTrackCoreAsync(
        Track track,
        TimeSpan? startPosition,
        int requestId,
        bool forceRefresh,
        bool previous,
        bool restoringOutput,
        bool forceHqFallback,
        CancellationToken loadToken)
    {
        if (!forceHqFallback)
        {
            _losslessMediaFallbackTrackId = null;
        }

        if (_isPlaying && !_isMuted && _currentTrack != null)
            await FadeOutAsync(requestId).ConfigureAwait(false);
        if (requestId != _playRequestId || _isDisposed || loadToken.IsCancellationRequested) return;
        Interlocked.Exchange(ref _stallCount, 0);
        _currentQuality = null;
        CurrentQualityChanged?.Invoke(this, null);
        // Opening even a preloaded URL can take seconds. Silence both backends first.
        if (_currentInputNode != null)
        {
            try
            {
                _currentInputNode.Stop();
                if (_deviceOutput != null)
                {
                    try { _currentInputNode.RemoveOutgoingConnection(_deviceOutput); } catch { }
                }
                _currentInputNode.MediaSourceCompleted -= OnInputNodeMediaCompleted;
                _currentInputNode.Dispose();
            }
            catch { }
            _currentInputNode = null;
        }
        try
        {
            _mediaPlayer.Pause();
            _mediaPlayer.Source = null;
        }
        catch { }

        _positionTimer.Stop();
        _currentMediaSource?.Dispose();
        _currentMediaSource = null;

        // Cancel previous background preloads
        _preloadTriggeredForTrackId = null;
        var oldPreloadCts = Interlocked.Exchange(ref _preloadCts, null);
        if (oldPreloadCts != null)
        {
            try { oldPreloadCts.Cancel(); } catch { }
            try { oldPreloadCts.Dispose(); } catch { }
        }

        _isPlaying = false;
        _smtc.PlaybackStatus = MediaPlaybackStatus.Paused;
        IsPlayingChanged?.Invoke(this, false);
        _lastKnownPosition = _restoredPosition = startPosition ?? TimeSpan.Zero;
        IsPreviousTrackTransition = previous;
        _currentTrack = track;
        if (!restoringOutput) CurrentTrackChanged?.Invoke(this, track);
        PositionChanged?.Invoke(this, _restoredPosition);
        UpdateSmtcMetadata(track);
        RequestSaveState();

        AudioQualityPreference? overridePref = forceHqFallback ? AudioQualityPreference.HighestBitrate : null;
        var (streamUrl, quality) = await ResolveTrackStreamAsync(
            track.Id,
            forceRefresh,
            usePreload: !forceHqFallback,
            overridePreference: overridePref,
            cancellationToken: loadToken).ConfigureAwait(false);
        if (requestId != _playRequestId || loadToken.IsCancellationRequested) return;
        _preloadedTrack = null;
        if (string.IsNullOrWhiteSpace(streamUrl))
        {
            if (requestId == _playRequestId)
            {
                _consecutivePlaybackFailures++;
                if (_consecutivePlaybackFailures >= 3)
                {
                    _consecutivePlaybackFailures = 0;
                    _isPlaying = false;
                    IsPlayingChanged?.Invoke(this, false);
                    try
                    {
                        _mediaPlayer.Pause();
                    }
                    catch { }
                    PlaybackFailed?.Invoke(this, "RegionRestrictionOrNetworkError");
                    return;
                }

                await NextAsync().ConfigureAwait(false);
            }
            return;
        }

        _currentTrackNormalizationGain = CalculateNormalizationGain(track);
        if (track.R128 == null)
        {
            _ = FetchTrackR128Async(track);
        }

        var (source, inputNode, effectiveQuality) = await OpenPlayableSourceAsync(
            track.Id,
            streamUrl,
            quality,
            requestId,
            requireAudioGraph: false,
            loadToken).ConfigureAwait(false);
        if (requestId != _playRequestId || loadToken.IsCancellationRequested)
        {
            inputNode?.Dispose();
            source?.Dispose();
            return;
        }

        if (source == null)
        {
            _consecutivePlaybackFailures++;
            if (_consecutivePlaybackFailures >= 3)
            {
                _consecutivePlaybackFailures = 0;
                _isPlaying = false;
                IsPlayingChanged?.Invoke(this, false);
                PlaybackFailed?.Invoke(this, "MediaPlaybackError");
                return;
            }

            await NextAsync().ConfigureAwait(false);
            return;
        }

        if (inputNode != null && _audioGraph != null && _deviceOutput != null)
        {
            try
            {
                _mediaPlayer.Pause();
                _mediaPlayer.Source = null;
            }
            catch { }

            if (_currentInputNode != null)
            {
                _currentInputNode.Stop();
                _currentInputNode.RemoveOutgoingConnection(_deviceOutput);
                _currentInputNode.MediaSourceCompleted -= OnInputNodeMediaCompleted;
                _currentInputNode.Dispose();
                _currentInputNode = null;
            }
            _currentMediaSource?.Dispose();
            _currentMediaSource = source;

            _currentInputNode = inputNode;
            _currentInputNode.PlaybackSpeedFactor = PlaybackRate;
            _currentInputNode.OutgoingGain = _currentTrackNormalizationGain;
            _currentInputNode.AddOutgoingConnection(_deviceOutput);
            _currentInputNode.MediaSourceCompleted += OnInputNodeMediaCompleted;

            if (_currentInputNode.Duration > TimeSpan.Zero)
            {
                var nodeDur = _currentInputNode.Duration;
                if (_currentTrack != null && _currentTrack.DurationMs <= 0)
                {
                    _currentTrack.DurationMs = (long)nodeDur.TotalMilliseconds;
                }
                DurationChanged?.Invoke(this, nodeDur);
            }

            // Seek may have changed the requested position while the source was opening.
            startPosition = _restoredPosition;
            if (startPosition.HasValue && startPosition.Value > TimeSpan.Zero)
            {
                try
                {
                    _currentInputNode.Seek(startPosition.Value);
                }
                catch { }
            }

            _currentInputNode.Start();
            _audioGraph.Start();
            _consecutivePlaybackFailures = 0;
            if (!restoringOutput) OnTrackStarted(track, requestId);
            _currentQuality = effectiveQuality;
            CurrentQualityChanged?.Invoke(this, effectiveQuality);
            _isPlaying = true;
            _smtc.PlaybackStatus = MediaPlaybackStatus.Playing;
            UpdateSmtcTimeline(startPosition ?? TimeSpan.Zero, Duration);
            IsPlayingChanged?.Invoke(this, true);
            _positionTimer.Start();
            if (startPosition.HasValue && startPosition.Value > TimeSpan.Zero)
            {
                PositionChanged?.Invoke(this, startPosition.Value);
            }
            _restoredPosition = TimeSpan.Zero;

            TriggerUpcomingTracksPreload();
            return;
        }

        if (_currentInputNode != null)
        {
            try
            {
                _currentInputNode.Stop();
                if (_deviceOutput != null)
                {
                    try { _currentInputNode.RemoveOutgoingConnection(_deviceOutput); } catch { }
                }
                _currentInputNode.MediaSourceCompleted -= OnInputNodeMediaCompleted;
                _currentInputNode.Dispose();
            }
            catch { }
            _currentInputNode = null;
        }
        _currentMediaSource?.Dispose();
        _currentMediaSource = source;

        _mediaPlayer.Volume = MediaGain;
        _mediaPlayer.Source = source;
        _mediaPlayer.PlaybackSession.PlaybackRate = PlaybackRate;
        startPosition = _restoredPosition;
        if (startPosition.HasValue && startPosition.Value > TimeSpan.Zero)
        {
            try
            {
                _mediaPlayer.PlaybackSession.Position = startPosition.Value;
            }
            catch { }
        }
        _mediaPlayer.Play();
        _currentQuality = effectiveQuality;
        if (!restoringOutput) OnTrackStarted(track, requestId);
        CurrentQualityChanged?.Invoke(this, effectiveQuality);
        if (startPosition.HasValue && startPosition.Value > TimeSpan.Zero)
        {
            PositionChanged?.Invoke(this, startPosition.Value);
        }
        _restoredPosition = TimeSpan.Zero;

        TriggerUpcomingTracksPreload();
    }

    private void OnInputNodeMediaCompleted(MediaSourceAudioInputNode sender, object args)
    {
        // A slow prefetch must not swallow the real end of the current track.
        if (!ReferenceEquals(sender, _currentInputNode) || _isDisposed || HasPendingLoad) return;
        CancelActiveCrossfade();

        HandleNaturalEnd();
    }

    private void UpdateSmtcMetadata(Track track)
    {
        try
        {
            _smtc.DisplayUpdater.Type = MediaPlaybackType.Music;
            _smtc.DisplayUpdater.AppMediaId = "WinYandex";
            _smtc.DisplayUpdater.MusicProperties.Title = track.FullTitle;
            _smtc.DisplayUpdater.MusicProperties.Artist = track.ArtistNames;
            _smtc.DisplayUpdater.MusicProperties.AlbumTitle = track.AlbumTitle;

            var coverUrl = track.GetCoverUrl(400);
            if (!string.IsNullOrWhiteSpace(coverUrl))
            {
                _smtc.DisplayUpdater.Thumbnail = RandomAccessStreamReference.CreateFromUri(new Uri(coverUrl));
            }
            else
            {
                _smtc.DisplayUpdater.Thumbnail = null;
            }

            _smtc.DisplayUpdater.Update();
            UpdateSmtcTimeline(Position, track.Duration > TimeSpan.Zero ? track.Duration : Duration);
        }
        catch
        {
            // Defensive: SMTC display update can fail if OS component is busy
        }
    }

    private void UpdateSmtcTimeline(TimeSpan position, TimeSpan duration)
    {
        try
        {
            if (duration <= TimeSpan.Zero) return;
            var clamped = position < TimeSpan.Zero ? TimeSpan.Zero : (position > duration ? duration : position);
            _smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero,
                MinSeekTime = TimeSpan.Zero,
                Position = clamped,
                MaxSeekTime = duration,
                EndTime = duration
            });
            Interlocked.Exchange(ref _lastSmtcTimelineTicks, Environment.TickCount64);
        }
        catch
        {
            // Defensive: SMTC timeline update can fail if OS component is busy
        }
    }

    private void OnSmtcPlaybackPositionChangeRequested(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs args)
    {
        var requested = args.RequestedPlaybackPosition;
        var dq = App.MainDispatcherQueue;
        if (dq != null && !dq.HasThreadAccess)
            dq.TryEnqueue(() => Seek(requested));
        else
            Seek(requested);
    }

    private void OnPlaybackStateChanged(MediaPlaybackSession session, object args)
    {
        // When AudioGraph is active, it manages its own state and SMTC status directly.
        // MediaPlayer session is only monitored when AudioGraph is not available.
        if (_audioGraph != null && _currentInputNode != null)
        {
            return;
        }

        var state = session.PlaybackState;
        SetBuffering(state == MediaPlaybackState.Buffering);
        _isPlaying = state == MediaPlaybackState.Playing;

        switch (state)
        {
            case MediaPlaybackState.Playing:
                _consecutivePlaybackFailures = 0;
                if (session.PlaybackRate != PlaybackRate) session.PlaybackRate = PlaybackRate;
                _smtc.PlaybackStatus = MediaPlaybackStatus.Playing;
                _positionTimer.Start();
                break;
            case MediaPlaybackState.Paused:
                _smtc.PlaybackStatus = MediaPlaybackStatus.Paused;
                _positionTimer.Stop();
                break;
            case MediaPlaybackState.None:
                _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
                _positionTimer.Stop();
                break;
            default:
                _smtc.PlaybackStatus = MediaPlaybackStatus.Stopped;
                _positionTimer.Stop();
                break;
        }

        IsPlayingChanged?.Invoke(this, _isPlaying);
    }

    private void OnNaturalDurationChanged(MediaPlaybackSession session, object args)
    {
        DurationChanged?.Invoke(this, session.NaturalDuration);
    }

    private void HandleNaturalEnd()
    {
        if (PauseAtTrackEnd && _currentTrack is { } track)
        {
            PauseAtTrackEnd = false;
            double seconds = Duration.TotalSeconds > 0 ? Duration.TotalSeconds : Position.TotalSeconds;
            Pause();
            Seek(TimeSpan.Zero);
            TrackEnded?.Invoke(this, (track, Math.Max(0, seconds), false));
        }
        else if (_repeatMode == RepeatMode.One)
        {
            Seek(TimeSpan.Zero);
            Play();
        }
        else
        {
            _ = NextInternalAsync(isNaturalEnd: true);
        }
    }

    private void OnMediaEnded(MediaPlayer sender, object args)
    {
        if (_isDisposed || HasPendingLoad || _currentInputNode != null || _mediaPlayer.Source == null) return;

        HandleNaturalEnd();
    }

    private long _lastNavTicks;
    private readonly object _navDebounceLock = new();
    private bool CheckNavDebounce(int thresholdMs = 350)
    {
        lock (_navDebounceLock)
        {
            long now = Environment.TickCount64;
            long diff = now - _lastNavTicks;
            if (diff < thresholdMs)
            {
                return false;
            }
            _lastNavTicks = now;
            return true;
        }
    }

    private long _lastPlayPauseTicks;
    private readonly object _playPauseDebounceLock = new();
    private bool CheckPlayPauseDebounce(int thresholdMs = 300)
    {
        lock (_playPauseDebounceLock)
        {
            long now = Environment.TickCount64;
            if (now - _lastPlayPauseTicks < thresholdMs)
            {
                return false;
            }
            _lastPlayPauseTicks = now;
            return true;
        }
    }



    private void RebuildPlayOrder()
    {
        int currentQueueIndex = (_orderIndex >= 0 && _orderIndex < _playOrder.Count)
            ? _playOrder[_orderIndex]
            : -1;

        int count = _queue.Count;
        _playOrder = Enumerable.Range(0, count).ToList();

        if (_isShuffle && count > 1)
        {
            // Fisher-Yates shuffle
            for (int i = count - 1; i > 0; i--)
            {
                int j = RandomNumberGenerator.GetInt32(i + 1);
                (_playOrder[i], _playOrder[j]) = (_playOrder[j], _playOrder[i]);
            }
        }

        if (currentQueueIndex >= 0 && currentQueueIndex < count)
        {
            _orderIndex = _playOrder.IndexOf(currentQueueIndex);
        }
    }

    private async Task HandleSloplessAiCheckAsync(Track track, int requestId)
    {
        string behavior = _settingsService.SloplessBehavior;
        bool StillCurrent() => requestId == Volatile.Read(ref _playRequestId) &&
            ReferenceEquals(_currentTrack, track) && _settingsService.SloplessEnabled &&
            _settingsService.SloplessBehavior == behavior;

        try
        {
            var evaluation = await _sloplessService.EvaluateTrackAsync(track).ConfigureAwait(false);
            if (!evaluation.IsAi || behavior == "nothing" || !StillCurrent()) return;

            await Task.Delay(350).ConfigureAwait(false);
            if (!StillCurrent()) return;

            bool isLiked = track.IsLiked || _yandexMusicService.IsTrackLiked(track.Id);

            if (behavior == "dislike" || (behavior == "dislike_if_not_liked" && !isLiked))
            {
                bool saved = await _yandexMusicService.DislikeTrackAsync(track.Id).ConfigureAwait(false);
                if (!StillCurrent()) return;
                if (!saved)
                {
                    TrackSkippedWithReason?.Invoke(this, App.Loc?.CurrentLanguage == "en"
                        ? "Couldn't dislike this track (Slopless)" : "Не удалось поставить дизлайк (Slopless)");
                    return;
                }
                TrackSkippedWithReason?.Invoke(this, App.Loc?.CurrentLanguage == "en" ? "AI track skipped & disliked (Slopless)" : "ИИ-трек пропущен и заблокирован (Slopless)");
                if (StillCurrent()) await NextAsync().ConfigureAwait(false);
            }
            else if (behavior == "skip" || (behavior == "skip_if_not_liked" && !isLiked))
            {
                TrackSkippedWithReason?.Invoke(this, App.Loc?.CurrentLanguage == "en" ? "AI track skipped (Slopless)" : "ИИ-трек пропущен (Slopless)");
                if (StillCurrent()) await NextAsync().ConfigureAwait(false);
            }
            else if (behavior == "like")
            {
                // TrackLikeChanged/TrackDislikeChanged update bound collections on the UI thread.
                await _yandexMusicService.LikeTrackAsync(track.LibraryTrackId).ConfigureAwait(false);
            }
        }
        catch { }
    }

    private double CalculateNormalizationGain(Track? track) =>
        _settingsService.NormalizeVolume && track?.R128 is { } info
            ? AudioGain.Normalize(info.I, info.Tp, _settingsService.LoudnessTargetLufs) : 1;

    private void UpdateCurrentTrackNormalizationGain()
    {
        _currentTrackNormalizationGain = CalculateNormalizationGain(_currentTrack);

        if (!_isCrossfading && (!HasPendingLoad || _currentInputNode != null))
            _ = RampNormalizationAsync(Interlocked.Increment(ref _gainVersion));
    }

    private async Task FetchTrackR128Async(Track track)
    {
        try
        {
            var tracks = await _yandexMusicService.GetTracksAsync(new[] { track.Id }).ConfigureAwait(false);
            if (tracks != null && tracks.Count > 0 && tracks[0].R128 != null)
            {
                track.R128 = tracks[0].R128;
                if (ReferenceEquals(track, _currentTrack) && !_isDisposed)
                {
                    UpdateCurrentTrackNormalizationGain();
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[FetchTrackR128Async] Failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        SaveCurrentState();
        _isDisposed = true;
        _smtc.PlaybackPositionChangeRequested -= OnSmtcPlaybackPositionChangeRequested;
        StopWatchingOutputDevices();
        Windows.Media.Devices.MediaDevice.DefaultAudioRenderDeviceChanged -= OnOutputChanged;
        if (_audioGraph != null) _audioGraph.UnrecoverableErrorOccurred -= OnGraphFailure;
        CancelPendingPlayback();
        CancelActiveCrossfade();

        var oldPreloadCts = Interlocked.Exchange(ref _preloadCts, null);
        if (oldPreloadCts != null)
        {
            try { oldPreloadCts.Cancel(); } catch { }
            try { oldPreloadCts.Dispose(); } catch { }
        }

        lock (_saveTimerLock)
        {
            _debouncedSaveTimer?.Dispose();
            _debouncedSaveTimer = null;
        }

        if (_settingChangedHandler != null) _settingsService.SettingChanged -= _settingChangedHandler;
        if (_trackReplacementChangedHandler != null) _fckCensorService.TrackReplacementChanged -= _trackReplacementChangedHandler;
        if (_equalizerChangedHandler != null) _equalizerService.EqualizerChanged -= _equalizerChangedHandler;
        _smtc.PlaybackPositionChangeRequested -= OnSmtcPlaybackPositionChangeRequested;

        _positionTimer.Stop();
        _positionTimer.Dispose();

        var oldNode = Interlocked.Exchange(ref _currentInputNode, null);
        if (oldNode != null)
        {
            oldNode.MediaSourceCompleted -= OnInputNodeMediaCompleted;
            oldNode.Dispose();
        }
        Interlocked.Exchange(ref _currentMediaSource, null)?.Dispose();
        _fadingOutNode?.Dispose();
        _fadingOutMediaSource?.Dispose();
        _deviceOutput?.Dispose();
        _audioGraph?.Dispose();

        _mediaPlayer.PlaybackSession.PlaybackStateChanged -= OnPlaybackStateChanged;
        _mediaPlayer.PlaybackSession.NaturalDurationChanged -= OnNaturalDurationChanged;
        _mediaPlayer.MediaEnded -= OnMediaEnded;
        _mediaPlayer.Dispose();
    }
}
