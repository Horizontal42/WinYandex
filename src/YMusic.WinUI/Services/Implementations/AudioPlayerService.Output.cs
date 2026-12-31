#nullable enable
using Windows.Devices.Enumeration;
using Windows.Media.Audio;
using Windows.Media.Devices;
using Windows.Media.Render;

namespace YMusic.WinUI.Services.Implementations;

public sealed partial class AudioPlayerService
{
    private readonly SemaphoreSlim _outputLock = new(1, 1);
    private LimiterEffectDefinition? _limiter;
    private int _outputVersion;
    private volatile bool _recovering;
    private int _gainVersion;
    private int _stallCount;
    private string? _lastOutputError;
    private TimeSpan _lastKnownPosition;
    public event EventHandler? AudioDiagnosticsChanged;

    public string GetAudioDiagnostics(bool english)
    {
        string engine = _currentInputNode != null ? "AudioGraph" : "MediaPlayer";
        string stalls = english ? "Buffering events" : "Буферизаций";
        string error = english ? "Last audio error" : "Последняя ошибка звука";
        return $"{engine} · {stalls}: {_stallCount}" +
            (_lastOutputError == null ? "" : $"\n{error}: {_lastOutputError}");
    }

    private void RecordAudioError(string code)
    {
        _lastOutputError = code;
        System.Diagnostics.Debug.WriteLine($"[AudioOutput] {code}");
        AudioDiagnosticsChanged?.Invoke(this, EventArgs.Empty);
    }

    public double PlaybackRate
    {
        get => _settingsService.PlaybackRate;
        set => _settingsService.PlaybackRate = value;
    }

    private void ApplyPlaybackRate()
    {
        if (_isDisposed) return;
        var rate = PlaybackRate;
        if (_currentInputNode is { } current) current.PlaybackSpeedFactor = rate;
        if (_fadingOutNode is { } outgoing) outgoing.PlaybackSpeedFactor = rate;
        if (_mediaPlayer.Source != null) _mediaPlayer.PlaybackSession.PlaybackRate = rate;
    }

    public async Task<IReadOnlyList<DeviceInformation>> GetAudioOutputDevicesAsync()
    {
        var devices = await DeviceInformation.FindAllAsync(MediaDevice.GetAudioRenderSelector());
        return devices.Where(d => d.IsEnabled).OrderBy(d => d.Name).ToArray();
    }

    private bool _pausedOutputChanged;
    private DeviceWatcher? _outputWatcher;
    private volatile string? _activeDeviceId;

    private void WatchOutputDevices()
    {
        try
        {
            _outputWatcher = DeviceInformation.CreateWatcher(MediaDevice.GetAudioRenderSelector());
            _outputWatcher.Added += OnDeviceAdded;
            _outputWatcher.Removed += OnDeviceRemoved;
            _outputWatcher.Start();
        }
        catch (Exception ex) { RecordAudioError(ex.GetType().Name); }
    }

    private void StopWatchingOutputDevices()
    {
        if (_outputWatcher is not { } watcher) return;
        _outputWatcher = null;
        watcher.Added -= OnDeviceAdded;
        watcher.Removed -= OnDeviceRemoved;
        if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
        {
            try { watcher.Stop(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }
    }

    private void OnDeviceAdded(DeviceWatcher watcher, DeviceInformation device)
    {
        if (!_isDisposed && watcher.Status == DeviceWatcherStatus.EnumerationCompleted &&
            device.Id == _settingsService.PreferredAudioOutputDeviceId)
            _ = RecoverOutputAsync();
    }

    private void OnDeviceRemoved(DeviceWatcher watcher, DeviceInformationUpdate device)
    {
        if (!_isDisposed && device.Id == _settingsService.PreferredAudioOutputDeviceId)
            _ = RecoverOutputAsync();
    }

    private void OnOutputChanged(object sender, DefaultAudioRenderDeviceChangedEventArgs args)
    {
        if (args.Role == AudioDeviceRole.Default && !_isDisposed && _activeDeviceId == null)
            _ = RecoverOutputAsync();
    }

    private void OnGraphFailure(AudioGraph sender, AudioGraphUnrecoverableErrorOccurredEventArgs args)
    {
        if (!ReferenceEquals(sender, _audioGraph) || _isDisposed) return;
        RecordAudioError(args.Error.ToString());
        _ = RecoverOutputAsync();
    }

    private async Task RecoverOutputAsync()
    {
        int version = Interlocked.Increment(ref _outputVersion);
        _recovering = true;
        try
        {
            foreach (int delay in new[] { 350, 1000, 2500 })
            {
                await Task.Delay(delay).ConfigureAwait(false);
                if (_isDisposed || version != _outputVersion) return;
                while (HasPendingLoad && !_isDisposed && version == _outputVersion)
                    await Task.Delay(100).ConfigureAwait(false);
                if (_isDisposed || version != _outputVersion) return;
                if (await InitializeAudioGraphAsync(version).ConfigureAwait(false)) return;
            }
            if (version == _outputVersion && !_isDisposed)
            {
                Pause();
                PlaybackFailed?.Invoke(this, "Audio output recovery failed");
            }
        }
        finally
        {
            if (version == _outputVersion) _recovering = false;
        }
    }

    private async Task<bool> InitializeAudioGraphAsync(int version = 0)
    {
        var preferredId = _settingsService.PreferredAudioOutputDeviceId;
        if (!string.IsNullOrEmpty(preferredId))
        {
            try
            {
                var devices = await GetAudioOutputDevicesAsync().ConfigureAwait(false);
                var preferred = devices.FirstOrDefault(d => d.Id == preferredId);
                if (preferred != null && await TryCreateGraphAsync(preferred, version).ConfigureAwait(false))
                    return true;
            }
            catch (Exception ex) { RecordAudioError(ex.GetType().Name); }
        }
        // Keep the preference so a later device arrival can restore it.
        return await TryCreateGraphAsync(null, version).ConfigureAwait(false);
    }

    private async Task DisposeOutputLockAsync()
    {
        // Queue behind graph creation, including a request already waiting to enter.
        await _outputLock.WaitAsync().ConfigureAwait(false);
        _outputLock.Dispose();
    }

    private async Task<bool> TryCreateGraphAsync(DeviceInformation? device, int version)
    {
        Task entry;
        lock (_outputLock)
        {
            if (_isDisposed || version != _outputVersion) return false;
            entry = _outputLock.WaitAsync();
        }
        await entry.ConfigureAwait(false);
        bool lockHeld = true;
        AudioGraph? candidate = null;
        try
        {
            if (_isDisposed || version != _outputVersion) return false;
            var settings = new AudioGraphSettings(AudioRenderCategory.Media) { MaxPlaybackSpeedFactor = 2.0 };
            if (device != null) settings.PrimaryRenderDevice = device;
            var result = await AudioGraph.CreateAsync(settings);
            if (result.Status != AudioGraphCreationStatus.Success)
            {
                RecordAudioError(result.Status.ToString());
                return false;
            }
            candidate = result.Graph;
            var output = await candidate.CreateDeviceOutputNodeAsync();
            if (output.Status != AudioDeviceNodeCreationStatus.Success)
            {
                RecordAudioError(output.Status.ToString());
                return false;
            }
            if (_isDisposed || version != _outputVersion || (_audioGraph != null && HasPendingLoad)) return false;
            if (device != null || _activeDeviceId != null) _mediaPlayer.AudioDevice = device;
            _activeDeviceId = device?.Id;
            var oldGraph = _audioGraph;
            var oldNode = _currentInputNode;
            var track = _currentTrack;
            int request = _playRequestId;
            bool resume = oldNode != null && _isPlaying;
            if (oldNode != null)
            {
                CancelActiveCrossfade();
                try { _restoredPosition = Position; }
                catch { _restoredPosition = _lastKnownPosition; }
                try { oldNode.MediaSourceCompleted -= OnInputNodeMediaCompleted; } catch { }
                _currentInputNode = null;
                _pausedOutputChanged = !resume;
                _positionTimer.Stop();
            }

            _audioGraph = candidate;
            candidate = null;
            _deviceOutput = output.DeviceOutputNode;
            _audioGraph.UnrecoverableErrorOccurred += OnGraphFailure;
            if (oldGraph != null)
            {
                try { oldGraph.UnrecoverableErrorOccurred -= OnGraphFailure; } catch { }
                try { oldGraph.Dispose(); } catch { }
                if (oldNode != null)
                {
                    try { Interlocked.Exchange(ref _currentMediaSource, null)?.Dispose(); } catch { }
                }
            }
            _deviceOutput.OutgoingGain = OutputGain;
            try
            {
                _eq1 = new EqualizerEffectDefinition(_audioGraph);
                _eq2 = new EqualizerEffectDefinition(_audioGraph);
                _eq3 = new EqualizerEffectDefinition(_audioGraph);
                _limiter = new LimiterEffectDefinition(_audioGraph);
                SetupEqualizerFrequencies();
                ApplyEqualizerGains();
            }
            catch (Exception ex) { RecordAudioError(ex.GetType().Name); }

            if (resume && track != null && request == _playRequestId && !_isDisposed)
            {
                _isPlaying = false;
                lockHeld = false;
                _outputLock.Release();
                await LoadAndPlayTrackAsync(track, _restoredPosition, restoringOutput: true).ConfigureAwait(false);
            }
            return true;
        }
        catch (Exception ex)
        {
            RecordAudioError(ex.GetType().Name);
            return false;
        }
        finally
        {
            candidate?.Dispose();
            if (lockHeld)
            {
                _outputLock.Release();
            }
        }
    }

    private async Task FadeOutAsync(int request)
    {
        Interlocked.Increment(ref _gainVersion);
        try
        {
            var node = _currentInputNode;
            double initial = node?.OutgoingGain ?? _mediaPlayer.Volume;
            long start = Environment.TickCount64;
            while (request == _playRequestId && !_isDisposed && ReferenceEquals(node, _currentInputNode))
            {
                double remaining = Math.Max(0, 1 - (Environment.TickCount64 - start) / 32.0);
                if (node != null) node.OutgoingGain = initial * remaining;
                else _mediaPlayer.Volume = initial * remaining;
                if (remaining == 0) break;
                await Task.Delay(5).ConfigureAwait(false);
            }
        }
        catch (Exception ex) { RecordAudioError(ex.GetType().Name); }
    }

    private async Task RampNormalizationAsync(int version)
    {
        var node = _currentInputNode;
        var track = _currentTrack;
        try
        {
            double from = node?.OutgoingGain ?? _mediaPlayer.Volume;
            for (int step = 1; step <= 16; step++)
            {
                if (_isDisposed || version != _gainVersion || _isCrossfading ||
                    !ReferenceEquals(track, _currentTrack) || !ReferenceEquals(node, _currentInputNode)) return;
                double target = node != null ? _currentTrackNormalizationGain :
                    MediaGain;
                double gain = from + (target - from) * step / 16;
                if (node != null) node.OutgoingGain = gain;
                else _mediaPlayer.Volume = gain;
                await Task.Delay(15).ConfigureAwait(false);
            }
        }
        catch (Exception ex) { RecordAudioError(ex.GetType().Name); }
    }
}
