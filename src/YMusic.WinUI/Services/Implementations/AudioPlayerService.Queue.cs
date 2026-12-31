using YMusic.WinUI.Models;

namespace YMusic.WinUI.Services.Implementations;

public sealed partial class AudioPlayerService
{
    private readonly Queue<Track> _history = new(100);
    public event EventHandler? PlayHistoryChanged;

    public IReadOnlyList<Track> PlayHistory
    {
        get { lock (_queueLock) return _history.Reverse().ToArray(); }
    }

    private void OnTrackStarted(Track track, int requestId)
    {
        lock (_queueLock)
        {
            if (_history.Count == 100) _history.Dequeue();
            _history.Enqueue(track);
        }
        PlayHistoryChanged?.Invoke(this, EventArgs.Empty);
        if (_settingsService.SloplessEnabled && requestId == _playRequestId && ReferenceEquals(track, _currentTrack))
            _ = HandleSloplessAiCheckAsync(track, requestId);
    }

    public IReadOnlyList<QueueEntry> UpcomingQueue
    {
        get
        {
            lock (_queueLock)
                return _playOrder.Skip(_orderIndex + 1).Select(i => new QueueEntry(i, _queue[i])).ToArray();
        }
    }

    public Task PlayQueueEntryAsync(QueueEntry entry)
    {
        if (!entry.Track.Available) return Task.CompletedTask;
        if (entry.Index >= 0)
        {
            lock (_queueLock)
            {
                if (entry.Index >= _queue.Count || !ReferenceEquals(_queue[entry.Index], entry.Track))
                    return Task.CompletedTask;
                _orderIndex = _playOrder.IndexOf(entry.Index);
            }
        }
        if (_currentTrack is { } previous && CurrentPlaybackMode == PlaybackMode.Wave)
            TrackEnded?.Invoke(this, (previous, Math.Max(0, Position.TotalSeconds), true));
        _consecutivePlaybackFailures = 0;
        return entry.Index < 0 ? PlayTrackAsync(entry.Track) : LoadAndPlayTrackAsync(entry.Track);
    }

    public void RemoveFromQueue(int index)
    {
        lock (_queueLock)
        {
            int order = _playOrder.IndexOf(index);
            if (order < 0 || order == _orderIndex) return;
            _queue.RemoveAt(index);
            _playOrder.RemoveAt(order);
            if (order < _orderIndex) _orderIndex--;
            for (int i = 0; i < _playOrder.Count; i++)
                if (_playOrder[i] > index) _playOrder[i]--;
        }
        QueueEdited();
    }

    public void MoveQueueItem(int oldIndex, int newIndex)
    {
        lock (_queueLock)
        {
            int from = _playOrder.IndexOf(oldIndex);
            int to = _playOrder.IndexOf(newIndex);
            if (from < 0 || to < 0 || from == to) return;

            // Move the same occurrence in both permutations, including duplicate IDs.
            Track moved = _queue[oldIndex];
            _queue.RemoveAt(oldIndex);
            _queue.Insert(newIndex, moved);
            _playOrder.RemoveAt(from);
            for (int i = 0; i < _playOrder.Count; i++)
            {
                int index = _playOrder[i];
                if (index > oldIndex) index--;
                if (index >= newIndex) index++;
                _playOrder[i] = index;
            }
            _playOrder.Insert(to, newIndex);
            if (_orderIndex == from) _orderIndex = to;
            else if (from < _orderIndex && to >= _orderIndex) _orderIndex--;
            else if (from > _orderIndex && to <= _orderIndex) _orderIndex++;
        }
        QueueEdited();
    }

    public void ClearUpcomingQueue()
    {
        lock (_queueLock)
        {
            int keep = _orderIndex + 1;
            if (keep >= _playOrder.Count) return;
            var remap = new int[_queue.Count];
            for (int i = 0; i < keep; i++) remap[_playOrder[i]] = 1;
            int count = 0;
            for (int i = 0; i < remap.Length; i++)
            {
                if (remap[i] == 0) continue;
                _queue[count] = _queue[i];
                remap[i] = count++;
            }
            _queue.RemoveRange(count, _queue.Count - count);
            _playOrder.RemoveRange(keep, _playOrder.Count - keep);
            for (int i = 0; i < keep; i++) _playOrder[i] = remap[_playOrder[i]];
        }
        QueueEdited();
    }

    private void QueueEdited()
    {
        _preloadedTrack = null;
        _preloadTriggeredForTrackId = null;
        _crossfadeAttemptedForTrackId = null;
        QueueChanged?.Invoke(this, EventArgs.Empty);
        RequestSaveState();
    }
}
