using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI.ViewModels;

public sealed class TrackSortLabels(ILocalizationService? loc)
{
    public string Label => loc?["Sort_Label"] ?? string.Empty;
    public string Default => loc?["Sort_Default"] ?? string.Empty;
    public string TitleAsc => loc?["Sort_TitleAsc"] ?? string.Empty;
    public string TitleDesc => loc?["Sort_TitleDesc"] ?? string.Empty;
    public string ArtistAsc => loc?["Sort_ArtistAsc"] ?? string.Empty;
    public string ArtistDesc => loc?["Sort_ArtistDesc"] ?? string.Empty;
    public string Short => loc?["Sort_Short"] ?? string.Empty;
    public string Long => loc?["Sort_Long"] ?? string.Empty;
    public string Cached => loc?["Sort_Cached"] ?? string.Empty;
}

// The source list is owned by the UI. Only immutable snapshots go to the worker.
internal sealed class TrackListFilter(IAudioCacheService cache, ITrackPlaybackCoordinator playback)
{
    private int _revision;
    public void Invalidate() => Interlocked.Increment(ref _revision);

    public async Task ApplyAsync(List<Track> source, BulkObservableCollection<Track> target,
        string? text, int sort, bool debounce, Action? onApplied = null)
    {
        int revision = Interlocked.Increment(ref _revision);
        try
        {
            if (debounce)
            {
                await Task.Delay(200);
                if (revision != Volatile.Read(ref _revision)) return;
            }

            var query = (text ?? string.Empty).Trim();
            if (query.Length == 0 && sort == 0)
            {
                var snapshot = source.ToArray();
                RunOnUi(() =>
                {
                    if (revision != Volatile.Read(ref _revision)) return;
                    target.ReplaceAll(snapshot);
                    playback.Sync(target);
                    onApplied?.Invoke();
                });
                return;
            }

            var workSnapshot = source.ToArray();
            var result = await Task.Run(() =>
            {
                IEnumerable<Track> items = workSnapshot;
                if (query.Length != 0)
                {
                    items = items.Where(t =>
                        t != null && (
                            (t.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                            || (t.ArtistNames?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                            || (t.AlbumTitle?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)));
                }
                var comparer = StringComparer.CurrentCultureIgnoreCase;
                return (sort switch
                {
                    1 => items.OrderBy(t => t?.Title ?? string.Empty, comparer),
                    2 => items.OrderByDescending(t => t?.Title ?? string.Empty, comparer),
                    3 => items.OrderBy(t => t?.ArtistNames ?? string.Empty, comparer),
                    4 => items.OrderByDescending(t => t?.ArtistNames ?? string.Empty, comparer),
                    5 => items.OrderBy(t => t?.DurationMs ?? 0),
                    6 => items.OrderByDescending(t => t?.DurationMs ?? 0),
                    7 => items.OrderByDescending(t => t != null && !string.IsNullOrEmpty(t.Id) && cache.IsTrackCached(t.Id)),
                    _ => items
                }).ToList();
            }).ConfigureAwait(false);

            RunOnUi(() =>
            {
                if (revision != Volatile.Read(ref _revision)) return;
                target.ReplaceAll(result);
                playback.Sync(target);
                onApplied?.Invoke();
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TrackListFilter] ApplyAsync failed: {ex}");
        }
    }

    private static void RunOnUi(Action action)
    {
        var dq = App.MainDispatcherQueue;
        if (dq == null || dq.HasThreadAccess)
        {
            action();
        }
        else
        {
            dq.TryEnqueue(() => action());
        }
    }
}
