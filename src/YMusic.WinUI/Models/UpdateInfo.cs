#nullable enable

using System;

namespace YMusic.WinUI.Models;

public enum UpdateCheckStatus { Failed, Canceled, Current, Available }

public sealed class UpdateInfo
{
    public UpdateCheckStatus Status { get; set; }
    public bool IsUpdateAvailable => Status == UpdateCheckStatus.Available;
    public string CurrentVersion { get; set; } = string.Empty;
    public string LatestVersion { get; set; } = string.Empty;
    public string ReleaseName { get; set; } = string.Empty;
    public string ReleaseNotes { get; set; } = string.Empty;
    public string ReleaseNotesRu { get; set; } = string.Empty;
    public string? DownloadUrl { get; set; }
    public string? AssetName { get; set; }
    public long FileSizeBytes { get; set; }
    public DateTime? PublishedAt { get; set; }
    public string HtmlUrl { get; set; } = "https://github.com/pixiemays/WinYandex/releases/latest";
    public string? ExpectedSha256 { get; set; }
    public string? ChecksumAssetUrl { get; set; }

    public bool IsVelopackUpdate { get; set; }
    public bool IsDeltaUpdate { get; set; }
    public bool IsReadyToInstall { get; set; }
    public long DownloadSizeBytes { get; set; }

    public bool CanApplyOnExit(string mode, string skippedVersion, string? approvedVersion) =>
        IsVelopackUpdate && IsReadyToInstall && IsUpdateAvailable &&
        !string.IsNullOrWhiteSpace(LatestVersion) &&
        !string.Equals(LatestVersion, skippedVersion, StringComparison.OrdinalIgnoreCase) &&
        (string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(LatestVersion, approvedVersion, StringComparison.OrdinalIgnoreCase));

    public string GetReleaseNotes(bool isRussian)
    {
        if (isRussian && !string.IsNullOrWhiteSpace(ReleaseNotesRu))
        {
            return ReleaseNotesRu;
        }

        if (!string.IsNullOrWhiteSpace(ReleaseNotes))
        {
            return ReleaseNotes;
        }

        return isRussian ? "Улучшения стабильности и исправления ошибок." : "Bug fixes and improvements.";
    }
}
