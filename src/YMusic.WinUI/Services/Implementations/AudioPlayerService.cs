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
    private CancellationTokenSource? _preloadCts;
    private EventHandler<string>? _settingChangedHandler;
    private EventHandler<string>? _trackReplacementChangedHandler;
    private EventHandler? _equalizerChangedHandler;
    private bool _isPlaying;
    private RepeatMode _repeatMode = RepeatMode.None;
    private bool _isShuffle;
    private bool _isDisposed;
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

    private void CancelPendingPlayback()
    {
        SetBuffering(false);
        _lastAdvance = 0;
        Interlocked.Increment(ref _playRequestId);
        if (Interlocked.Exchange(ref _loadingRequestId, 0) != 0)
            TrackLoadingChanged?.Invoke(this, EventArgs.Empty);
    }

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

    public double Volume
    {
        get => _volume;
        set
        {
            double clamped = Math.Clamp(value, 0.0, 100.0);
            if (Math.Abs(_volume - clamped) < 0.01) return;
            _volume = clamped;
            if (_currentInputNode == null) Interlocked.Increment(ref _gainVersion);
            _mediaPlayer.Volume = Math.Clamp((_volume / 100.0) * _currentTrackNormalizationGain, 0.0, 1.0);
            if (_deviceOutput != null)
            {
                _deviceOutput.OutgoingGain = _isMuted ? 0.0 : (_volume / 100.0);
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
                _deviceOutput.OutgoingGain = _isMuted ? 0.0 : (_volume / 100.0);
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
        ISloplessService sloplessService)
    {
        _yandexMusicService = yandexMusicService;
        _equalizerService = equalizerService;
        _playbackStateStorage = playbackStateStorage;
        _fckCensorService = fckCensorService;
        _audioCacheService = audioCacheService;
        _settingsService = settingsService;
        _sloplessService = sloplessService;

        IsPreloadingEnabled = _settingsService.GaplessPreloadEnabled;
        _settingChangedHandler = async (_, prop) =>
        {
            try
            {
                if (prop == nameof(ISettingsService.GaplessPreloadEnabled))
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
                else if (prop == nameof(ISettingsService.NormalizeVolume))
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
                    RequestSaveState();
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
                        saved.PlayOrder.All(idx => idx >= 0 && idx < saved.Queue.Count))
                    {
                        _playOrder = new List<int>(saved.PlayOrder);
                    }
                    else
                    {
                        RebuildPlayOrder();
                    }

                    _orderIndex = Math.Clamp(saved.OrderIndex, 0, _playOrder.Count - 1);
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

        if (!Track.IsSameTrackId(current[0].Id, incoming[0].Id)) return false;
        if (!Track.IsSameTrackId(current[^1].Id, incoming[^1].Id)) return false;
        int mid = current.Count / 2;
        if (!Track.IsSameTrackId(current[mid].Id, incoming[mid].Id)) return false;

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

    public async Task PlayQueueAsync(IEnumerable<Track> queue, int startIndex = 0)
    {
        var tracks = queue as IList<Track> ?? queue.ToList();
        if (tracks.Count == 0)
        {
            return;
        }
        _consecutivePlaybackFailures = 0;

        bool raiseQueueChanged = false;
        Track? trackToPlay = null;
        lock (_queueLock)
        {
            bool isSame = IsSameQueue(_queue, tracks);
            if (!isSame)
            {
                _queue.Clear();
                _queue.AddRange(tracks);
                RebuildPlayOrder();
                raiseQueueChanged = true;
            }

            int targetIndex = Math.Clamp(startIndex, 0, _queue.Count - 1);
            if (!_queue[targetIndex].Available)
            {
                int firstAvailable = _queue.FindIndex(targetIndex, t => t.Available);
                if (firstAvailable < 0) firstAvailable = _queue.FindIndex(t => t.Available);
                if (firstAvailable >= 0)
                {
                    targetIndex = firstAvailable;
                }
                else
                {
                    trackToPlay = null;
                    goto AfterQueueLock;
                }
            }
            _orderIndex = _playOrder.IndexOf(targetIndex);
            trackToPlay = _queue[targetIndex];
        }

        AfterQueueLock:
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

    public void Play()
    {
        if (_currentInputNode != null && _audioGraph != null)
        {
            _currentInputNode.Start();
            _fadingOutNode?.Start();
            _audioGraph.Start();
            _isPlaying = true;
            _smtc.PlaybackStatus = MediaPlaybackStatus.Playing;
            IsPlayingChanged?.Invoke(this, true);
            _positionTimer.Start();
            return;
        }

        if (_currentInputNode == null && _mediaPlayer.Source == null && _currentTrack != null)
        {
            _ = LoadAndPlayTrackAsync(_currentTrack, _restoredPosition);
            return;
        }

        _mediaPlayer.Play();
    }

    public void Pause()
    {
        CancelPendingPlayback();
        CancelActiveCrossfade();
        if (_currentInputNode != null && _audioGraph != null)
        {
            _currentInputNode.Stop();
            _fadingOutNode?.Stop();
            _isPlaying = false;
            _smtc.PlaybackStatus = MediaPlaybackStatus.Paused;
            IsPlayingChanged?.Invoke(this, false);
            _positionTimer.Stop();
            RequestSaveState();
            return;
        }

        _mediaPlayer.Pause();
        _mediaPlayer.Volume = Math.Clamp(_volume / 100 * _currentTrackNormalizationGain, 0, 1);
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
            var lastTrack = _currentTrack ?? (_queue.Count > 0 ? _queue[^1] : null);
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

        await LoadAndPlayTrackAsync(track).ConfigureAwait(false);
    }

    public void Seek(TimeSpan position)
    {
        CancelActiveCrossfade();
        var duration = Duration;
        double maxSec = duration.TotalSeconds > 0 ? duration.TotalSeconds : double.MaxValue;
        var clamped = TimeSpan.FromSeconds(Math.Clamp(position.TotalSeconds, 0, maxSec));
        _restoredPosition = clamped;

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

        var (streamUrl, quality) = await ResolveTrackStreamAsync(track.Id, forceRefresh: true).ConfigureAwait(false);
        if (requestId != _playRequestId)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(streamUrl))
        {
            var source = MediaSource.CreateFromUri(new Uri(streamUrl));

            if (_audioGraph != null && _deviceOutput != null)
            {
                try
                {
                    var inputResult = await _audioGraph.CreateMediaSourceAudioInputNodeAsync(source);
                    if (requestId != _playRequestId)
                    {
                        inputResult.Node?.Dispose();
                        source.Dispose();
                        return;
                    }

                    if (inputResult.Status == MediaSourceAudioInputNodeCreationStatus.Success && inputResult.Node != null)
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
                            _currentInputNode.RemoveOutgoingConnection(_deviceOutput);
                            _currentInputNode.MediaSourceCompleted -= OnInputNodeMediaCompleted;
                            _currentInputNode.Dispose();
                            _currentInputNode = null;
                        }
                        _currentMediaSource?.Dispose();
                        _currentMediaSource = source;

                        _currentInputNode = inputResult.Node;
                        _currentInputNode.OutgoingGain = _currentTrackNormalizationGain;
                        _currentInputNode.AddOutgoingConnection(_deviceOutput);
                        _currentInputNode.MediaSourceCompleted += OnInputNodeMediaCompleted;
                        _currentInputNode.Seek(graphPosition);
                        _currentQuality = quality;
                        CurrentQualityChanged?.Invoke(this, quality);
                        if (graphPlaying)
                        {
                            _currentInputNode.Start();
                            _audioGraph.Start();
                            _isPlaying = true;
                            _smtc.PlaybackStatus = MediaPlaybackStatus.Playing;
                            IsPlayingChanged?.Invoke(this, true);
                        }
                        return;
                    }
                }
                catch
                {
                }
            }

            if (requestId != _playRequestId)
            {
                source.Dispose();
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
            Seek(resumePosition);
            _currentQuality = quality;
            CurrentQualityChanged?.Invoke(this, quality);
            if (resumePlayback)
            {
                _mediaPlayer.Play();
            }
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
        var (url, quality) = await ResolveTrackStreamAsync(nextTrack.Id).ConfigureAwait(false);
        if (token.IsCancellationRequested) return;
        if (!string.IsNullOrEmpty(url) && quality?.IsReplacement != true)
            _preloadedTrack = new PreloadedTrack(nextTrack.Id, url, quality, preference);

        // 2. Resolve upcoming track 2 (orderIndex + 2) to pre-cache as well
        if (nextNextTrack != null && _audioCacheService != null && !_audioCacheService.IsTrackCached(nextNextTrack.Id))
        {
            _ = ResolveTrackStreamAsync(nextNextTrack.Id);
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

    private string? _crossfadeAttemptedForTrackId;

    private void CheckCrossfade(TimeSpan pos)
    {
        if (!_settingsService.CrossfadeEnabled) return;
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
        double maxAllowedSeconds = dur.TotalSeconds * 0.4;
        double crossfadeSec = Math.Min(configuredSeconds, maxAllowedSeconds);
        if (crossfadeSec < 1.0) return;

        var remaining = dur - pos;
        if (remaining.TotalSeconds <= crossfadeSec && remaining.TotalSeconds > 0.3 && pos.TotalSeconds > 3.0)
        {
            _crossfadeAttemptedForTrackId = currentId;
            _ = TryStartCrossfadeAsync((int)Math.Round(crossfadeSec));
        }
    }

    private async Task TryStartCrossfadeAsync(int crossfadeSeconds)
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

            var (streamUrl, quality) = await ResolveTrackStreamAsync(nextTrack.Id, usePreload: true).ConfigureAwait(false);

            if (baseRequestId != _playRequestId || ct.IsCancellationRequested || string.IsNullOrWhiteSpace(streamUrl) || _audioGraph == null || _deviceOutput == null)
            {
                return;
            }

            var nextSource = Windows.Media.Core.MediaSource.CreateFromUri(new Uri(streamUrl));
            var inputResult = await _audioGraph.CreateMediaSourceAudioInputNodeAsync(nextSource);
            if (baseRequestId != _playRequestId || ct.IsCancellationRequested ||
                inputResult.Status != Windows.Media.Audio.MediaSourceAudioInputNodeCreationStatus.Success ||
                inputResult.Node == null)
            {
                inputResult.Node?.Dispose();
                nextSource.Dispose();
                return;
            }

            var nextNode = inputResult.Node;
            nextNode.OutgoingGain = 0.0;
            nextNode.AddOutgoingConnection(_deviceOutput);
            double oldTrackGain = _currentTrackNormalizationGain;
            double nextTrackGain = CalculateNormalizationGain(nextTrack);
            if (ct.IsCancellationRequested || baseRequestId != _playRequestId)
            {
                nextNode.Dispose();
                nextSource.Dispose();
                return;
            }
            _currentTrackNormalizationGain = nextTrackGain;

            var oldNode = _currentInputNode;
            if (oldNode != null)
            {
                oldNode.MediaSourceCompleted -= OnInputNodeMediaCompleted;
            }
            _fadingOutNode = oldNode;
            _fadingOutMediaSource = _currentMediaSource;
            _currentInputNode = nextNode;
            _currentMediaSource = nextSource;
            nextNode.MediaSourceCompleted += OnInputNodeMediaCompleted;
            nextNode.Start();

            var finishedTrack = _currentTrack;
            double finishedPlayedSeconds = oldNode != null
                ? Math.Max(0, oldNode.Position.TotalSeconds)
                : Math.Max(0, Position.TotalSeconds);
            if (finishedTrack != null)
            {
                TrackEnded?.Invoke(this, (finishedTrack, finishedPlayedSeconds, false));
            }

            lock (_queueLock)
            {
                _orderIndex = nextOrderIndex;
            }
            _lastKnownPosition = TimeSpan.Zero;
            _stallCount = 0;
            _currentTrack = nextTrack;
            _currentQuality = quality;
            _preloadedTrack = null;
            _preloadTriggeredForTrackId = null;
            CurrentTrackChanged?.Invoke(this, nextTrack);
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
            double fadeMs = Math.Clamp(remainingMs, 1, crossfadeSeconds * 1000);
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

                double t = Math.Min(1, (Environment.TickCount64 - started) / fadeMs);
                var (gainOut, gainIn) = AudioGain.Crossfade(t);
                nextTrackGain += (_currentTrackNormalizationGain - nextTrackGain) * 0.25;

                if (_fadingOutNode != null)
                {
                    _fadingOutNode.OutgoingGain = gainOut * oldTrackGain;
                }
                if (ReferenceEquals(_currentInputNode, nextNode))
                {
                    nextNode.OutgoingGain = gainIn * nextTrackGain;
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

    private async Task<(string? Url, StreamAudioQuality? Quality)> ResolveTrackStreamAsync(string trackId, bool forceRefresh = false, bool usePreload = false)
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

        // Instant local playback from LRU Audio Disk Cache (0 ms network latency)
        if (!forceRefresh && _audioCacheService != null && _audioCacheService.TryGetCachedTrack(trackId, out var cachedPath, out var cachedQuality))
        {
            return (cachedPath, cachedQuality);
        }

        if (!forceRefresh && usePreload && _preloadedTrack is { } ready &&
            ready.Preference == _settingsService.PreferredQuality && Track.IsSameTrackId(ready.TrackId, trackId))
            return (ready.StreamUrl, ready.Quality);

        var preference = _settingsService.PreferredQuality;
        (string? Url, StreamAudioQuality? Quality) streamInfo;
        try
        {
            streamInfo = await _yandexMusicService.GetTrackStreamInfoAsync(trackId).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            RecordAudioError(ex.GetType().Name);
            return (null, null);
        }
        if (preference == _settingsService.PreferredQuality && !string.IsNullOrEmpty(streamInfo.Url) && _audioCacheService != null)
        {
            // Non-blocking background caching to disk for subsequent instant replays
            _audioCacheService.EnqueueDownload(trackId, streamInfo.Url, streamInfo.Quality);
        }

        return streamInfo;
    }

    private async Task LoadAndPlayTrackAsync(Track track, TimeSpan? startPosition = null, bool forceRefresh = false)
    {
        CancelActiveCrossfade();
        int requestId = Interlocked.Increment(ref _playRequestId);

        Interlocked.Exchange(ref _loadingRequestId, requestId);
        _crossfadeAttemptedForTrackId = null;
        SetBuffering(false);
        _lastAdvance = 0;
        try
        {
            TrackLoadingChanged?.Invoke(this, EventArgs.Empty);
            await LoadTrackCoreAsync(track, startPosition, requestId, forceRefresh).ConfigureAwait(false);
        }
        finally
        {
            if (Interlocked.CompareExchange(ref _loadingRequestId, 0, requestId) == requestId)
                TrackLoadingChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task LoadTrackCoreAsync(Track track, TimeSpan? startPosition, int requestId, bool forceRefresh)
    {
        if (_isPlaying && !_isMuted && _currentTrack != null)
            await FadeOutAsync(requestId).ConfigureAwait(false);
        if (requestId != _playRequestId || _isDisposed) return;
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
        _currentTrack = track;
        CurrentTrackChanged?.Invoke(this, track);
        PositionChanged?.Invoke(this, TimeSpan.Zero);
        UpdateSmtcMetadata(track);
        RequestSaveState();

        if (_sloplessService != null && _settingsService.SloplessEnabled)
        {
            _ = HandleSloplessAiCheckAsync(track, requestId);
        }

        var (streamUrl, quality) = await ResolveTrackStreamAsync(track.Id, forceRefresh, usePreload: true).ConfigureAwait(false);
        if (requestId != _playRequestId) return;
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
        if (track != null && track.R128 == null)
        {
            _ = FetchTrackR128Async(track);
        }

        var source = MediaSource.CreateFromUri(new Uri(streamUrl));
        source.OpenOperationCompleted += (s, args) =>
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

        if (_audioGraph != null && _deviceOutput != null)
        {
            try
            {
                var inputResult = await _audioGraph.CreateMediaSourceAudioInputNodeAsync(source);
                if (requestId != _playRequestId)
                {
                    inputResult.Node?.Dispose();
                    source.Dispose();
                    return;
                }

                if (inputResult.Status == MediaSourceAudioInputNodeCreationStatus.Success && inputResult.Node != null)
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

                    _currentInputNode = inputResult.Node;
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
                    _currentQuality = quality;
                    CurrentQualityChanged?.Invoke(this, quality);
                    _isPlaying = true;
                    _smtc.PlaybackStatus = MediaPlaybackStatus.Playing;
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
            }
            catch (Exception ex)
            {
                RecordAudioError(ex.GetType().Name);
                System.Diagnostics.Debug.WriteLine($"[AudioGraph Playback Fallback] {ex.Message}");
            }
        }

        if (requestId != _playRequestId)
        {
            source.Dispose();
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

        _mediaPlayer.Volume = Math.Clamp((_volume / 100.0) * _currentTrackNormalizationGain, 0.0, 1.0);
        _mediaPlayer.Source = source;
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
        _currentQuality = quality;
        CurrentQualityChanged?.Invoke(this, quality);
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

        if (_repeatMode == RepeatMode.One)
        {
            Seek(TimeSpan.Zero);
            Play();
            return;
        }

        _ = NextInternalAsync(isNaturalEnd: true);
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
        }
        catch
        {
            // Defensive: SMTC display update can fail if OS component is busy
        }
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

    private void OnMediaEnded(MediaPlayer sender, object args)
    {
        if (_isDisposed || HasPendingLoad || _currentInputNode != null || _mediaPlayer.Source == null) return;

        if (_repeatMode == RepeatMode.One)
        {
            Seek(TimeSpan.Zero);
            Play();
            return;
        }

        _ = NextInternalAsync(isNaturalEnd: true);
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
        try
        {
            var evaluation = await _sloplessService.EvaluateTrackAsync(track).ConfigureAwait(false);
            if (!evaluation.IsAi) return;

            if (requestId != _playRequestId || _currentTrack?.Id != track.Id) return;

            string behavior = _settingsService.SloplessBehavior;
            if (behavior == "nothing") return;

            await Task.Delay(350).ConfigureAwait(false);
            if (requestId != _playRequestId || _currentTrack?.Id != track.Id) return;

            bool isLiked = track.IsLiked || _yandexMusicService.IsTrackLiked(track.Id);

            if (behavior == "dislike" || (behavior == "dislike_if_not_liked" && !isLiked))
            {
                try
                {
                    await _yandexMusicService.DislikeTrackAsync(track.Id).ConfigureAwait(false);
                    track.IsDisliked = true;
                }
                catch { }

                TrackSkippedWithReason?.Invoke(this, App.Loc?.CurrentLanguage == "en" ? "AI track skipped & disliked (Slopless)" : "ИИ-трек пропущен и заблокирован (Slopless)");
                await NextAsync().ConfigureAwait(false);
            }
            else if (behavior == "skip" || (behavior == "skip_if_not_liked" && !isLiked))
            {
                TrackSkippedWithReason?.Invoke(this, App.Loc?.CurrentLanguage == "en" ? "AI track skipped (Slopless)" : "ИИ-трек пропущен (Slopless)");
                await NextAsync().ConfigureAwait(false);
            }
            else if (behavior == "like")
            {
                try
                {
                    track.IsLiked = await _yandexMusicService.LikeTrackAsync(track.LibraryTrackId).ConfigureAwait(false);
                }
                catch { }
            }
        }
        catch { }
    }

    private double CalculateNormalizationGain(Track? track) =>
        _settingsService.NormalizeVolume && track?.R128 is { } info
            ? AudioGain.Normalize(info.I, info.Tp) : 1;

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
        _outputLock.Dispose();

        _mediaPlayer.PlaybackSession.PlaybackStateChanged -= OnPlaybackStateChanged;
        _mediaPlayer.PlaybackSession.NaturalDurationChanged -= OnNaturalDurationChanged;
        _mediaPlayer.MediaEnded -= OnMediaEnded;
        _mediaPlayer.Dispose();
    }
}
