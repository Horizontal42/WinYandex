#nullable enable

namespace YMusic.WinUI.Models;

public enum AudioQualityPreference
{
    Lossless,
    AacPreferred,
    Mp3Preferred,
    HighestBitrate
}

public sealed class StreamAudioQuality
{
    public string Codec { get; set; } = string.Empty;
    public int BitrateInKbps { get; set; }
    public bool IsReplacement { get; set; }
    public bool IsLocalFile { get; set; }
    public bool IsCached { get; set; }

    public string DisplayText
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Codec)) return string.Empty;
            if (Codec.StartsWith("flac", StringComparison.OrdinalIgnoreCase))
            {
                return $"FLAC • Lossless{(IsCached ? " (Cached)" : string.Empty)}";
            }
            return $"{Codec.ToUpperInvariant()} • {BitrateInKbps} kbps{(IsCached ? " (Cached)" : string.Empty)}";
        }
    }

    public string BadgeText
    {
        get
        {
            if (IsReplacement) return IsLocalFile ? "FILE" : "WEB";
            if (string.IsNullOrWhiteSpace(Codec)) return "—";
            if (Codec.StartsWith("flac", StringComparison.OrdinalIgnoreCase)) return "FLAC";
            if (Codec.Equals("aac", StringComparison.OrdinalIgnoreCase) || Codec.Equals("he-aac", StringComparison.OrdinalIgnoreCase))
            {
                return BitrateInKbps > 0 ? $"AAC {BitrateInKbps}k" : "AAC";
            }
            if (BitrateInKbps >= 320) return "320k";
            return $"{BitrateInKbps}k";
        }
    }
}
