#nullable enable

using System.Text.Json.Serialization;

namespace YMusic.WinUI.Models;

public sealed class RotorStationResult
{
    [JsonPropertyName("radioIsAvailable")]
    public bool RadioIsAvailable { get; set; }

    [JsonPropertyName("radioSessionId")]
    public string? RadioSessionId { get; set; }

    [JsonPropertyName("id")]
    public RotorStationId? Id { get; set; }

    [JsonPropertyName("sequence")]
    public List<RotorTrackItem>? Sequence { get; set; }

    [JsonPropertyName("batchId")]
    public string? BatchId { get; set; }
}

public sealed class RotorStationId
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("tag")]
    public string Tag { get; set; } = string.Empty;
}

public sealed class RotorTrackItem
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("track")]
    public Track? Track { get; set; }

    [JsonPropertyName("liked")]
    public bool Liked { get; set; }
}

public sealed class RotorFeedbackRequest
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("timestamp")]
    public string Timestamp { get; set; } = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");

    [JsonPropertyName("trackId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TrackId { get; set; }

    [JsonPropertyName("totalPlayedSeconds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TotalPlayedSeconds { get; set; }

    [JsonPropertyName("from")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? From { get; set; }
}

public sealed class RotorSessionNewRequest
{
    [JsonPropertyName("seeds")]
    public List<string> Seeds { get; set; } = new();

    [JsonPropertyName("includeTracksInResponse")]
    public bool IncludeTracksInResponse { get; set; } = true;

    [JsonPropertyName("interactive")]
    public bool Interactive { get; set; } = true;
}

public sealed class RotorSessionTracksRequest
{
    [JsonPropertyName("queue")]
    public List<string> Queue { get; set; } = new();
}

public sealed class RotorSessionFeedbackRequest
{
    [JsonPropertyName("batchId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BatchId { get; set; }

    [JsonPropertyName("event")]
    public RotorFeedbackRequest Event { get; set; } = new();
}

public sealed partial class WavePreset : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    public string Id { get; set; } = string.Empty;

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private string _title = string.Empty;

    public string StationType { get; set; } = "user";
    public string StationTag { get; set; } = "onyourwave";
    public string Glyph { get; set; } = "\uE93E";

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private string _description = string.Empty;

    public string GradientStart { get; set; } = "#FF1361";
    public string GradientEnd { get; set; } = "#FFF800";

    public string Category { get; set; } = "diversity";
    public List<string> Seeds { get; set; } = new();

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private bool _isSelected;
}
