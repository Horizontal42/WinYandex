using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI.ViewModels;

public sealed record QueueRow(QueueEntry Entry, bool CanRemove, string RemoveLabel);

public sealed partial class PlayerBarViewModel
{
    private readonly ISleepTimerService _sleep;
    private IReadOnlyList<QueueEntry> _entries = Array.Empty<QueueEntry>();
    private bool _refreshPending;
    private int _queueRevision;
    public BulkObservableCollection<QueueRow> QueueRows { get; } = new();
    public bool ShowQueueButton => _settingsService.ShowQueueButton;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLyricsTab))]
    [NotifyPropertyChangedFor(nameof(IsUpcomingTab))]
    [NotifyPropertyChangedFor(nameof(IsHistoryTab))]
    [NotifyPropertyChangedFor(nameof(ShowSyncLyricsButton))]
    private bool _isQueueTab;
    public bool IsLyricsTab => !IsQueueTab;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUpcoming))]
    [NotifyPropertyChangedFor(nameof(IsUpcomingTab))]
    [NotifyPropertyChangedFor(nameof(IsHistoryTab))]
    [NotifyPropertyChangedFor(nameof(QueueSectionTitle))]
    [NotifyPropertyChangedFor(nameof(QueueEmptyText))]
    private bool _isHistory;
    public bool IsUpcoming => !IsHistory;
    public bool IsUpcomingTab => IsQueueTab && !IsHistory;
    public bool IsHistoryTab => IsQueueTab && IsHistory;
    public bool IsQueueEmpty => !_refreshPending && QueueRows.Count == 0;
    public bool CanClearQueue => IsUpcomingTab && !_refreshPending && QueueRows.Count > 0;
    public string QueueCount => QueueRows.Count.ToString();

    private void NotifyQueueSize()
    {
        OnPropertyChanged(nameof(IsQueueEmpty));
        OnPropertyChanged(nameof(CanClearQueue));
        OnPropertyChanged(nameof(QueueCount));
    }

    partial void OnIsQueueTabChanged(bool value) => RefreshQueue();
    partial void OnIsHistoryChanged(bool value)
    {
        if (IsQueueTab)
        {
            QueueRows.Clear();
            RefreshQueue();
        }
    }

    [RelayCommand]
    private void OpenQueue()
    {
        IsHistory = false;
        IsQueueTab = true;
        IsNowPlayingDrawerOpen = true;
    }

    private void OnQueueChanged(object? sender, EventArgs args) => RunOnUi(RefreshQueue);
    private void OnHistoryChanged(object? sender, EventArgs args) => RunOnUi(() =>
    {
        if (IsHistory) RefreshQueue();
    });

    private async void RefreshQueue()
    {
        try
        {
            int revision = ++_queueRevision;
            if (!IsQueueTab || !IsNowPlayingDrawerOpen)
            {
                _refreshPending = false;
                _entries = Array.Empty<QueueEntry>();
                if (QueueRows.Count != 0) QueueRows.Clear();
                NotifyQueueSize();
                return;
            }
            _refreshPending = true;
            NotifyQueueSize();
            bool history = IsHistory;
            string label = Loc?["Queue_Remove"] ?? string.Empty;
            var snapshot = await Task.Run(() =>
            {
                var entries = history
                    ? _audioPlayer.PlayHistory.Select(t => new QueueEntry(-1, t)).ToArray()
                    : _audioPlayer.UpcomingQueue;
                return (entries, rows: entries.Select(e => new QueueRow(e, !history, label)).ToArray());
            });
            if (revision != _queueRevision) return;
            string? currentId = _audioPlayer.CurrentTrack?.Id;
            bool playing = _audioPlayer.IsPlaying;
            foreach (var e in snapshot.entries)
            {
                e.Track.RefreshCachedStatus();
                bool isCurr = Track.IsSameTrackId(e.Track.Id, currentId);
                e.Track.IsCurrent = isCurr;
                e.Track.IsPlaying = isCurr && playing;
            }
            _refreshPending = false;
            _entries = snapshot.entries;
            QueueRows.ReplaceAll(snapshot.rows);
            NotifyQueueSize();
        }
        catch (Exception ex)
        {
            _refreshPending = false;
            NotifyQueueSize();
            System.Diagnostics.Debug.WriteLine($"[PlayerBarViewModel] RefreshQueue error: {ex.Message}");
        }
    }

    public Task PlayRowAsync(QueueRow row) => _audioPlayer.PlayQueueEntryAsync(row.Entry);

    public void RemoveRow(QueueRow row)
    {
        if (!_refreshPending && row.CanRemove && QueueRows.Contains(row)) _audioPlayer.RemoveFromQueue(row.Entry.Index);
    }

    public void FinishReorder(QueueRow row)
    {
        int position = QueueRows.IndexOf(row);
        if (_refreshPending || IsHistory || position < 0 || position >= _entries.Count) return;
        _audioPlayer.MoveQueueItem(row.Entry.Index, _entries[position].Index);
    }

    [RelayCommand]
    private void ClearUpcoming() => _audioPlayer.ClearUpcomingQueue();

    public string SleepMenuText
    {
        get
        {
            string title = Loc?["Sleep_Title"] ?? string.Empty;
            return _sleep.Mode switch
            {
                SleepMode.Off => title,
                SleepMode.TrackEnd => $"{title} · {Loc?["Sleep_Badge"]}",
                _ => $"{title} · {(int)_sleep.Remaining.TotalMinutes:00}:{_sleep.Remaining.Seconds:00}"
            };
        }
    }

    [RelayCommand]
    private void SetSleep(string value)
    {
        if (Enum.TryParse<SleepMode>(value, out var mode)) _sleep.Set(mode);
    }

    private void OnSleepChanged(object? sender, EventArgs args) => OnPropertyChanged(nameof(SleepMenuText));

    public string QueueText => Loc?["Queue_Tab"] ?? string.Empty;
    public string LyricsTabText => Loc?["Queue_Lyrics"] ?? string.Empty;
    public string QueueSectionTitle => Loc?[IsHistory ? "Queue_Recent" : "Queue_UpNext"] ?? string.Empty;
    public string QueueEmptyText => Loc?[IsHistory ? "Queue_HistoryEmpty" : "Queue_Empty"] ?? string.Empty;
    public string HistoryText => Loc?["Queue_History"] ?? string.Empty;
    public string ClearQueueText => Loc?["Queue_Clear"] ?? string.Empty;
    public string SleepOff => Loc?["Sleep_Off"] ?? string.Empty;
    public string SleepEnd => Loc?["Sleep_End"] ?? string.Empty;
    public string Sleep15 => Loc?.GetString("Sleep_Minutes", 15) ?? string.Empty;
    public string Sleep30 => Loc?.GetString("Sleep_Minutes", 30) ?? string.Empty;
    public string Sleep45 => Loc?.GetString("Sleep_Minutes", 45) ?? string.Empty;
    public string Sleep60 => Loc?.GetString("Sleep_Minutes", 60) ?? string.Empty;

    private void UpdateQueueLanguage()
    {
        OnPropertyChanged(nameof(QueueText));
        OnPropertyChanged(nameof(LyricsTabText));
        OnPropertyChanged(nameof(QueueSectionTitle));
        OnPropertyChanged(nameof(QueueEmptyText));
        OnPropertyChanged(nameof(HistoryText));
        OnPropertyChanged(nameof(ClearQueueText));
        OnPropertyChanged(nameof(SleepOff));
        OnPropertyChanged(nameof(SleepEnd));
        OnPropertyChanged(nameof(Sleep15));
        OnPropertyChanged(nameof(Sleep30));
        OnPropertyChanged(nameof(Sleep45));
        OnPropertyChanged(nameof(Sleep60));
        OnPropertyChanged(nameof(SleepMenuText));
        foreach (var row in QueueRows) row.Entry.Track.RefreshLocalizedProperties();
        RefreshQueue();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ++_queueRevision;
            var oldCts = Interlocked.Exchange(ref _lyricsCts, null);
            if (oldCts != null)
            {
                try { oldCts.Cancel(); } catch { }
                oldCts.Dispose();
            }
            _sleep.Changed -= OnSleepChanged;
            _audioPlayer.QueueChanged -= OnQueueChanged;
            _audioPlayer.PlayHistoryChanged -= OnHistoryChanged;
            _audioPlayer.CurrentTrackChanged -= OnCurrentTrackChanged;
            _audioPlayer.CurrentQualityChanged -= OnCurrentQualityChanged;
            _audioPlayer.IsPlayingChanged -= OnIsPlayingChanged;
            _audioPlayer.PositionChanged -= OnPositionChanged;
            _audioPlayer.DurationChanged -= OnDurationChanged;
            _audioPlayer.VolumeChanged -= OnVolumeChanged;
            _audioPlayer.MuteChanged -= OnMuteChanged;
            _audioPlayer.RepeatModeChanged -= OnRepeatModeChanged;
            _audioPlayer.IsShuffleChanged -= OnIsShuffleChanged;
            _equalizer.EqualizerChanged -= OnEqualizerChanged;
        }
        base.Dispose(disposing);
    }
}
