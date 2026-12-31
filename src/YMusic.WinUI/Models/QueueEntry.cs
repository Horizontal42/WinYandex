namespace YMusic.WinUI.Models;

// Index is in Queue, even when the displayed playback order is shuffled.
public sealed record QueueEntry(int Index, Track Track);
