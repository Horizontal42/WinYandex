#nullable enable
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

    private void OnOutputChanged(object sender, DefaultAudioRenderDeviceChangedEventArgs args)
    {
        if (args.Role == AudioDeviceRole.Default && !_isDisposed)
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
                if (await InitializeAudioGraphAsync().ConfigureAwait(false)) return;
            }
        }
        finally
        {
            if (version == _outputVersion) _recovering = false;
        }
    }

    private async Task<bool> InitializeAudioGraphAsync()
    {
        await _outputLock.WaitAsync().ConfigureAwait(false);
        bool lockHeld = true;
        AudioGraph? candidate = null;
        try
        {
            if (_isDisposed) return false;
            var result = await AudioGraph.CreateAsync(new AudioGraphSettings(AudioRenderCategory.Media));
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
            if (_isDisposed || (_audioGraph != null && HasPendingLoad)) return false;
            var oldGraph = _audioGraph;
            var oldNode = _currentInputNode;
            var track = _currentTrack;
            int request = _playRequestId;
            bool resume = oldNode != null && _isPlaying;
            if (oldNode != null)
            {
                CancelActiveCrossfade();
                DisposePreloadedNode();
                try { _restoredPosition = Position; }
                catch { _restoredPosition = _lastKnownPosition; }
                try { oldNode.MediaSourceCompleted -= OnInputNodeMediaCompleted; } catch { }
                _currentInputNode = null;
                _positionTimer.Stop();
            }
            else
            {
                DisposePreloadedNode();
            }

            _audioGraph = candidate;
            candidate = null;
            _deviceOutput = output.DeviceOutputNode;
            _audioGraph.UnrecoverableErrorOccurred += OnGraphFailure;
            if (oldGraph != null)
            {
                try { oldGraph.UnrecoverableErrorOccurred -= OnGraphFailure; } catch { }
                try { oldGraph.Dispose(); } catch { }
            }
            _deviceOutput.OutgoingGain = _isMuted ? 0 : _volume / 100;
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
                candidate?.Dispose();
                candidate = null;
                lockHeld = false;
                _outputLock.Release();
                await LoadAndPlayTrackAsync(track, _restoredPosition).ConfigureAwait(false);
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
                    Math.Clamp(_volume / 100 * _currentTrackNormalizationGain, 0, 1);
                double gain = from + (target - from) * step / 16;
                if (node != null) node.OutgoingGain = gain;
                else _mediaPlayer.Volume = gain;
                await Task.Delay(15).ConfigureAwait(false);
            }
        }
        catch (Exception ex) { RecordAudioError(ex.GetType().Name); }
    }
}
