#nullable enable

using System.Text.Json;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Interfaces;

namespace YMusic.WinUI.Services.Implementations;

public sealed class PlaybackStateStorageService : IPlaybackStateStorageService
{
    private readonly string _filePath;
    private readonly string _positionPath;
    private sealed record PositionCheckpoint(string TrackId, int OrderIndex, double Seconds);
    private readonly object _lock = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    public PlaybackStateStorageService() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YMusic"))
    {
    }

    internal PlaybackStateStorageService(string dir)
    {
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "playback_state.json");
        _positionPath = Path.Combine(dir, "playback_position.json");
    }

    public PlaybackSessionState? LoadPlaybackState()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_filePath))
                {
                    return null;
                }

                string json = File.ReadAllText(_filePath);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return null;
                }

                var state = JsonSerializer.Deserialize<PlaybackSessionState>(json, JsonOptions);
                if (state?.CurrentTrack != null && File.Exists(_positionPath))
                {
                    try
                    {
                        var checkpoint = JsonSerializer.Deserialize<PositionCheckpoint>(File.ReadAllText(_positionPath));
                        if (checkpoint != null && checkpoint.TrackId == state.CurrentTrack.Id &&
                            checkpoint.OrderIndex == state.OrderIndex && checkpoint.Seconds >= 0 &&
                            checkpoint.Seconds < TimeSpan.MaxValue.TotalSeconds)
                            state.PositionSeconds = checkpoint.Seconds;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                    {
                        // A damaged checkpoint must not discard the queue or its last full position.
                        System.Diagnostics.Debug.WriteLine($"[PlaybackStateStorage] Invalid position: {ex.Message}");
                    }
                }
                return state;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PlaybackStateStorage] Failed to load state: {ex.Message}");
                return null;
            }
        }
    }

    public void SavePlaybackState(PlaybackSessionState state)
    {
        lock (_lock)
        {
            try
            {
                string json = JsonSerializer.Serialize(state, JsonOptions);
                string tempPath = _filePath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Delete(_positionPath);
                File.Move(tempPath, _filePath, overwrite: true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PlaybackStateStorage] Failed to save state: {ex.Message}");
            }
        }
    }

    public void SavePlaybackPosition(string trackId, int orderIndex, double positionSeconds)
    {
        lock (_lock)
        {
            try
            {
                var checkpoint = new PositionCheckpoint(trackId, orderIndex, positionSeconds);
                string tempPath = _positionPath + ".tmp";
                File.WriteAllText(tempPath, JsonSerializer.Serialize(checkpoint));
                File.Move(tempPath, _positionPath, overwrite: true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PlaybackStateStorage] Failed to save position: {ex.Message}");
            }
        }
    }

    public void ClearPlaybackState()
    {
        lock (_lock)
        {
            try
            {
                File.Delete(_filePath);
                File.Delete(_positionPath);
                File.Delete(_filePath + ".tmp");
                File.Delete(_positionPath + ".tmp");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PlaybackStateStorage] Failed to clear state: {ex.Message}");
            }
        }
    }
}
