using YMusic.WinUI.Models;
using YMusic.WinUI.Services;
using YMusic.WinUI.Services.Implementations;

int passed = 0;
void Check(bool ok, string description)
{
    if (!ok) throw new InvalidOperationException(description);
    passed++;
}

List<int>[] permutations =
[
    [0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]
];
foreach (var order in permutations)
    Check(PlaybackOrder.FirstAvailable(order, _ => true) == 0, $"Start shuffle at the front of {string.Join(",", order)}");
Check(PlaybackOrder.FirstAvailable([2, 0, 1], i => i != 2) == 1, "Skip unavailable first track");
Check(PlaybackOrder.FirstAvailable([2, 0, 1], _ => false) == -1, "No available tracks");

var queue = Enumerable.Range(0, 10).ToList();
var playOrder = queue.ToList();
int current = 0;
for (int step = 1; step <= 996; step++)
{
    current++;
    if (playOrder.Count - current > 4) continue;
    PlaybackOrder.TrimWaveHistory(queue, playOrder, ref current);
    playOrder.AddRange(Enumerable.Range(queue.Count, 10));
    queue.AddRange(Enumerable.Range(queue[^1] + 1, 10));
}
Check(current == PlaybackOrder.WaveHistoryLimit && queue.Count == current + 14, "Bounded history with 13 upcoming tracks");
Check(queue[playOrder[current]] == 996 && queue[playOrder[current - 1]] == 995 &&
    queue[playOrder[current + 1]] == 997, "Preserve previous, current and next");

var tracks = Enumerable.Range(0, 155).Select(i => new Track((i % 3).ToString())).ToList();
var mixed = Enumerable.Range(0, tracks.Count).OrderBy(i => i * 19 % tracks.Count).ToList();
current = 135;
var expected = mixed.Skip(current - PlaybackOrder.WaveHistoryLimit).Select(i => tracks[i]).ToList();
PlaybackOrder.TrimWaveHistory(tracks, mixed, ref current);
Check(mixed.Count == expected.Count && mixed.Select((q, i) => ReferenceEquals(tracks[q], expected[i])).All(x => x),
    "Preserve shuffled duplicate occurrences");

var dir = Directory.CreateTempSubdirectory("WinYandexPlayback-");
var storage = new PlaybackStateStorageService(dir.FullName);
try
{
    var track = tracks[mixed[current]];
    var state = new PlaybackSessionState
    {
        Queue = tracks, PlayOrder = mixed, CurrentTrack = track, OrderIndex = current, PositionSeconds = 12
    };
    storage.SavePlaybackState(state);
    string full = Path.Combine(dir.FullName, "playback_state.json");
    string checkpoint = Path.Combine(dir.FullName, "playback_position.json");
    string original = File.ReadAllText(full);
    storage.SavePlaybackPosition(track.Id, current, 37.5);
    Check(storage.LoadPlaybackState()?.PositionSeconds == 37.5 && File.ReadAllText(full) == original,
        "Resume using a position-only checkpoint");
    storage.SavePlaybackPosition(track.Id, current + 1, 80);
    Check(storage.LoadPlaybackState()?.PositionSeconds == 12, "Ignore a different occurrence");
    storage.SavePlaybackPosition("other", current, 80);
    Check(storage.LoadPlaybackState()?.PositionSeconds == 12, "Ignore a different track");
    File.WriteAllText(checkpoint, "{");
    Check(storage.LoadPlaybackState()?.Queue.Count == tracks.Count, "Ignore a damaged checkpoint");
    storage.SavePlaybackPosition(track.Id, current, 40);
    storage.SavePlaybackState(state);
    Check(!File.Exists(checkpoint) && storage.LoadPlaybackState()?.PositionSeconds == 12, "Full save supersedes position");
    storage.SavePlaybackPosition(track.Id, current, 44);
    storage.ClearPlaybackState();
    Check(!File.Exists(full) && !File.Exists(checkpoint), "Clear both saves");
}
finally
{
    storage.ClearPlaybackState();
    dir.Delete();
}
Console.WriteLine($"{passed} playback checks passed.");

// Only track identity is needed here. Keep this CLI independent of the WinUI model's UI bindings.
namespace YMusic.WinUI.Models
{
    public sealed record Track(string Id);
}
