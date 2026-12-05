#nullable enable

using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Windows.Foundation;
using Windows.Media;
using Windows.Media.Audio;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.Render;
using Windows.Storage.Streams;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI.Services.Implementations;

public sealed class AudioPlayerService : IAudioPlayerService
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
    private CancellationTokenSource? _crossfadeCts;
    private volatile bool _isCrossfading;
    private EqualizerEffectDefinition? _eq1;
    private EqualizerEffectDefinition? _eq2;
    private EqualizerEffectDefinition? _eq3;
    private LimiterEffectDefinition? _limiter;

    private readonly List<Track> _queue = new();
    private List<int> _playOrder = new();
    private int _orderIndex = -1;

    private Track? _currentTrack;
    private StreamAudioQuality? _currentQuality;
    private (string TrackId, string StreamUrl, StreamAudioQuality? Quality)? _preloadedTrack;
    private int _playRequestId = 0;
    private CancellationTokenSource? _preloadCts;

    private sealed class PreloadedAudioNode : IDisposable
    {
        public string TrackId { get; }
        public Track Track { get; }
        public string StreamUrl { get; }
        public MediaSourceAudioInputNode Node { get; }
        public MediaSource Source { get; }
        public StreamAudioQuality? Quality { get; }
        public int TrackGeneration { get; }

        public PreloadedAudioNode(string trackId, Track track, string streamUrl, MediaSourceAudioInputNode node, MediaSource source, StreamAudioQuality? quality, int generation)
        {
            TrackId = trackId;
            Track = track;
            StreamUrl = streamUrl;
            Node = node;
            Source = source;
            Quality = quality;
            TrackGeneration = generation;
        }

        public void Dispose()
        {
            try { Node.Stop(); } catch { }
            try { Node.Dispose(); } catch { }
            try { Source.Dispose(); } catch { }
        }
    }

    private PreloadedAudioNode? _preloadedAudioNode;
    private readonly object _preloadNodeLock = new();
    private CancellationTokenSource? _preloadNodeCts;
    private bool _isPlaying;
    private RepeatMode _repeatMode = RepeatMode.None;
    private bool _isShuffle;
    private bool _isDisposed;
    private double _volume = 80.0;
    private bool _isMuted;
    private TimeSpan _restoredPosition = TimeSpan.Zero;
    private DateTime _lastPeriodicSaveTime = DateTime.UtcNow;
    private readonly object _saveLock = new();
    private readonly object _saveTimerLock = new();
    private readonly object _queueLock = new();
    private readonly SemaphoreSlim _advanceLock = new(1, 1);
    private volatile int _trackGeneration;
    private System.Threading.Timer? _debouncedSaveTimer;
    private int _consecutivePlaybackFailures = 0;
    private TimeSpan _lastObservedPos = TimeSpan.Zero;
    private int _stalledAtEndTicks = 0;
    private DateTime _lastTimelineUpdateTime = DateTime.MinValue;

    public Track? CurrentTrack => _currentTrack;
    public StreamAudioQuality? CurrentQuality => _currentQuality;
    public bool IsPreloadingEnabled { get; set; } = true;
    public bool IsPlaying => _isPlaying;
    public TimeSpan Position
    {
        get
        {
            try
            {
                if (_currentInputNode != null)
                {
                    return _currentInputNode.Position;
                }
            }
            catch (ObjectDisposedException) { }
            catch (Exception) { }

            try
            {
                if (_mediaPlayer.PlaybackSession.Position > TimeSpan.Zero)
                {
                    return _mediaPlayer.PlaybackSession.Position;
                }
            }
            catch { }

            return _restoredPosition;
        }
    }

    public TimeSpan Duration
    {
        get
        {
            try
            {
                if (_currentInputNode != null && _currentInputNode.Duration > TimeSpan.Zero)
                {
                    return _currentInputNode.Duration;
                }
            }
            catch (ObjectDisposedException) { }
            catch (Exception) { }

            if (_currentTrack != null && _currentTrack.Duration > TimeSpan.Zero)
            {
                return _currentTrack.Duration;
            }
            try
            {
                var mpDur = _mediaPlayer.PlaybackSession.NaturalDuration;
                if (mpDur > TimeSpan.Zero) return mpDur;
            }
            catch { }

            return TimeSpan.Zero;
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
            double normGain = _settingsService.LoudnessNormalizationEnabled
                ? (_currentTrack?.CalculateNormalizationGain(_settingsService.LoudnessTargetLufs) ?? 1.0)
                : 1.0;
            _mediaPlayer.Volume = Math.Clamp((_volume / 100.0) * normGain, 0.0, 1.0);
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
                RebuildPlayOrder();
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
                return _queue.ToList().AsReadOnly();
            }
        }
    }

    public IReadOnlyList<Track> UpcomingQueue
    {
        get
        {
            lock (_queueLock)
            {
                if (_orderIndex < 0 || _orderIndex >= _playOrder.Count) return Array.Empty<Track>();
                var list = new List<Track>();
                for (int i = _orderIndex + 1; i < _playOrder.Count; i++)
                {
                    int trackIdx = _playOrder[i];
                    if (trackIdx >= 0 && trackIdx < _queue.Count)
                    {
                        list.Add(_queue[trackIdx]);
                    }
                }
                return list.AsReadOnly();
            }
        }
    }

    public IReadOnlyList<Track> PlayedQueue
    {
        get
        {
            lock (_queueLock)
            {
                if (_orderIndex <= 0 || _playOrder.Count == 0 || _queue.Count == 0) return Array.Empty<Track>();
                int count = Math.Min(_orderIndex, _playOrder.Count);
                var list = new List<Track>(count);
                for (int i = 0; i < count; i++)
                {
                    int trackIdx = _playOrder[i];
                    if (trackIdx >= 0 && trackIdx < _queue.Count)
                    {
                        list.Add(_queue[trackIdx]);
                    }
                }
                return list.AsReadOnly();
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
        _settingsService.SettingChanged += async (_, prop) =>
        {
            if (prop == nameof(ISettingsService.GaplessPreloadEnabled))
            {
                IsPreloadingEnabled = _settingsService.GaplessPreloadEnabled;
            }
            else if (prop == nameof(ISettingsService.PreferredQuality))
            {
                await ReloadCurrentTrackQualityAsync().ConfigureAwait(false);
            }
            else if (prop == nameof(ISettingsService.NormalizeVolume))
            {
                UpdateCurrentTrackNormalizationGain();
            }
        };

        _fckCensorService.TrackReplacementChanged += async (_, changedTrackId) =>
        {
            if (_currentTrack != null && (Track.IsSameTrackId(_currentTrack.Id, changedTrackId) || (string.IsNullOrEmpty(changedTrackId) && _fckCensorService.IsReplaced(_currentTrack.Id))))
            {
                var pos = Position;
                bool wasPlaying = _isPlaying;
                await ReloadCurrentTrackQualityAsync().ConfigureAwait(false);
                if (pos > TimeSpan.Zero)
                {
                    Seek(pos);
                }
                if (wasPlaying)
                {
                    Play();
                }
            }
        };

        _mediaPlayer = new MediaPlayer
        {
            AudioCategory = MediaPlayerAudioCategory.Media
        };
        // Disable MediaPlayer automatic command routing so SMTC ButtonPressed events are delivered manually
        _mediaPlayer.CommandManager.IsEnabled = false;
        _settingsService.SettingChanged += OnSettingsChanged;

        _mediaPlayer.CommandManager.PlayReceived += OnCommandManagerPlayReceived;
        _mediaPlayer.CommandManager.PauseReceived += OnCommandManagerPauseReceived;
        _mediaPlayer.CommandManager.NextReceived += OnCommandManagerNextReceived;
        _mediaPlayer.CommandManager.PreviousReceived += OnCommandManagerPreviousReceived;

        _mediaPlayer.CommandManager.PlayBehavior.EnablingRule = MediaCommandEnablingRule.Always;
        _mediaPlayer.CommandManager.PauseBehavior.EnablingRule = MediaCommandEnablingRule.Always;
        _mediaPlayer.CommandManager.NextBehavior.EnablingRule = MediaCommandEnablingRule.Always;
        _mediaPlayer.CommandManager.PreviousBehavior.EnablingRule = MediaCommandEnablingRule.Always;

        _mediaPlayer.PlaybackSession.PlaybackStateChanged += OnPlaybackStateChanged;
        _mediaPlayer.PlaybackSession.NaturalDurationChanged += OnNaturalDurationChanged;
        _mediaPlayer.MediaEnded += OnMediaEnded;
        _mediaPlayer.MediaFailed += (s, e) =>
        {
            System.Diagnostics.Debug.WriteLine($"[AudioPlayer] Media failed: {e.Error} - {e.ErrorMessage}");
        };

        _smtc = _mediaPlayer.SystemMediaTransportControls;
        _smtc.IsEnabled = true;
        _smtc.IsPlayEnabled = true;
        _smtc.IsPauseEnabled = true;
        _smtc.IsNextEnabled = true;
        _smtc.IsPreviousEnabled = true;
        _smtc.IsStopEnabled = true;
        _smtc.ButtonPressed += OnSmtcButtonPressed;
        _smtc.PlaybackPositionChangeRequested += OnSmtcPlaybackPositionChangeRequested;

        _positionTimer = new System.Timers.Timer(250);
        _positionTimer.AutoReset = false;
        _positionTimer.Elapsed += (_, _) =>
        {
            try
            {
                if (_isPlaying && !_isDisposed)
                {
                    var pos = Position;
                    PositionChanged?.Invoke(this, pos);
                    CheckPreloadNextTrack(pos);
                    CheckPreloadNextNode(pos);
                    CheckCrossfade(pos);

                    var dur = Duration;
                    _statisticsService?.RecordProgress(_currentTrack?.Id ?? string.Empty, pos, dur, _isPlaying);
                    if (dur > TimeSpan.Zero && (_currentTrack == null || _currentTrack.DurationMs <= 0))
                    {
                        if (_currentTrack != null)
                        {
                            _currentTrack.DurationMs = (long)dur.TotalMilliseconds;
                        }
                        DurationChanged?.Invoke(this, dur);
                    }

                    // Auto-advance watchdog: if track reached its end, or position is stalled near end of audio stream
                    int gen = _trackGeneration;
                    if (dur > TimeSpan.FromSeconds(3) && !_isCrossfading)
                    {
                        if (pos >= dur - TimeSpan.FromMilliseconds(500))
                        {
                            LogDebug($"[Watchdog] Track reached end (pos={pos.TotalSeconds:F2}s, dur={dur.TotalSeconds:F2}s). Advancing track.");
                            _stalledAtEndTicks = 0;
                            if (gen == _trackGeneration)
                            {
                                if (_repeatMode == RepeatMode.One)
                                {
                                    Seek(TimeSpan.Zero);
                                    Play();
                                }
                                else
                                {
                                    _ = NextAsync();
                                }
                            }
                        }
                        else if (pos >= dur - TimeSpan.FromSeconds(5.0) && pos > TimeSpan.Zero && pos == _lastObservedPos)
                        {
                            _stalledAtEndTicks++;
                            if (_stalledAtEndTicks >= 3) // 3 ticks without movement near end
                            {
                                LogDebug($"[Watchdog] Audio stream ended early (pos={pos.TotalSeconds:F2}s, dur={dur.TotalSeconds:F2}s). Advancing track.");
                                _stalledAtEndTicks = 0;
                                if (gen == _trackGeneration)
                                {
                                    if (_repeatMode == RepeatMode.One)
                                    {
                                        Seek(TimeSpan.Zero);
                                        Play();
                                    }
                                    else
                                    {
                                        _ = NextAsync();
                                    }
                                }
                            }
                        }
                        else
                        {
                            _stalledAtEndTicks = 0;
                        }
                    }
                    else
                    {
                        _stalledAtEndTicks = 0;
                    }
                    _lastObservedPos = pos;

                    if ((DateTime.UtcNow - _lastTimelineUpdateTime).TotalSeconds >= 1.5)
                    {
                        _lastTimelineUpdateTime = DateTime.UtcNow;
                        UpdateSmtcTimeline(pos, dur);
                    }

                    if ((DateTime.UtcNow - _lastPeriodicSaveTime).TotalSeconds >= 3.0)
                    {
                        _lastPeriodicSaveTime = DateTime.UtcNow;
                        RequestSaveState();
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AudioPlayer] Timer error: {ex.Message}");
            }
            finally
            {
                if (_isPlaying && !_isDisposed) try { _positionTimer.Start(); } catch { }
            }
        };

        _equalizerService.EqualizerChanged += (_, _) => ApplyEqualizerGains();
        RestoreSavedState();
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
                _queue.Clear();
                _queue.AddRange(saved.Queue);

                if (saved.PlayOrder != null && saved.PlayOrder.Count == saved.Queue.Count)
                {
                    _playOrder = new List<int>(saved.PlayOrder);
                }
                else
                {
                    RebuildPlayOrder();
                }

                _orderIndex = Math.Clamp(saved.OrderIndex, 0, _playOrder.Count - 1);
            }

            if (saved.CurrentTrack != null)
            {
                _currentTrack = saved.CurrentTrack;
                _restoredPosition = TimeSpan.FromSeconds(Math.Max(0, saved.PositionSeconds));
                UpdateSmtcMetadata(_currentTrack);
                _smtc.PlaybackStatus = MediaPlaybackStatus.Paused;
                UpdateSmtcTimeline(_restoredPosition, _currentTrack.Duration);

                ExecuteOnDispatcher(() =>
                {
                    CurrentTrackChanged?.Invoke(this, _currentTrack);
                    QueueChanged?.Invoke(this, EventArgs.Empty);
                    PositionChanged?.Invoke(this, _restoredPosition);
                    DurationChanged?.Invoke(this, _currentTrack.Duration);
                });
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
                List<Track> queueSnapshot;
                List<int> playOrderSnapshot;
                int orderIndexSnapshot;
                Track? currentTrackSnapshot;

                lock (_queueLock)
                {
                    if (_currentTrack == null && _queue.Count == 0)
                    {
                        _playbackStateStorage.ClearPlaybackState();
                        return;
                    }

                    queueSnapshot = new List<Track>(_queue);
                    playOrderSnapshot = new List<int>(_playOrder);
                    orderIndexSnapshot = _orderIndex;
                    currentTrackSnapshot = _currentTrack;
                }

                var state = new PlaybackSessionState
                {
                    Volume = _volume,
                    IsMuted = _isMuted,
                    RepeatMode = _repeatMode,
                    IsShuffle = _isShuffle,
                    PlaybackMode = _currentPlaybackMode,
                    OrderIndex = orderIndexSnapshot,
                    PositionSeconds = Position.TotalSeconds,
                    CurrentTrack = currentTrackSnapshot,
                    Queue = queueSnapshot,
                    PlayOrder = playOrderSnapshot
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

    private async Task InitializeAudioGraphAsync()
    {
        try
        {
            var settings = new AudioGraphSettings(AudioRenderCategory.Media);
            var result = await AudioGraph.CreateAsync(settings);
            if (result.Status == AudioGraphCreationStatus.Success)
            {
                _audioGraph = result.Graph;
                var outputResult = await _audioGraph.CreateDeviceOutputNodeAsync();
                if (outputResult.Status == AudioDeviceNodeCreationStatus.Success)
                {
                    _deviceOutput = outputResult.DeviceOutputNode;

                    _eq1 = new EqualizerEffectDefinition(_audioGraph);
                    _eq2 = new EqualizerEffectDefinition(_audioGraph);
                    _eq3 = new EqualizerEffectDefinition(_audioGraph);

                    SetupEqualizerFrequencies();
                    ApplyEqualizerGains();

                    try
                    {
                        _limiter = new LimiterEffectDefinition(_audioGraph);
                        _deviceOutput.EffectDefinitions.Add(_limiter);
                    }
                    catch (Exception ex)
                    {
                        LogDebug($"[Normalization] Limiter init warning: {ex.Message}");
                    }
                    _deviceOutput.OutgoingGain = _isMuted ? 0.0 : (_volume / 100.0);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AudioGraph Init Warning] {ex.Message}");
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

            // Ensure equalizer effects are attached BEFORE limiter so limiter remains last in chain
            int insertIndex = (_limiter != null && _deviceOutput.EffectDefinitions.Contains(_limiter))
                ? _deviceOutput.EffectDefinitions.IndexOf(_limiter)
                : _deviceOutput.EffectDefinitions.Count;

            if (!_deviceOutput.EffectDefinitions.Contains(_eq1))
            {
                _deviceOutput.EffectDefinitions.Insert(insertIndex++, _eq1);
            }
            if (!_deviceOutput.EffectDefinitions.Contains(_eq2))
            {
                _deviceOutput.EffectDefinitions.Insert(insertIndex++, _eq2);
            }
            if (!_deviceOutput.EffectDefinitions.Contains(_eq3))
            {
                _deviceOutput.EffectDefinitions.Insert(insertIndex, _eq3);
            }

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

        bool queueChanged = false;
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
                    queueChanged = true;
                }

                int trackIndex = _queue.FindIndex(t => Track.IsSameTrackId(t.Id, track.Id));
                if (trackIndex >= 0)
                {
                    if (_isShuffle)
                    {
                        _playOrder.Remove(trackIndex);
                        _playOrder.Insert(0, trackIndex);
                        _orderIndex = 0;
                    }
                    else
                    {
                        _orderIndex = _playOrder.IndexOf(trackIndex);
                    }
                }
                else
                {
                    _queue.Insert(0, track);
                    RebuildPlayOrder();
                    _orderIndex = 0;
                    queueChanged = true;
                }
            }
            else
            {
                int existing = _queue.FindIndex(t => Track.IsSameTrackId(t.Id, track.Id));
                if (existing >= 0)
                {
                    if (_isShuffle)
                    {
                        _playOrder.Remove(existing);
                        _playOrder.Insert(0, existing);
                        _orderIndex = 0;
                    }
                    else
                    {
                        _orderIndex = _playOrder.IndexOf(existing);
                    }
                }
                else
                {
                    _queue.Add(track);
                    RebuildPlayOrder();
                    _orderIndex = _playOrder.IndexOf(_queue.Count - 1);
                    queueChanged = true;
                }
            }
        }

        if (queueChanged)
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

        Track trackToPlay;
        bool queueChanged = false;

        lock (_queueLock)
        {
            bool isSame = IsSameQueue(_queue, tracks);
            if (!isSame)
            {
                _queue.Clear();
                _queue.AddRange(tracks);
                RebuildPlayOrder();
                queueChanged = true;
            }

            int targetIndex;
            if (_isShuffle && startIndex == 0)
            {
                // Shuffling from beginning of the list: play the first track in shuffle order
                _orderIndex = 0;
                targetIndex = (_playOrder.Count > 0) ? _playOrder[0] : 0;
                if (targetIndex >= 0 && targetIndex < _queue.Count && !_queue[targetIndex].Available)
                {
                    int firstAvail = _playOrder.FindIndex(idx => idx >= 0 && idx < _queue.Count && _queue[idx].Available);
                    if (firstAvail >= 0)
                    {
                        _orderIndex = firstAvail;
                        targetIndex = _playOrder[firstAvail];
                    }
                }
            }
            else
            {
                targetIndex = Math.Clamp(startIndex, 0, _queue.Count - 1);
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
                        return;
                    }
                }

                if (_isShuffle)
                {
                    _playOrder.Remove(targetIndex);
                    _playOrder.Insert(0, targetIndex);
                    _orderIndex = 0;
                }
                else
                {
                    _orderIndex = _playOrder.IndexOf(targetIndex);
                }
            }

            trackToPlay = _queue[targetIndex];
        }

        if (queueChanged)
        {
            QueueChanged?.Invoke(this, EventArgs.Empty);
        }

        await LoadAndPlayTrackAsync(trackToPlay).ConfigureAwait(false);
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
        if (track == null) return;

        lock (_queueLock)
        {
            if (_queue.Count == 0 || _orderIndex < 0)
            {
                _ = PlayTrackAsync(track);
                return;
            }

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
        }

        QueueChanged?.Invoke(this, EventArgs.Empty);
        RequestSaveState();
    }

    public void ReplaceUpcomingQueue(IEnumerable<Track> newUpcomingTracks)
    {
        var list = newUpcomingTracks.ToList();

        lock (_queueLock)
        {
            if (_currentTrack == null)
            {
                if (list.Count > 0)
                {
                    _ = PlayQueueAsync(list, 0);
                }
                return;
            }

            _queue.Clear();
            _queue.Add(_currentTrack);
            _queue.AddRange(list);

            _playOrder = Enumerable.Range(0, _queue.Count).ToList();
            _orderIndex = 0;
            _preloadedTrack = null;
        }

        QueueChanged?.Invoke(this, EventArgs.Empty);
        RequestSaveState();
    }

    public void RemoveFromQueue(Track track)
    {
        if (track == null) return;

        bool removed = false;
        lock (_queueLock)
        {
            if (_queue.Count == 0 || _orderIndex < 0) return;

            int targetOrderIndex = -1;
            int targetQueueIndex = -1;

            for (int i = _orderIndex + 1; i < _playOrder.Count; i++)
            {
                int qIdx = _playOrder[i];
                if (qIdx >= 0 && qIdx < _queue.Count && Track.IsSameTrackId(_queue[qIdx].Id, track.Id))
                {
                    targetOrderIndex = i;
                    targetQueueIndex = qIdx;
                    break;
                }
            }

            if (targetOrderIndex >= 0 && targetQueueIndex >= 0)
            {
                _playOrder.RemoveAt(targetOrderIndex);
                _queue.RemoveAt(targetQueueIndex);

                for (int k = 0; k < _playOrder.Count; k++)
                {
                    if (_playOrder[k] > targetQueueIndex)
                    {
                        _playOrder[k]--;
                    }
                }

                if (_orderIndex >= _playOrder.Count)
                {
                    _orderIndex = Math.Max(0, _playOrder.Count - 1);
                }

                if (_preloadedTrack.HasValue && Track.IsSameTrackId(_preloadedTrack.Value.TrackId, track.Id))
                {
                    _preloadedTrack = null;
                }

                removed = true;
            }
        }

        if (removed)
        {
            TriggerUpcomingTracksPreload();
            RequestSaveState();
            QueueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void ReorderUpcomingQueue(int oldIndex, int newIndex)
    {
        bool changed = false;
        lock (_queueLock)
        {
            if (_orderIndex >= 0 && _orderIndex < _playOrder.Count)
            {
                int upcomingStart = _orderIndex + 1;
                int from = upcomingStart + oldIndex;
                int to = upcomingStart + newIndex;

                if (from >= upcomingStart && from < _playOrder.Count &&
                    to >= upcomingStart && to < _playOrder.Count && from != to)
                {
                    int moved = _playOrder[from];
                    _playOrder.RemoveAt(from);
                    _playOrder.Insert(to, moved);
                    changed = true;
                }
            }
        }

        if (changed)
        {
            TriggerUpcomingTracksPreload();
            RequestSaveState();
            QueueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task PlayPlayedTrackAsync(Track track)
    {
        if (track == null || _orderIndex <= 0 || _playOrder.Count == 0) return;

        int targetOrderIndex = -1;
        for (int i = _orderIndex - 1; i >= 0; i--)
        {
            int qIdx = _playOrder[i];
            if (qIdx >= 0 && qIdx < _queue.Count && Track.IsSameTrackId(_queue[qIdx].Id, track.Id))
            {
                targetOrderIndex = i;
                break;
            }
        }

        if (targetOrderIndex >= 0)
        {
            _orderIndex = targetOrderIndex;
            var trackToPlay = _queue[_playOrder[_orderIndex]];
            await LoadAndPlayTrackAsync(trackToPlay).ConfigureAwait(false);
            QueueChanged?.Invoke(this, EventArgs.Empty);
        }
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
            UpdateSmtcTimeline(Position, Duration);
            IsPlayingChanged?.Invoke(this, true);
            _positionTimer.Start();
            return;
        }

        if (_currentInputNode == null && _mediaPlayer.Source == null && _currentTrack != null)
        {
            _ = LoadAndPlayTrackAsync(_currentTrack, _restoredPosition);
            return;
        }

        if (_currentTrack == null && _queue.Count > 0)
        {
            lock (_queueLock)
            {
                int trackIdx = (_orderIndex >= 0 && _orderIndex < _playOrder.Count)
                    ? _playOrder[_orderIndex]
                    : 0;
                if (trackIdx >= 0 && trackIdx < _queue.Count)
                {
                    _ = LoadAndPlayTrackAsync(_queue[trackIdx]);
                    return;
                }
            }
        }

        _mediaPlayer.Play();
        _isPlaying = true;
        _smtc.PlaybackStatus = MediaPlaybackStatus.Playing;
        UpdateSmtcTimeline(Position, Duration);
        IsPlayingChanged?.Invoke(this, true);
        _positionTimer.Start();
    }

    public void Pause()
    {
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
        _isPlaying = false;
        _smtc.PlaybackStatus = MediaPlaybackStatus.Paused;
        UpdateSmtcTimeline(Position, Duration);
        IsPlayingChanged?.Invoke(this, false);
        _positionTimer.Stop();
        RequestSaveState();
    }

    public void TogglePlayPause()
    {
        if (!CheckPlayPauseDebounce()) return;

        if (_isPlaying)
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
        CancelActiveCrossfade();
        DisposePreloadedNode();
        lock (_saveLock)
        {
            try
            {
                _positionTimer.Stop();

                if (_currentInputNode != null)
                {
                    _currentInputNode.Stop();
                    if (_deviceOutput != null)
                    {
                        try { _currentInputNode.RemoveOutgoingConnection(_deviceOutput); } catch { }
                    }
                    _currentInputNode.MediaSourceCompleted -= OnInputNodeMediaCompleted;
                    _currentInputNode.Dispose();
                    _currentInputNode = null;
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
                _isPlaying = false;
                _queue.Clear();
                _playOrder.Clear();
                _orderIndex = -1;
                _restoredPosition = TimeSpan.Zero;

                try
                {
                    _smtc.PlaybackStatus = MediaPlaybackStatus.Stopped;
                    _smtc.DisplayUpdater.ClearAll();
                    _smtc.DisplayUpdater.Update();
                }
                catch { }

                _playbackStateStorage.ClearPlaybackState();

                CurrentTrackChanged?.Invoke(this, null);
                CurrentQualityChanged?.Invoke(this, null);
                IsPlayingChanged?.Invoke(this, false);
                PositionChanged?.Invoke(this, TimeSpan.Zero);
                DurationChanged?.Invoke(this, TimeSpan.Zero);
                QueueChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AudioPlayerService] StopAndClear error: {ex.Message}");
            }
        }
    }

    public Task NextAsync() => NextInternalAsync(isNaturalEnd: false);

    private async Task NextInternalAsync(bool isNaturalEnd)
    {
        LogDebug("NextAsync entered");
        if (!isNaturalEnd && !CheckNavDebounce()) return;
        if (!await _advanceLock.WaitAsync(0)) { LogDebug("NextAsync blocked by _advanceLock"); return; }
        try
        {
            var endedTrack = _currentTrack;
            double playedSeconds = isNaturalEnd
                ? (Duration.TotalSeconds > 0 ? Duration.TotalSeconds : Position.TotalSeconds)
                : Position.TotalSeconds;

            await NextCoreAsync(endedTrack, playedSeconds, isNaturalEnd).ConfigureAwait(false);
        }
        finally
        {
            _advanceLock.Release();
        }
    }

    private async Task NextCoreAsync(Track? endedTrack = null, double playedSeconds = 0, bool isNaturalEnd = false)
    {
        LogDebug("NextAsync passed debounce -> advancing track");

        CancelActiveCrossfade();

        Track? trackToPlay = null;
        bool shouldAutoplayWave = false;
        lock (_queueLock)
        {
            if (_queue.Count == 0 || _playOrder.Count == 0)
            {
                return;
            }

            if (endedTrack != null)
            {
                TrackEnded?.Invoke(this, (endedTrack, Math.Max(0, playedSeconds), !isNaturalEnd));
            }

            int nextOrderIndex = _orderIndex + 1;
            if (nextOrderIndex >= _playOrder.Count)
            {
                if (_repeatMode == RepeatMode.All && CurrentPlaybackMode != PlaybackMode.Wave)
                {
                    nextOrderIndex = 0;
                }
                else
                {
                    shouldAutoplayWave = _settingsService.AutoplayWaveOnAlbumEnd;
                    if (!shouldAutoplayWave)
                    {
                        Pause();
                        Seek(TimeSpan.Zero);
                        return;
                    }
                }
            }

            if (!shouldAutoplayWave)
            {
                _orderIndex = nextOrderIndex;
                int trackIndex = _playOrder[_orderIndex];
                trackToPlay = _queue[trackIndex];
            }
        }

        if (shouldAutoplayWave)
        {
            if (await TryStartAlbumWaveOnQueueEndAsync().ConfigureAwait(false))
            {
                return;
            }

            Pause();
            Seek(TimeSpan.Zero);
            return;
        }

        if (trackToPlay != null)
        {
            await LoadAndPlayTrackAsync(trackToPlay).ConfigureAwait(false);
        }
    }

    private async Task<bool> TryStartAlbumWaveOnQueueEndAsync()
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
                var existingIds = new HashSet<string>(_queue.Select(t => t.Id), StringComparer.OrdinalIgnoreCase);
                var waveTracks = stationResult.Sequence
                    .Where(i => i.Track != null
                        && i.Track.Available
                        && !existingIds.Contains(i.Track.Id)
                        && !_yandexMusicService.IsTrackDisliked(i.Track.Id))
                    .Select(i => i.Track!)
                    .ToList();

                if (waveTracks.Count > 0)
                {
                    CurrentPlaybackMode = PlaybackMode.Wave;
                    AppendToQueue(waveTracks);

                    int newOrderIndex = _orderIndex + 1;
                    if (newOrderIndex < _playOrder.Count)
                    {
                        _orderIndex = newOrderIndex;
                        int trackIdx = _playOrder[_orderIndex];
                        var nextTrack = _queue[trackIdx];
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
        LogDebug($"PreviousAsync entered. Position={Position.TotalSeconds:F2}s");
        if (!CheckNavDebounce()) return;
        if (!await _advanceLock.WaitAsync(0)) { LogDebug("PreviousAsync blocked by _advanceLock"); return; }
        try
        {
        LogDebug("PreviousAsync passed debounce");

        CancelActiveCrossfade();

        // If played more than 3 seconds, restart current track
        if (Position.TotalSeconds > 3.0)
        {
            Seek(TimeSpan.Zero);
            Play();
            return;
        }

        Track? trackToPlay = null;
        lock (_queueLock)
        {
            if (_queue.Count == 0 || _playOrder.Count == 0)
            {
                return;
            }

            int prevOrderIndex = _orderIndex - 1;
            if (prevOrderIndex < 0)
            {
                if (_repeatMode == RepeatMode.All)
                {
                    prevOrderIndex = _playOrder.Count - 1;
                }
                else
                {
                    Seek(TimeSpan.Zero);
                    Play();
                    return;
                }
            }

            _orderIndex = prevOrderIndex;
            int trackIndex = _playOrder[_orderIndex];
            trackToPlay = _queue[trackIndex];
        }

        if (trackToPlay != null)
        {
            await LoadAndPlayTrackAsync(trackToPlay).ConfigureAwait(false);
        }
        }
        finally
        {
            _advanceLock.Release();
        }
    }

    public void Seek(TimeSpan position)
    {
        CancelActiveCrossfade();
        DisposePreloadedNode();
        _lastObservedPos = position;
        _stalledAtEndTicks = 0;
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
        if (_currentTrack == null)
        {
            return;
        }

        var currentPos = Position;
        var wasPlaying = _isPlaying;

        var (streamUrl, quality) = await ResolveTrackStreamAsync(_currentTrack.Id, forceRefresh: true).ConfigureAwait(false);
        _currentQuality = quality;
        CurrentQualityChanged?.Invoke(this, quality);

        if (!string.IsNullOrWhiteSpace(streamUrl))
        {
            var source = MediaSource.CreateFromUri(new Uri(streamUrl));

            if (_audioGraph != null && _deviceOutput != null)
            {
                try
                {
                    var inputResult = await _audioGraph.CreateMediaSourceAudioInputNodeAsync(source);
                    if (inputResult.Status == MediaSourceAudioInputNodeCreationStatus.Success)
                    {
                        if (_currentInputNode != null)
                        {
                            _currentInputNode.Stop();
                            _currentInputNode.RemoveOutgoingConnection(_deviceOutput);
                            _currentInputNode.MediaSourceCompleted -= OnInputNodeMediaCompleted;
                            _currentInputNode.Dispose();
                        }

                        _currentInputNode = inputResult.Node;
                        double normGain = _settingsService.LoudnessNormalizationEnabled
                            ? (_currentTrack?.CalculateNormalizationGain(_settingsService.LoudnessTargetLufs) ?? 1.0)
                            : 1.0;
                        _currentInputNode.OutgoingGain = normGain;
                        _currentInputNode.AddOutgoingConnection(_deviceOutput);
                        _currentInputNode.MediaSourceCompleted += OnInputNodeMediaCompleted;
                        _currentInputNode.Seek(currentPos);
                        if (wasPlaying)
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

            _mediaPlayer.Source = source;
            Seek(currentPos);
            if (wasPlaying)
            {
                _mediaPlayer.Play();
                _isPlaying = true;
                _smtc.PlaybackStatus = MediaPlaybackStatus.Playing;
                UpdateSmtcTimeline(currentPos, Duration);
                IsPlayingChanged?.Invoke(this, true);
                _positionTimer.Start();
            }
        }
    }

    private void TriggerUpcomingTracksPreload()
    {
        if (!IsPreloadingEnabled)
        {
            return;
        }

        _preloadCts?.Cancel();
        _preloadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _preloadCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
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
        }, token);
    }

    private async Task PreloadUpcomingTracksInternalAsync(CancellationToken token)
    {
        if (_queue.Count == 0 || _playOrder.Count == 0) return;

        // 1. Resolve upcoming track 1 (orderIndex + 1)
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

        var nextTrack = _queue[nextTrackIndex];
        if (token.IsCancellationRequested) return;

        // Prefetch lyrics in background
        _ = _yandexMusicService.GetTrackLyricsAsync(
            nextTrack.Id,
            nextTrack.FullTitle,
            nextTrack.ArtistNames,
            nextTrack.Duration.TotalSeconds,
            nextTrack.HasLyricsOnYandex,
            token);

        // Check if nextTrack is in cache or resolve and enqueue
        string? cachedPath = null;
        StreamAudioQuality? cachedQuality = null;
        bool isNextCached = _audioCacheService != null && _audioCacheService.TryGetCachedTrack(nextTrack.Id, out cachedPath, out cachedQuality, preferredQuality: _settingsService.PreferredQuality);
        if (isNextCached && !string.IsNullOrEmpty(cachedPath))
        {
            _preloadedTrack = (nextTrack.Id, cachedPath, cachedQuality);
        }
        else
        {
            var (url, quality) = await ResolveTrackStreamAsync(nextTrack.Id).ConfigureAwait(false);
            if (token.IsCancellationRequested) return;

            if (!string.IsNullOrEmpty(url))
            {
                _preloadedTrack = (nextTrack.Id, url, quality);
            }
        }

        if (token.IsCancellationRequested) return;

        // 2. Resolve upcoming track 2 (orderIndex + 2) to pre-cache as well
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
                var nextNextTrack = _queue[nextNextTrackIndex];
                if (_audioCacheService != null && !_audioCacheService.IsTrackCached(nextNextTrack.Id))
                {
                    _ = ResolveTrackStreamAsync(nextNextTrack.Id);
                }
            }
        }
    }

    private void CheckPreloadNextTrack(TimeSpan pos)
    {
        if (!IsPreloadingEnabled)
        {
            return;
        }

        var duration = Duration;
        if (duration.TotalSeconds < 10)
        {
            return;
        }

        // At 80% mark, verify preload is fresh and lyrics are loaded
        if (pos.TotalSeconds >= duration.TotalSeconds * 0.80)
        {
            if (_preloadedTrack == null)
            {
                TriggerUpcomingTracksPreload();
            }
        }
    }

    private void DisposePreloadedNode()
    {
        lock (_preloadNodeLock)
        {
            _preloadNodeCts?.Cancel();
            _preloadNodeCts?.Dispose();
            _preloadNodeCts = null;

            if (_preloadedAudioNode != null)
            {
                try
                {
                    if (_deviceOutput != null)
                    {
                        try { _preloadedAudioNode.Node.RemoveOutgoingConnection(_deviceOutput); } catch { }
                    }
                    _preloadedAudioNode.Node.MediaSourceCompleted -= OnInputNodeMediaCompleted;
                    _preloadedAudioNode.Dispose();
                }
                catch { }
                _preloadedAudioNode = null;
            }
        }
    }

    private void CheckPreloadNextNode(TimeSpan pos)
    {
        if (_queue.Count == 0 || _playOrder.Count == 0 || _audioGraph == null || _deviceOutput == null) return;
        if (!_isPlaying || _isDisposed || _repeatMode == RepeatMode.One) return;

        var dur = Duration;
        if (dur.TotalSeconds <= 12.0) return;

        var remaining = dur - pos;
        // Start pre-buffering next audio input node when 20 seconds remain (or 30% of track if track is shorter than 30s)
        double triggerSeconds = Math.Min(20.0, dur.TotalSeconds * 0.3);
        if (remaining.TotalSeconds <= triggerSeconds && remaining.TotalSeconds > 2.0 && pos.TotalSeconds > 3.0)
        {
            int gen = _trackGeneration;
            lock (_preloadNodeLock)
            {
                if (_preloadedAudioNode != null && _preloadedAudioNode.TrackGeneration == gen)
                {
                    return; // Already pre-buffered for current track generation
                }
                if (_preloadNodeCts != null)
                {
                    return; // Pre-buffering already in progress
                }
            }

            _ = PreloadNextAudioNodeAsync(gen);
        }
    }

    private async Task PreloadNextAudioNodeAsync(int gen)
    {
        CancellationTokenSource cts;
        lock (_preloadNodeLock)
        {
            _preloadNodeCts?.Cancel();
            _preloadNodeCts?.Dispose();
            _preloadNodeCts = new CancellationTokenSource();
            cts = _preloadNodeCts;
        }
        var token = cts.Token;

        try
        {
            if (_queue.Count == 0 || _playOrder.Count == 0 || _audioGraph == null || _deviceOutput == null) return;
            if (gen != _trackGeneration || token.IsCancellationRequested) return;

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

            var nextTrack = _queue[nextTrackIndex];
            if (nextTrack == null || !nextTrack.Available) return;
            if (gen != _trackGeneration || token.IsCancellationRequested) return;

            string? streamUrl = null;
            StreamAudioQuality? quality = null;

            if (_preloadedTrack.HasValue && Track.IsSameTrackId(_preloadedTrack.Value.TrackId, nextTrack.Id))
            {
                streamUrl = _preloadedTrack.Value.StreamUrl;
                quality = _preloadedTrack.Value.Quality;
            }
            else if (_audioCacheService != null && _audioCacheService.TryGetCachedTrack(nextTrack.Id, out var cachedPath, out var cachedQuality, preferredQuality: _settingsService.PreferredQuality))
            {
                streamUrl = cachedPath;
                quality = cachedQuality;
            }
            else
            {
                (streamUrl, quality) = await ResolveTrackStreamAsync(nextTrack.Id).ConfigureAwait(false);
            }

            if (gen != _trackGeneration || token.IsCancellationRequested || string.IsNullOrWhiteSpace(streamUrl))
            {
                return;
            }

            if (_audioGraph == null || _deviceOutput == null) return;

            MediaSource nextSource;
            if (streamUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                streamUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                nextSource = MediaSource.CreateFromUri(new Uri(streamUrl));
            }
            else
            {
                var storageFile = await Windows.Storage.StorageFile.GetFileFromPathAsync(streamUrl);
                if (gen != _trackGeneration || token.IsCancellationRequested) return;
                nextSource = MediaSource.CreateFromStorageFile(storageFile);
            }

            var inputResult = await _audioGraph.CreateMediaSourceAudioInputNodeAsync(nextSource);
            if (gen != _trackGeneration || token.IsCancellationRequested)
            {
                try { inputResult.Node?.Dispose(); } catch { }
                try { nextSource.Dispose(); } catch { }
                return;
            }

            if (inputResult.Status != MediaSourceAudioInputNodeCreationStatus.Success || inputResult.Node == null)
            {
                try { nextSource.Dispose(); } catch { }
                return;
            }

            var preloaded = new PreloadedAudioNode(nextTrack.Id, nextTrack, streamUrl, inputResult.Node, nextSource, quality, gen);
            lock (_preloadNodeLock)
            {
                if (gen != _trackGeneration || token.IsCancellationRequested)
                {
                    preloaded.Dispose();
                    return;
                }

                _preloadedAudioNode?.Dispose();
                _preloadedAudioNode = preloaded;
                LogDebug($"[PreloadNode] Successfully pre-created warm audio node for '{nextTrack.FullTitle}' (Id={nextTrack.Id})");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LogDebug($"[PreloadNode] Error pre-buffering next track: {ex.Message}");
        }
        finally
        {
            lock (_preloadNodeLock)
            {
                if (_preloadNodeCts == cts)
                {
                    _preloadNodeCts = null;
                }
            }
        }
    }

    private void CancelActiveCrossfade()
    {
        _crossfadeCts?.Cancel();
        _crossfadeCts?.Dispose();
        _crossfadeCts = null;
        _isCrossfading = false;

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

        if (_currentInputNode != null)
        {
            try
            {
                double normGain = _settingsService.LoudnessNormalizationEnabled ? (_currentTrack?.CalculateNormalizationGain(_settingsService.LoudnessTargetLufs) ?? 1.0) : 1.0;
                _currentInputNode.OutgoingGain = normGain;
            }
            catch { }
        }
    }

    private void CheckCrossfade(TimeSpan pos)
    {
        if (!_settingsService.CrossfadeEnabled) return;
        if (_isCrossfading) return;
        if (!_isPlaying) return;
        if (_currentInputNode == null || _audioGraph == null || _deviceOutput == null) return;
        if (_repeatMode == RepeatMode.One) return;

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
            _ = TryStartCrossfadeAsync((int)Math.Round(crossfadeSec));
        }
    }

    private async Task TryStartCrossfadeAsync(int crossfadeSeconds)
    {
        if (_isCrossfading) return;
        _isCrossfading = true;
        int crossfadeGen = _trackGeneration;
        LogDebug($"[Crossfade] Initiating {crossfadeSeconds}s crossfade");

        try
        {
            if (_queue.Count == 0 || _playOrder.Count == 0)
            {
                _isCrossfading = false;
                return;
            }

            int nextOrderIndex = _orderIndex + 1;
            if (nextOrderIndex >= _playOrder.Count)
            {
                if (_repeatMode == RepeatMode.All)
                {
                    nextOrderIndex = 0;
                }
                else
                {
                    _isCrossfading = false;
                    return;
                }
            }

            if (nextOrderIndex < 0 || nextOrderIndex >= _playOrder.Count)
            {
                _isCrossfading = false;
                return;
            }

            int nextTrackIndex = _playOrder[nextOrderIndex];
            if (nextTrackIndex < 0 || nextTrackIndex >= _queue.Count)
            {
                _isCrossfading = false;
                return;
            }

            var nextTrack = _queue[nextTrackIndex];
            if (nextTrack == null || !nextTrack.Available)
            {
                _isCrossfading = false;
                return;
            }

            PreloadedAudioNode? preloaded = null;
            lock (_preloadNodeLock)
            {
                if (_preloadedAudioNode != null && Track.IsSameTrackId(_preloadedAudioNode.TrackId, nextTrack.Id) && _preloadedAudioNode.TrackGeneration == crossfadeGen)
                {
                    preloaded = _preloadedAudioNode;
                    _preloadedAudioNode = null;
                }
            }

            MediaSourceAudioInputNode nextNode;
            StreamAudioQuality? quality = null;

            if (preloaded != null)
            {
                nextNode = preloaded.Node;
                quality = preloaded.Quality;
                LogDebug($"[Crossfade] Using warm pre-buffered audio node for '{nextTrack.FullTitle}' (0 ms network latency)");
            }
            else
            {
                string? streamUrl = null;

                if (_preloadedTrack.HasValue && Track.IsSameTrackId(_preloadedTrack.Value.TrackId, nextTrack.Id))
                {
                    streamUrl = _preloadedTrack.Value.StreamUrl;
                    quality = _preloadedTrack.Value.Quality;
                }
                else if (_audioCacheService != null && _audioCacheService.TryGetCachedTrack(nextTrack.Id, out var cachedPath, out var cachedQuality, preferredQuality: _settingsService.PreferredQuality))
                {
                    streamUrl = cachedPath;
                    quality = cachedQuality;
                }
                else
                {
                    (streamUrl, quality) = await ResolveTrackStreamAsync(nextTrack.Id).ConfigureAwait(false);
                }

                if (!_isCrossfading || crossfadeGen != _trackGeneration)
                {
                    _isCrossfading = false;
                    return;
                }

                if (string.IsNullOrWhiteSpace(streamUrl) || _audioGraph == null || _deviceOutput == null)
                {
                    _isCrossfading = false;
                    return;
                }

                MediaSource nextSource;
                if (streamUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    streamUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    nextSource = Windows.Media.Core.MediaSource.CreateFromUri(new Uri(streamUrl));
                }
                else
                {
                    var storageFile = await Windows.Storage.StorageFile.GetFileFromPathAsync(streamUrl);
                    if (!_isCrossfading || crossfadeGen != _trackGeneration)
                    {
                        _isCrossfading = false;
                        return;
                    }
                    nextSource = Windows.Media.Core.MediaSource.CreateFromStorageFile(storageFile);
                }

                var inputResult = await _audioGraph.CreateMediaSourceAudioInputNodeAsync(nextSource);
                if (!_isCrossfading || crossfadeGen != _trackGeneration)
                {
                    try { inputResult.Node?.Dispose(); } catch { }
                    _isCrossfading = false;
                    return;
                }
                if (inputResult.Status != Windows.Media.Audio.MediaSourceAudioInputNodeCreationStatus.Success || inputResult.Node == null)
                {
                    _isCrossfading = false;
                    return;
                }

                nextNode = inputResult.Node;
            }
            nextNode.OutgoingGain = 0.0;
            nextNode.AddOutgoingConnection(_deviceOutput);
            // Attach handler immediately so EOF is never missed even if crossfade fails later
            nextNode.MediaSourceCompleted += OnInputNodeMediaCompleted;
            nextNode.Start();

            _crossfadeCts?.Cancel();
            _crossfadeCts?.Dispose();
            _crossfadeCts = new CancellationTokenSource();
            var ct = _crossfadeCts.Token;

            var oldNode = _currentInputNode;
            if (oldNode != null)
            {
                oldNode.MediaSourceCompleted -= OnInputNodeMediaCompleted;
            }
            _fadingOutNode = oldNode;
            _currentInputNode = nextNode;

            var oldTrack = _currentTrack;
            double finishedPlayedSeconds = oldNode != null
                ? Math.Max(0, oldNode.Position.TotalSeconds)
                : Math.Max(0, Position.TotalSeconds);
            if (oldTrack != null)
            {
                TrackEnded?.Invoke(this, (oldTrack, finishedPlayedSeconds, false));
            }

            lock (_queueLock)
            {
                _orderIndex = nextOrderIndex;
            }
            Interlocked.Increment(ref _trackGeneration);
            int crossfadeReqId = Interlocked.Increment(ref _playRequestId);
            _currentTrack = nextTrack;
            _currentQuality = quality;
            CurrentTrackChanged?.Invoke(this, nextTrack);
            CurrentQualityChanged?.Invoke(this, quality);
            UpdateSmtcMetadata(nextTrack);
            _smtc.PlaybackStatus = MediaPlaybackStatus.Playing;
            RequestSaveState();

            TimeSpan effectiveNextDur = nextNode.Duration > TimeSpan.Zero
                ? nextNode.Duration
                : (nextTrack.Duration > TimeSpan.Zero ? nextTrack.Duration : TimeSpan.Zero);

            if (effectiveNextDur > TimeSpan.Zero)
            {
                DurationChanged?.Invoke(this, effectiveNextDur);
            }
            PositionChanged?.Invoke(this, TimeSpan.Zero);
            UpdateSmtcTimeline(TimeSpan.Zero, effectiveNextDur);

            bool normEnabled = _settingsService.LoudnessNormalizationEnabled || _settingsService.NormalizeVolume;
            double currentNormGain = normEnabled ? (oldTrack?.CalculateNormalizationGain(_settingsService.LoudnessTargetLufs) ?? 1.0) : 1.0;
            double nextNormGain = normEnabled ? nextTrack.CalculateNormalizationGain(_settingsService.LoudnessTargetLufs) : 1.0;

            int totalSteps = Math.Max(10, crossfadeSeconds * 20); // 20 updates per second (50ms)
            int stepDelayMs = (crossfadeSeconds * 1000) / totalSteps;
            if (nextTrack.R128 == null)
            {
                _ = FetchTrackR128Async(nextTrack, crossfadeReqId);
            }

            for (int step = 1; step <= totalSteps; step++)
            {
                if (ct.IsCancellationRequested) break;
                await Task.Delay(stepDelayMs, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) break;

                double t = (double)step / totalSteps;
                double gainOut = Math.Cos(t * Math.PI * 0.5);
                double gainIn = Math.Sin(t * Math.PI * 0.5);

                if (_fadingOutNode != null)
                {
                    _fadingOutNode.OutgoingGain = gainOut * currentNormGain;
                }
                if (_currentInputNode != null)
                {
                    _currentInputNode.OutgoingGain = gainIn * nextNormGain;
                }
            }

            if (_fadingOutNode != null)
            {
                try
                {
                    _fadingOutNode.Stop();
                    _fadingOutNode.RemoveOutgoingConnection(_deviceOutput);
                    _fadingOutNode.Dispose();
                }
                catch { }
                _fadingOutNode = null;
            }

            if (_currentInputNode != null)
            {
                _currentInputNode.OutgoingGain = nextNormGain;
                // Handler already attached at node creation; no duplicate needed
            }

            _isCrossfading = false;
            LogDebug($"[Crossfade] Completed crossfade to '{nextTrack.FullTitle}' (Id={nextTrack.Id})");
            TriggerUpcomingTracksPreload();
        }
        catch (OperationCanceledException)
        {
            // Expected when user pauses or skips
            LogDebug("[Crossfade] Cancelled (user skip or pause)");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Crossfade Error] {ex.Message}");
            LogDebug($"[Crossfade] Failed: {ex.Message}. Ensuring current node handler is attached.");
            // Ensure current input node still has completion handler so playback doesn't stall
            try
            {
                if (_currentInputNode != null)
                {
                    // Re-subscribe idempotently: remove first to avoid double-attach, then add
                    _currentInputNode.MediaSourceCompleted -= OnInputNodeMediaCompleted;
                    _currentInputNode.MediaSourceCompleted += OnInputNodeMediaCompleted;
                }
            }
            catch { }
            // If old node has already reached EOF, trigger immediate fallback advance
            try
            {
                if (_currentInputNode != null)
                {
                    var pos = _currentInputNode.Position;
                    var dur = _currentInputNode.Duration;
                    if (dur > TimeSpan.Zero && pos >= dur - TimeSpan.FromMilliseconds(500))
                    {
                        LogDebug("[Crossfade] Old node at EOF after failure, triggering auto-advance");
                        _ = NextAsync();
                    }
                }
            }
            catch { }
        }
        finally
        {
            _isCrossfading = false;
        }
    }

    private async Task<(string? Url, StreamAudioQuality? Quality)> ResolveTrackStreamAsync(string trackId, bool forceRefresh = false)
    {
        if (_fckCensorService != null && _fckCensorService.IsReplaced(trackId))
        {
            var replacementUrl = _fckCensorService.GetReplacementUrl(trackId);
            if (!string.IsNullOrEmpty(replacementUrl))
            {
                return (replacementUrl, new StreamAudioQuality { Codec = "MP3", BitrateInKbps = 320 });
            }
        }

        // Instant local playback from LRU Audio Disk Cache respecting preferred quality
        if (!forceRefresh && _audioCacheService != null && 
            _audioCacheService.TryGetCachedTrack(trackId, out var cachedPath, out var cachedQuality, preferredQuality: _settingsService.PreferredQuality))
        {
            return (cachedPath, cachedQuality);
        }

        var streamInfo = await _yandexMusicService.GetTrackStreamInfoAsync(trackId).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(streamInfo.Url))
        {
            // Do not enqueue duplicate background download when streaming via local FLAC proxy
            bool isLocalProxy = streamInfo.Url.StartsWith("http://127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                                streamInfo.Url.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase);

            if (!isLocalProxy)
            {
                _audioCacheService?.EnqueueDownload(trackId, streamInfo.Url, streamInfo.Quality);
            }
            return streamInfo;
        }

        // Graceful offline fallback: if network failed, check if we have any cached version
        if (_audioCacheService != null && _audioCacheService.TryGetCachedTrack(trackId, out var fallbackPath, out var fallbackQuality))
        {
            return (fallbackPath, fallbackQuality);
        }

        return streamInfo;
    }

    private async Task LoadAndPlayTrackAsync(Track track, TimeSpan? startPosition = null)
    {
        if (track == null) return;
        LogDebug($"LoadAndPlayTrackAsync: '{track.FullTitle}' (Id={track.Id})");
        CancelActiveCrossfade();
        Interlocked.Increment(ref _trackGeneration);
        _lastObservedPos = TimeSpan.Zero;
        _stalledAtEndTicks = 0;
        int requestId = Interlocked.Increment(ref _playRequestId);

        // Cancel previous background preloads
        _preloadCts?.Cancel();
        _preloadCts?.Dispose();
        _preloadCts = null;

        _currentTrack = track;
        CurrentTrackChanged?.Invoke(this, track);
        UpdateSmtcMetadata(track);
        RequestSaveState();

        if (_currentPlaybackMode == PlaybackMode.Wave)
        {
            _yandexMusicService.RecordPlayedWaveTrack(track);
        }

        if (_sloplessService != null && _settingsService.SloplessEnabled)
        {
            _ = HandleSloplessAiCheckAsync(track, requestId);
        }

        string? streamUrl = null;
        StreamAudioQuality? quality = null;
        MediaSourceAudioInputNode? preloadedNodeToUse = null;

        lock (_preloadNodeLock)
        {
            if (_preloadedAudioNode != null && Track.IsSameTrackId(_preloadedAudioNode.TrackId, track.Id))
            {
                preloadedNodeToUse = _preloadedAudioNode.Node;
                streamUrl = _preloadedAudioNode.StreamUrl;
                quality = _preloadedAudioNode.Quality;
                _preloadedAudioNode = null;
                LogDebug($"[AudioPlayer] Consuming preloaded warm audio node for '{track.FullTitle}' (0 ms startup delay)");
            }
            else
            {
                DisposePreloadedNode();
            }
        }

        if (preloadedNodeToUse == null)
        {
            // Prefer local disk cache if available (0 ms latency)
            if (_audioCacheService != null && _audioCacheService.TryGetCachedTrack(track.Id, out var cachedPath, out var cachedQuality, preferredQuality: _settingsService.PreferredQuality))
            {
                streamUrl = cachedPath;
                quality = cachedQuality;
                _preloadedTrack = null;
            }
            else if (_preloadedTrack.HasValue && Track.IsSameTrackId(_preloadedTrack.Value.TrackId, track.Id) && !string.IsNullOrEmpty(_preloadedTrack.Value.StreamUrl))
            {
                streamUrl = _preloadedTrack.Value.StreamUrl;
                quality = _preloadedTrack.Value.Quality;
                _preloadedTrack = null;
            }
        }

        // If track is cold (not in cache and not preloaded), stop old audio immediately and show immediate transition
        if (string.IsNullOrWhiteSpace(streamUrl))
        {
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
            PositionChanged?.Invoke(this, TimeSpan.Zero);

            (streamUrl, quality) = await ResolveTrackStreamAsync(track.Id).ConfigureAwait(false);
            if (requestId != _playRequestId)
            {
                return;
            }
        }

        _currentQuality = quality;
        CurrentQualityChanged?.Invoke(this, quality);

        if (string.IsNullOrWhiteSpace(streamUrl))
        {
            if (requestId == _playRequestId)
            {
                _consecutivePlaybackFailures++;
                if (_consecutivePlaybackFailures >= 3)
                {
                    _consecutivePlaybackFailures = 0;
                    _isPlaying = false;
                    _smtc.PlaybackStatus = MediaPlaybackStatus.Stopped;
                    IsPlayingChanged?.Invoke(this, false);
                    try
                    {
                        _mediaPlayer.Pause();
                    }
                    catch { }
                    PlaybackFailed?.Invoke(this, "RegionRestrictionOrNetworkError");
                    return;
                }

                await NextCoreAsync().ConfigureAwait(false);
            }
            return;
        }

        _consecutivePlaybackFailures = 0;

        if (track.R128 == null)
        {
            _ = FetchTrackR128Async(track, requestId);
        }

        MediaSource? source = null;
        if (preloadedNodeToUse == null)
        {
            if (streamUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                streamUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                source = MediaSource.CreateFromUri(new Uri(streamUrl));
            }
            else
            {
                var storageFile = await Windows.Storage.StorageFile.GetFileFromPathAsync(streamUrl);
                source = MediaSource.CreateFromStorageFile(storageFile);
            }

            source.OpenOperationCompleted += (s, args) =>
            {
                TimeSpan realDur = (s.Duration.HasValue && s.Duration.Value > TimeSpan.Zero)
                    ? s.Duration.Value
                    : (_currentTrack?.Duration ?? TimeSpan.Zero);

                if (realDur > TimeSpan.Zero)
                {
                    if (_currentTrack != null && _currentTrack.DurationMs <= 0)
                    {
                        _currentTrack.DurationMs = (long)realDur.TotalMilliseconds;
                    }
                    DurationChanged?.Invoke(this, realDur);
                }
            };
        }

        if (_audioGraph != null && _deviceOutput != null)
        {
            try
            {
                MediaSourceAudioInputNode? node = preloadedNodeToUse;
                if (node == null && source != null)
                {
                    var inputResult = await _audioGraph.CreateMediaSourceAudioInputNodeAsync(source);
                    if (requestId != _playRequestId)
                    {
                        inputResult.Node?.Dispose();
                        return;
                    }

                    if (inputResult.Status == MediaSourceAudioInputNodeCreationStatus.Success)
                    {
                        node = inputResult.Node;
                    }
                }

                if (node != null)
                {
                    if (requestId != _playRequestId)
                    {
                        node.Dispose();
                        return;
                    }

                    if (_currentInputNode != null)
                    {
                        _currentInputNode.Stop();
                        _currentInputNode.RemoveOutgoingConnection(_deviceOutput);
                        _currentInputNode.MediaSourceCompleted -= OnInputNodeMediaCompleted;
                        _currentInputNode.Dispose();
                    }

                    _currentInputNode = node;
                    double normGain = _settingsService.LoudnessNormalizationEnabled
                        ? (_currentTrack?.CalculateNormalizationGain(_settingsService.LoudnessTargetLufs) ?? 1.0)
                        : 1.0;
                    _currentInputNode.OutgoingGain = normGain;
                    _currentInputNode.AddOutgoingConnection(_deviceOutput);
                    _currentInputNode.MediaSourceCompleted += OnInputNodeMediaCompleted;

                    TimeSpan nodeDur = _currentInputNode.Duration > TimeSpan.Zero
                        ? _currentInputNode.Duration
                        : (_currentTrack?.Duration ?? TimeSpan.Zero);

                    if (nodeDur > TimeSpan.Zero)
                    {
                        if (_currentTrack != null && _currentTrack.DurationMs <= 0)
                        {
                            _currentTrack.DurationMs = (long)nodeDur.TotalMilliseconds;
                        }
                        DurationChanged?.Invoke(this, nodeDur);
                    }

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
                    _isPlaying = true;
                    _smtc.PlaybackStatus = MediaPlaybackStatus.Playing;
                    UpdateSmtcTimeline(startPosition ?? TimeSpan.Zero, nodeDur);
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
                System.Diagnostics.Debug.WriteLine($"[AudioGraph Playback Fallback] {ex.Message}");
            }
        }

        if (requestId != _playRequestId) return;

        if (source == null && !string.IsNullOrWhiteSpace(streamUrl))
        {
            if (streamUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                streamUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                source = MediaSource.CreateFromUri(new Uri(streamUrl));
            }
            else
            {
                var storageFile = await Windows.Storage.StorageFile.GetFileFromPathAsync(streamUrl);
                source = MediaSource.CreateFromStorageFile(storageFile);
            }
        }

        double fallbackNormGain = _settingsService.LoudnessNormalizationEnabled ? (_currentTrack?.CalculateNormalizationGain(_settingsService.LoudnessTargetLufs) ?? 1.0) : 1.0;
        _mediaPlayer.Volume = Math.Clamp((_volume / 100.0) * fallbackNormGain, 0.0, 1.0);
        _mediaPlayer.Source = source;
        if (startPosition.HasValue && startPosition.Value > TimeSpan.Zero)
        {
            try
            {
                _mediaPlayer.PlaybackSession.Position = startPosition.Value;
            }
            catch { }
        }
        _mediaPlayer.Play();
        _isPlaying = true;
        _smtc.PlaybackStatus = MediaPlaybackStatus.Playing;
        UpdateSmtcTimeline(startPosition ?? TimeSpan.Zero, _currentTrack?.Duration ?? TimeSpan.Zero);
        IsPlayingChanged?.Invoke(this, true);
        _positionTimer.Start();
        if (startPosition.HasValue && startPosition.Value > TimeSpan.Zero)
        {
            PositionChanged?.Invoke(this, startPosition.Value);
        }
        _restoredPosition = TimeSpan.Zero;

        TriggerUpcomingTracksPreload();
    }

    private void OnInputNodeMediaCompleted(MediaSourceAudioInputNode sender, object args)
    {
        LogDebug($"[AudioPlayer] OnInputNodeMediaCompleted fired for '{_currentTrack?.FullTitle}' (isCrossfading={_isCrossfading}, sender==fadingOut={sender == _fadingOutNode})");

        // Ignore completion events from the node that is fading out during crossfade
        if (sender == _fadingOutNode)
        {
            return;
        }

        // If crossfade is currently active, do not interrupt it with NextAsync!
        // The crossfade loop is smoothly fading in the next track.
        if (_isCrossfading)
        {
            LogDebug("[AudioPlayer] MediaSourceCompleted occurred during active crossfade. Suppressing NextAsync to allow smooth completion.");
            return;
        }

        int gen = _trackGeneration;

        if (_repeatMode == RepeatMode.One)
        {
            Seek(TimeSpan.Zero);
            Play();
            return;
        }

        if (gen == _trackGeneration)
        {
            _ = NextInternalAsync(isNaturalEnd: true);
        }
    }

    private void UpdateSmtcMetadata(Track? track)
    {
        if (track == null) return;

        try
        {
            _smtc.DisplayUpdater.Type = MediaPlaybackType.Music;
            _smtc.DisplayUpdater.AppMediaId = "WinYandex";
            _smtc.DisplayUpdater.MusicProperties.Title = track.FullTitle ?? string.Empty;
            _smtc.DisplayUpdater.MusicProperties.Artist = track.ArtistNames ?? string.Empty;
            _smtc.DisplayUpdater.MusicProperties.AlbumTitle = track.AlbumTitle ?? string.Empty;

            var coverUrl = track.GetCoverUrl(400);
            if (!string.IsNullOrWhiteSpace(coverUrl) && (coverUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || coverUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            {
                _smtc.DisplayUpdater.Thumbnail = RandomAccessStreamReference.CreateFromUri(new Uri(coverUrl));
            }
            else
            {
                _smtc.DisplayUpdater.Thumbnail = null;
            }

            _smtc.DisplayUpdater.Update();
        }
        catch (Exception ex)
        {
            LogDebug($"[SMTC] UpdateSmtcMetadata warning: {ex.Message}");
        }
    }

    private void UpdateSmtcTimeline(TimeSpan position, TimeSpan duration)
    {
        try
        {
            if (duration <= TimeSpan.Zero)
            {
                return;
            }

            var timeline = new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero,
                MinSeekTime = TimeSpan.Zero,
                Position = position < TimeSpan.Zero ? TimeSpan.Zero : (position > duration ? duration : position),
                MaxSeekTime = duration,
                EndTime = duration
            };

            _smtc.UpdateTimelineProperties(timeline);
        }
        catch (Exception ex)
        {
            LogDebug($"[SMTC] UpdateTimelineProperties warning: {ex.Message}");
        }
    }

    private void OnSmtcButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var button = args.Button;
        LogDebug($"[SMTC] ButtonPressed: {button}");
        ExecuteOnDispatcher(() => HandleTransportButton(button));
    }

    private void OnSmtcPlaybackPositionChangeRequested(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs args)
    {
        var requestedPos = args.RequestedPlaybackPosition;
        LogDebug($"[SMTC] PlaybackPositionChangeRequested: {requestedPos.TotalSeconds:F2}s");
        ExecuteOnDispatcher(() => Seek(requestedPos));
    }

    private void HandleTransportButton(SystemMediaTransportControlsButton button)
    {
        try
        {
            switch (button)
            {
                case SystemMediaTransportControlsButton.Play:
                    LogDebug("[SMTC] Handling Play button");
                    if (!CheckPlayPauseDebounce()) return;
                    Play();
                    break;
                case SystemMediaTransportControlsButton.Pause:
                    LogDebug("[SMTC] Handling Pause button");
                    if (!CheckPlayPauseDebounce()) return;
                    Pause();
                    break;
                case SystemMediaTransportControlsButton.Stop:
                    LogDebug("[SMTC] Handling Stop button");
                    if (!CheckPlayPauseDebounce()) return;
                    Pause();
                    break;
                case SystemMediaTransportControlsButton.Next:
                    LogDebug("[SMTC] Handling Next button");
                    _ = NextAsync();
                    break;
                case SystemMediaTransportControlsButton.Previous:
                    LogDebug("[SMTC] Handling Previous button");
                    _ = PreviousAsync();
                    break;
                default:
                    LogDebug($"[SMTC] Unhandled button: {button}");
                    break;
            }
        }
        catch (Exception ex)
        {
            LogDebug($"[SMTC] Error handling button {button}: {ex.Message}");
        }
    }

    private void OnCommandManagerPlayReceived(MediaPlaybackCommandManager sender, MediaPlaybackCommandManagerPlayReceivedEventArgs args)
    {
        var deferral = args.GetDeferral();
        args.Handled = true;
        LogDebug("[CommandManager] PlayReceived");
        ExecuteOnDispatcherWithDeferral(() =>
        {
            if (CheckPlayPauseDebounce())
            {
                Play();
            }
        }, deferral);
    }

    private void OnCommandManagerPauseReceived(MediaPlaybackCommandManager sender, MediaPlaybackCommandManagerPauseReceivedEventArgs args)
    {
        var deferral = args.GetDeferral();
        args.Handled = true;
        LogDebug("[CommandManager] PauseReceived");
        ExecuteOnDispatcherWithDeferral(() =>
        {
            if (CheckPlayPauseDebounce())
            {
                Pause();
            }
        }, deferral);
    }

    private void OnCommandManagerNextReceived(MediaPlaybackCommandManager sender, MediaPlaybackCommandManagerNextReceivedEventArgs args)
    {
        var deferral = args.GetDeferral();
        args.Handled = true;
        LogDebug("[CommandManager] NextReceived");
        ExecuteOnDispatcherWithDeferralAsync(async () =>
        {
            await NextAsync().ConfigureAwait(false);
        }, deferral);
    }

    private void OnCommandManagerPreviousReceived(MediaPlaybackCommandManager sender, MediaPlaybackCommandManagerPreviousReceivedEventArgs args)
    {
        var deferral = args.GetDeferral();
        args.Handled = true;
        LogDebug("[CommandManager] PreviousReceived");
        ExecuteOnDispatcherWithDeferralAsync(async () =>
        {
            await PreviousAsync().ConfigureAwait(false);
        }, deferral);
    }

    private void ExecuteOnDispatcher(Action action)
    {
        var dispatcher = App.MainDispatcherQueue;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    LogDebug($"[AudioPlayerService] Dispatcher action error: {ex.Message}");
                }
            });
        }
        else
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                LogDebug($"[AudioPlayerService] Direct action error: {ex.Message}");
            }
        }
    }

    private void ExecuteOnDispatcherWithDeferral(Action action, Deferral deferral)
    {
        var dispatcher = App.MainDispatcherQueue;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            bool enqueued = dispatcher.TryEnqueue(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    LogDebug($"[AudioPlayerService] Dispatcher action error: {ex.Message}");
                }
                finally
                {
                    try { deferral.Complete(); } catch { }
                }
            });

            if (!enqueued)
            {
                try { deferral.Complete(); } catch { }
            }
        }
        else
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                LogDebug($"[AudioPlayerService] Direct action error: {ex.Message}");
            }
            finally
            {
                try { deferral.Complete(); } catch { }
            }
        }
    }

    private void ExecuteOnDispatcherWithDeferralAsync(Func<Task> asyncAction, Deferral deferral)
    {
        var dispatcher = App.MainDispatcherQueue;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            bool enqueued = dispatcher.TryEnqueue(async () =>
            {
                try
                {
                    await asyncAction().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    LogDebug($"[AudioPlayerService] Dispatcher async action error: {ex.Message}");
                }
                finally
                {
                    try { deferral.Complete(); } catch { }
                }
            });

            if (!enqueued)
            {
                try { deferral.Complete(); } catch { }
            }
        }
        else
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await asyncAction().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    LogDebug($"[AudioPlayerService] Task.Run async action error: {ex.Message}");
                }
                finally
                {
                    try { deferral.Complete(); } catch { }
                }
            });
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
        _isPlaying = state == MediaPlaybackState.Playing;

        switch (state)
        {
            case MediaPlaybackState.Playing:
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
        if (_audioGraph != null && _currentInputNode != null)
        {
            return;
        }

        if (_repeatMode == RepeatMode.One)
        {
            Seek(TimeSpan.Zero);
            Play();
            return;
        }

        _ = NextInternalAsync(isNaturalEnd: true);
    }

    private void OnSettingsChanged(object? sender, string propName)
    {
        if (propName == nameof(ISettingsService.LoudnessNormalizationEnabled) || propName == nameof(ISettingsService.LoudnessTargetLufs))
        {
            ApplyNormalizationGain();
        }
    }

    private void ApplyNormalizationGain()
    {
        try
        {
            bool normEnabled = _settingsService.LoudnessNormalizationEnabled || _settingsService.NormalizeVolume;
            double targetGain = normEnabled
                ? (_currentTrack?.CalculateNormalizationGain(_settingsService.LoudnessTargetLufs) ?? 1.0)
                : 1.0;

            if (_currentInputNode != null && !_isCrossfading)
            {
                _currentInputNode.OutgoingGain = targetGain;
            }

            if (_audioGraph == null || _currentInputNode == null)
            {
                _mediaPlayer.Volume = Math.Clamp((_volume / 100.0) * targetGain, 0.0, 1.0);
            }
            LogDebug($"[Normalization] Realtime update: OutgoingGain={targetGain:F3} (Enabled={_settingsService.LoudnessNormalizationEnabled}, Target={_settingsService.LoudnessTargetLufs} LUFS)");
        }
        catch (Exception ex)
        {
            LogDebug($"[Normalization] Failed to apply gain: {ex.Message}");
        }
    }

    public static void LogDebug(string msg)
    {
        try
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string dir = System.IO.Path.Combine(appData, "YMusic");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "audioplayer.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {msg}\r\n");
        }
        catch { }
    }

    private long _lastNavTicks;
    private readonly object _navDebounceLock = new();
    private bool CheckNavDebounce(int thresholdMs = 400)
    {
        lock (_navDebounceLock)
        {
            long now = Environment.TickCount64;
            long diff = now - _lastNavTicks;
            if (diff < thresholdMs)
            {
                LogDebug($"[Debounce] BLOCKED diff={diff}ms < threshold={thresholdMs}ms");
                return false;
            }
            LogDebug($"[Debounce] PASSED diff={diff}ms >= threshold={thresholdMs}ms");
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
        int count = _queue.Count;
        if (count == 0)
        {
            _playOrder = new List<int>();
            _orderIndex = -1;
            return;
        }

        // Determine current track index in _queue
        int currentTrackIndex = -1;
        if (_orderIndex >= 0 && _orderIndex < _playOrder.Count)
        {
            currentTrackIndex = _playOrder[_orderIndex];
        }
        else if (_currentTrack != null)
        {
            currentTrackIndex = _queue.FindIndex(t => Track.IsSameTrackId(t.Id, _currentTrack.Id));
        }

        if (_isShuffle && count > 1)
        {
            if (currentTrackIndex >= 0)
            {
                var others = Enumerable.Range(0, count).Where(i => i != currentTrackIndex).ToList();
                for (int i = others.Count - 1; i > 0; i--)
                {
                    int j = RandomNumberGenerator.GetInt32(i + 1);
                    (others[i], others[j]) = (others[j], others[i]);
                }
                _playOrder = new List<int>(count) { currentTrackIndex };
                _playOrder.AddRange(others);
                _orderIndex = 0;
            }
            else
            {
                _playOrder = Enumerable.Range(0, count).ToList();
                for (int i = count - 1; i > 0; i--)
                {
                    int j = RandomNumberGenerator.GetInt32(i + 1);
                    (_playOrder[i], _playOrder[j]) = (_playOrder[j], _playOrder[i]);
                }
                _orderIndex = 0;
            }
        }
        else
        {
            _playOrder = Enumerable.Range(0, count).ToList();
            if (currentTrackIndex >= 0)
            {
                _orderIndex = currentTrackIndex;
            }
            else
            {
                _orderIndex = Math.Clamp(_orderIndex, 0, count - 1);
            }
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
                    await _yandexMusicService.LikeTrackAsync(track.Id).ConfigureAwait(false);
                    track.IsLiked = true;
                }
                catch { }
            }
        }
        catch { }
    }

    private void UpdateCurrentTrackNormalizationGain()
    {
        ApplyNormalizationGain();
    }

    private async Task FetchTrackR128Async(Track track, int requestId)
    {
        try
        {
            var tracks = await _yandexMusicService.GetTracksAsync(new[] { track.Id }).ConfigureAwait(false);
            if (tracks != null && tracks.Count > 0 && tracks[0].R128 != null)
            {
                track.R128 = tracks[0].R128;
                if (requestId == _playRequestId)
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
        CancelActiveCrossfade();
        DisposePreloadedNode();
        _positionTimer.Stop();
        _positionTimer.Dispose();

        _currentInputNode?.Dispose();
        _fadingOutNode?.Dispose();
        _deviceOutput?.Dispose();
        _audioGraph?.Dispose();

        _limiter = null;

        _smtc.ButtonPressed -= OnSmtcButtonPressed;
        _smtc.PlaybackPositionChangeRequested -= OnSmtcPlaybackPositionChangeRequested;

        _mediaPlayer.CommandManager.PlayReceived -= OnCommandManagerPlayReceived;
        _mediaPlayer.CommandManager.PauseReceived -= OnCommandManagerPauseReceived;
        _mediaPlayer.CommandManager.NextReceived -= OnCommandManagerNextReceived;
        _mediaPlayer.CommandManager.PreviousReceived -= OnCommandManagerPreviousReceived;

        _settingsService.SettingChanged -= OnSettingsChanged;
        _mediaPlayer.PlaybackSession.PlaybackStateChanged -= OnPlaybackStateChanged;
        _mediaPlayer.PlaybackSession.NaturalDurationChanged -= OnNaturalDurationChanged;
        _mediaPlayer.MediaEnded -= OnMediaEnded;
        _mediaPlayer.Dispose();
    }
}
