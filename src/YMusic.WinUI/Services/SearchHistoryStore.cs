#nullable enable

using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace YMusic.WinUI.Services;

internal sealed class SearchHistoryStore(string directory)
{
    private readonly object _gate = new();
    private Task _pending = Task.CompletedTask;

    // The old shared file has no owner. Never assign its contents to the first user to log in.
    private string FileName(long userId) => Path.Combine(directory, $"recent_searches_{userId}.json");

    public string[] Load(long userId)
    {
        if (userId <= 0) return [];
        Flush();
        try
        {
            var path = FileName(userId);
            if (File.Exists(path))
            {
                var history = JsonSerializer.Deserialize<string[]>(File.ReadAllText(path));
                return history?.Where(q => !string.IsNullOrWhiteSpace(q)).Take(15).ToArray() ?? [];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Debug.WriteLine($"Search history read failed: {ex.GetType().Name}");
        }
        return [];
    }

    public Task SaveAsync(long userId, IEnumerable<string> queries)
    {
        if (userId <= 0) return Task.CompletedTask;
        string[] snapshot = queries.Take(15).ToArray();
        lock (_gate)
        {
            return _pending = _pending.ContinueWith(_ => Save(userId, snapshot), TaskScheduler.Default);
        }
    }

    public void Flush()
    {
        Task writes;
        lock (_gate) writes = _pending;
        writes.GetAwaiter().GetResult();
    }

    private void Save(long userId, string[] snapshot)
    {
        var path = FileName(userId);
        var temporary = path + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(temporary, JsonSerializer.Serialize(snapshot));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Search history write failed: {ex.GetType().Name}");
        }
    }
}
