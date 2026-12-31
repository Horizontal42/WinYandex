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
    public void Invalidate() => ++_revision;

    public async Task ApplyAsync(List<Track> source, BulkObservableCollection<Track> target,
        string text, int sort, bool debounce)
    {
        int revision = ++_revision;
        if (debounce)
        {
            await Task.Delay(200);
            if (revision != _revision) return;
        }
        var query = text.Trim();
        if (query.Length == 0 && sort == 0)
        {
            target.ReplaceAll(source);
        }
        else
        {
            var snapshot = source.ToArray();
            var result = await Task.Run(() =>
            {
                IEnumerable<Track> items = snapshot;
                if (query.Length != 0)
                    items = items.Where(t => t.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || t.ArtistNames.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || t.AlbumTitle.Contains(query, StringComparison.OrdinalIgnoreCase));
                var comparer = StringComparer.CurrentCultureIgnoreCase;
                return (sort switch
                {
                    1 => items.OrderBy(t => t.Title, comparer),
                    2 => items.OrderByDescending(t => t.Title, comparer),
                    3 => items.OrderBy(t => t.ArtistNames, comparer),
                    4 => items.OrderByDescending(t => t.ArtistNames, comparer),
                    5 => items.OrderBy(t => t.DurationMs),
                    6 => items.OrderByDescending(t => t.DurationMs),
                    7 => items.OrderByDescending(t => cache.IsTrackCached(t.Id)),
                    _ => items
                }).ToList();
            });
            if (revision != _revision) return;
            target.ReplaceAll(result);
        }
        playback.Sync(target);
    }
}
