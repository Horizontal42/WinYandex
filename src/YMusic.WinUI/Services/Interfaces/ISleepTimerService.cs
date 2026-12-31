namespace YMusic.WinUI.Services.Interfaces;

public enum SleepMode { Off, TrackEnd, Minutes15 = 15, Minutes30 = 30, Minutes45 = 45, Minutes60 = 60 }

public interface ISleepTimerService : IDisposable
{
    SleepMode Mode { get; }
    TimeSpan Remaining { get; }
    event EventHandler? Changed;
    void Set(SleepMode mode);
}
