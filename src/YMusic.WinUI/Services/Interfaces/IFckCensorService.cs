#nullable enable

using YMusic.WinUI.Models;

namespace YMusic.WinUI.Services.Interfaces;

public sealed class TrackSpoof
{
    public string? Title { get; set; }
    public string? Version { get; set; }
    public long? DurationMs { get; set; }
    public string? CoverUri { get; set; }
    public List<Artist>? Artists { get; set; }
    public List<long>? AlbumIds { get; set; }
    public List<Album>? Albums { get; set; }
    public bool IsVirtual { get; set; }

    public bool HasAnyMetadata =>
        !string.IsNullOrWhiteSpace(Title) ||
        !string.IsNullOrWhiteSpace(Version) ||
        (DurationMs.HasValue && DurationMs.Value > 0) ||
        !string.IsNullOrWhiteSpace(CoverUri) ||
        (Artists != null && Artists.Count > 0) ||
        (AlbumIds != null && AlbumIds.Count > 0) ||
        (Albums != null && Albums.Count > 0) ||
        IsVirtual;
}

public sealed class AlbumSpoof
{
    public string? Title { get; set; }
    public string? CoverUri { get; set; }
    public List<Artist>? Artists { get; set; }
    public string? ReleaseDate { get; set; }
    public bool IsVirtual { get; set; }
    public List<List<long>> Volumes { get; set; } = new();
}

public sealed class ArtistInsertion
{
    public List<ArtistTrackInsertion> Tracks { get; set; } = new();
}

public sealed class ArtistTrackInsertion
{
    public string ReleaseId { get; set; } = string.Empty;
    public int Index { get; set; }
}

public interface IFckCensorService
{
    Task InitializeAsync();

    int RemoteReplacementCount { get; }
    int LocalReplacementCount { get; }
    int ExceptionsCount { get; }

    bool IsReplaced(string trackId);
    bool HasLocalOverride(string trackId);
    string? GetReplacementUrl(string trackId);
    string? GetLocalTrackFilePath(string trackId);
    TrackSpoof? GetTrackSpoof(string trackId);
    TrackSpoof? GetLocalTrackSpoof(string trackId);
    AlbumSpoof? GetAlbumSpoof(long albumId);
    ArtistInsertion? GetArtistInsertions(long artistId);

    Task<bool> ReplaceTrackWithFileAsync(string trackId, string sourceFilePath);
    Task<bool> ReplaceTrackAsync(string trackId, string? sourceFilePath, TrackSpoof? localSpoof);
    Task<bool> RemoveReplacementAsync(string trackId);
    Task ClearLocalDatabaseAsync();
    Task<bool> ReportCensorshipAsync(string trackId, bool replaced = false);
    bool IsReported(string trackId);

    event EventHandler<string>? TrackReplacementChanged;
}
