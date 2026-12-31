using Microsoft.UI.Dispatching;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI.Services.Implementations;

public sealed class SleepTimerService : ISleepTimerService
{
    private readonly IAudioPlayerService _player;
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _timer;
    private long _deadline;
    private Track? _target;
    private bool _disposed;
    public SleepMode Mode { get; private set; }
    public TimeSpan Remaining { get; private set; }
    public event EventHandler? Changed;

    public SleepTimerService(IAudioPlayerService player)
    {
        _player = player;
        _dispatcher = App.MainDispatcherQueue ?? DispatcherQueue.GetForCurrentThread();
        _timer = _dispatcher.CreateTimer();
        _timer.Tick += Tick;
        player.TrackEnded += OnEnded;
        player.CurrentTrackChanged += OnTrackChanged;
    }

    public void Set(SleepMode mode) => SetCore(mode, restoreGain: true);

    private void SetCore(SleepMode mode, bool restoreGain)
    {
        if (_disposed) return;
        _timer.Stop();
        if (restoreGain && Mode != SleepMode.Off) _player.SetSleepGain(1);
        _target = mode == SleepMode.TrackEnd ? _player.CurrentTrack : null;
        if (mode == SleepMode.TrackEnd && _target == null) mode = SleepMode.Off;
        Mode = mode;
        _player.PauseAtTrackEnd = mode == SleepMode.TrackEnd;
        Remaining = TimeSpan.Zero;
        if (mode is not (SleepMode.Off or SleepMode.TrackEnd))
        {
            Remaining = TimeSpan.FromMinutes((int)mode);
            _deadline = Environment.TickCount64 + (long)Remaining.TotalMilliseconds;
            _timer.Interval = TimeSpan.FromSeconds(1);
            _timer.Start();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnEnded(object? sender, (Track Track, double PlayedSeconds, bool WasSkipped) e)
        => _dispatcher.TryEnqueue(() =>
        {
            if (ReferenceEquals(e.Track, _target)) Set(SleepMode.Off);
        });

    private void OnTrackChanged(object? sender, Track? track)
        => _dispatcher.TryEnqueue(() =>
        {
            if (_target != null && !ReferenceEquals(track, _target)) Set(SleepMode.Off);
        });

    private void Tick(DispatcherQueueTimer sender, object args)
    {
        if (_disposed || Mode is SleepMode.Off or SleepMode.TrackEnd) return;
        double seconds = (_deadline - Environment.TickCount64) / 1000d;
        if (seconds <= 5)
        {
            if (sender.Interval.TotalMilliseconds > 50) sender.Interval = TimeSpan.FromMilliseconds(50);
            _player.SetSleepGain(Math.Max(0, seconds / 5));
        }
        if (seconds <= 0)
        {
            try { _player.Pause(); }
            finally { SetCore(SleepMode.Off, restoreGain: false); }
            return;
        }
        var remaining = TimeSpan.FromSeconds(Math.Ceiling(seconds));
        if (remaining == Remaining) return;
        Remaining = remaining;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= Tick;
        _player.TrackEnded -= OnEnded;
        _player.CurrentTrackChanged -= OnTrackChanged;
        _player.PauseAtTrackEnd = false;
        if (Mode != SleepMode.Off) _player.SetSleepGain(1);
    }
}
