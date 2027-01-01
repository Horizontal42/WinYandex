namespace YMusic.WinUI.Services;

internal static class PlaybackOrder
{
    // Keep as much back navigation in an endless station as in the player's history.
    internal const int WaveHistoryLimit = 100;

    internal static int FirstAvailable(List<int> order, Predicate<int> available) =>
        order.FindIndex(available);

    // Remove only played occurrences, even if shuffle or a queue edit changed their
    // physical order. Preserve the relative order of both remaining lists.
    internal static void TrimWaveHistory<T>(List<T> queue, List<int> order, ref int current)
    {
        int remove = current - WaveHistoryLimit;
        if (remove <= 0) return;

        var remap = new int[queue.Count];
        for (int i = 0; i < remove; i++) remap[order[i]] = -1;

        int keep = 0;
        for (int i = 0; i < queue.Count; i++)
        {
            if (remap[i] < 0) continue;
            remap[i] = keep;
            queue[keep++] = queue[i];
        }

        queue.RemoveRange(keep, queue.Count - keep);
        order.RemoveRange(0, remove);
        for (int i = 0; i < order.Count; i++) order[i] = remap[order[i]];
        current -= remove;
    }
}
