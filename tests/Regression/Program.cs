using System.Net;
using System.Text.Json;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Implementations;
using YMusic.WinUI.Services.Interfaces;
using YMusic.WinUI.ViewModels;

int passed = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException($"FAILED: {name}");
    Console.WriteLine($"PASS: {name}");
    passed++;
}

var server = new FakeLibrary();
using var client = new HttpClient(server);
var credentials = new MemoryAccount { Marker = "mock-a", UserId = "42" };
using var api = new YandexMusicService(credentials, client);
var temp = Directory.CreateTempSubdirectory("WinYandex-Regression-");
try
{
    var file = Path.Combine(temp.FullName, "settings.json");
    using (var settings = new SettingsService(api, temp.FullName))
    {
        Directory.CreateDirectory(file);
        Check(settings.LoudnessTargetLufs == -14, "Default loudness target");
        settings.LoudnessTargetLufs = -31;
        Check(settings.LoudnessTargetLufs == -24, "Loudness lower bound");
        settings.LoudnessTargetLufs = -1;
        Check(settings.LoudnessTargetLufs == -6, "Loudness upper bound");
        settings.LoudnessTargetLufs = double.NaN;
        Check(settings.LoudnessTargetLufs == -14, "Non-finite loudness falls back to default");

        // The directory blocks the final rename. Retry without changing the settings.
        settings.PreferredQuality = AudioQualityPreference.Mp3Preferred;
        settings.Flush();
        Check(!File.Exists(file), "Blocked save cannot replace a directory");
        Directory.Delete(file);
        settings.Flush();
        Check(JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file))?.PreferredQuality ==
            AudioQualityPreference.Mp3Preferred, "A failed save can be retried");
        settings.LoudnessTargetLufs = -16.28;
    }
    using var restored = new SettingsService(api, temp.FullName);
    Check(restored.LoudnessTargetLufs == -16.3, "Disposal flushes the rounded loudness target");
    Check(restored.PreferredQuality == api.PreferredQuality, "Restored quality is applied to playback");
}
finally
{
    temp.Delete(recursive: true);
}

await api.EnsureLikedTracksLoadedAsync();
await api.EnsureLikedTracksLoadedAsync();
Check(server.LikeReads == 1, "Successful likes load is reused");
Check(api.IsTrackLiked("73") && api.IsTrackLiked("74:2"), "Nested library with numeric and composite IDs");
await api.EnsureDislikedTracksLoadedAsync();
Check(api.IsTrackDisliked("57"), "Direct dislikes list with a composite ID");
Check(client.DefaultRequestHeaders.Authorization == null && !client.DefaultRequestHeaders.Contains("X-Yandex-Music-Client") && server.Requests.All(x => x.Token == "mock-a"),
    "Authorization and client headers are scoped to individual requests");

credentials.SaveToken("mock-b", "43");
api.SetOAuthToken("mock-b");
Check(!api.IsTrackLiked("73") && !api.IsTrackDisliked("57"), "Switching accounts clears preferences");
await api.EnsureLikedTracksLoadedAsync();
Check(server.Requests.Last() == ("/users/43/likes/tracks", "mock-b") && api.IsTrackLiked("82"),
    "The next account loads its own library with its own token");
Check(server.Requests.Count == 3, "No unexpected network operations");

// These sort modes never consult the on-disk audio cache.
var filter = new TrackListFilter(null!, new DummySync());
var target = new BulkObservableCollection<Track>();
List<Track> source = [new() { Id = "1", Title = "Zebra" }, new() { Id = "2", Title = null! },
                      new() { Id = "3", Title = "Ant" }];
int callbacks = 0;
await filter.ApplyAsync(source, target, "zeb", 0, false, () => callbacks++);
Check(target.Count == 1 && target[0].Id == "1" && callbacks == 1, "Null-safe search with one completion callback");
await filter.ApplyAsync(source, target, "", 1, false);
Check(target.Select(t => t.Id).SequenceEqual(["2", "3", "1"]), "Sort titles with missing metadata");
var delayed = filter.ApplyAsync(source, target, "zeb", 0, true, () => callbacks++);
await filter.ApplyAsync(source, target, "ant", 0, false, () => callbacks++);
await delayed;
Check(target.Count == 1 && target[0].Id == "3" && callbacks == 2, "A stale filter cannot replace a newer result");
Console.WriteLine($"{passed} regression checks passed.");

internal sealed class FakeLibrary : HttpMessageHandler
{
    public List<(string Path, string? Token)> Requests { get; } = new();
    public int LikeReads => Requests.Count(x => x.Path.EndsWith("/likes/tracks", StringComparison.Ordinal));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string path = request.RequestUri!.AbsolutePath;
        Requests.Add((path, request.Headers.Authorization?.Parameter));
        string json = path switch
        {
            "/users/42/likes/tracks" => """{"result":{"library":{"tracks":[{"id":73},{"id":"74:2"}]}}}""",
            "/users/42/dislikes/tracks" => """{"result":{"tracks":[{"id":"57:1"}]}}""",
            "/users/43/likes/tracks" => """{"result":[{"id":"82"}]}""",
            _ => throw new InvalidOperationException(path)
        };
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
    }
}
