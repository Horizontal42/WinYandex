#nullable enable

namespace YMusic.WinUI.Models;

public enum AudioQualityPreference
{
    AacPreferred = 0,
    Mp3Preferred = 1,
    HighestBitrate = 2,
    LowQuality = 3,
    Lossless = 4
}

public sealed class StreamAudioQuality
{
    public string Codec { get; set; } = string.Empty;
    public int BitrateInKbps { get; set; }
    public string Transport { get; set; } = "raw";
    public string? Key { get; set; }
    public bool IsReplacement { get; set; }
    public bool IsLocalFile { get; set; }
    public bool IsCached { get; set; }

    public bool IsEncrypted =>
        string.Equals(Transport, "encraw", StringComparison.OrdinalIgnoreCase) ||
        !string.IsNullOrEmpty(Key);

    public bool IsLossless =>
        Codec.StartsWith("flac", StringComparison.OrdinalIgnoreCase);

    public bool IsLowQuality =>
        !IsLossless && BitrateInKbps > 0 && BitrateInKbps <= 128;

    public string DisplayText
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Codec))
            {
                return string.Empty;
            }

            string codecUpper = Codec.ToUpperInvariant();
            string bitratePart = BitrateInKbps > 0 ? $" • {BitrateInKbps} kbps" : string.Empty;
            string cachedPart = IsCached ? " (Cached)" : string.Empty;
            return $"{codecUpper}{bitratePart}{cachedPart}";
        }
    }

    public string BadgeText
    {
        get
        {
            if (IsReplacement) return IsLocalFile ? "FILE" : "WEB";
            if (string.IsNullOrWhiteSpace(Codec)) return "—";
            if (IsLossless) return "FLAC";
            if (BitrateInKbps > 0 && BitrateInKbps <= 128) return "LQ";
            if (Codec.Contains("aac", StringComparison.OrdinalIgnoreCase)) return "AAC";
            if (BitrateInKbps >= 320) return "320k";
            if (BitrateInKbps > 0) return $"{BitrateInKbps}k";
            return Codec.ToUpperInvariant();
        }
    }

    public StreamAudioQuality CloneDecrypted(bool isCached) => new()
    {
        Codec = Codec,
        BitrateInKbps = BitrateInKbps,
        Transport = "raw",
        Key = null,
        IsReplacement = IsReplacement,
        IsLocalFile = IsLocalFile,
        IsCached = isCached
    };
}
