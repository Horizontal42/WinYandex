using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using YMusic.WinUI.Models;

namespace YMusic.WinUI.Services;

internal static class StreamFileInfo
{
    // The signing key and client header must match.
    internal const string Client = "YandexMusicDesktopAppWindows/5.95.0";
    private const string SignKey = "kzqU4XhfCaY6B6JTHODeq5";
    private static readonly byte[] SignKeyBytes = Encoding.UTF8.GetBytes(SignKey);

    internal static string CreateQuery(string trackId, AudioQualityPreference preference, long timestamp)
    {
        (string quality, string codecs, string transports) = preference switch
        {
            AudioQualityPreference.LowQuality => ("lq", "aac,mp3", "raw"),
            AudioQualityPreference.AacPreferred => ("hq", "aac", "raw"),
            AudioQualityPreference.Mp3Preferred => ("hq", "mp3", "raw"),
            AudioQualityPreference.Lossless => ("lossless", "flac,flac-mp4,aac-mp4,aac,he-aac,mp3", "raw,encraw"),
            _ => ("hq", "mp3,aac", "raw")
        };

        string ts = timestamp.ToString(CultureInfo.InvariantCulture);
        string message = ts + trackId + quality + codecs.Replace(",", "") + transports.Replace(",", "");
        byte[] hash = HMACSHA256.HashData(SignKeyBytes, Encoding.UTF8.GetBytes(message));
        string sign = Convert.ToBase64String(hash).TrimEnd('=');
        return $"ts={ts}&trackId={Uri.EscapeDataString(trackId)}&quality={quality}" +
            $"&codecs={Uri.EscapeDataString(codecs)}&transports={Uri.EscapeDataString(transports)}&sign={Uri.EscapeDataString(sign)}";
    }

    internal static (string? Url, StreamAudioQuality? Quality) Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var result = document.RootElement;
        if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("result", out var wrapped))
        {
            result = wrapped;
        }

        if (result.ValueKind != JsonValueKind.Object ||
            (!result.TryGetProperty("fileInfo", out var info) &&
             !result.TryGetProperty("downloadInfo", out info)) ||
            info.ValueKind != JsonValueKind.Object)
        {
            return (null, null);
        }

        string transport = "raw";
        if (info.TryGetProperty("transport", out var transportElem))
        {
            if (transportElem.ValueKind != JsonValueKind.String)
            {
                return (null, null);
            }

            string? rawTransport = transportElem.GetString();
            if (string.Equals(rawTransport, "raw", StringComparison.OrdinalIgnoreCase))
            {
                transport = "raw";
            }
            else if (string.Equals(rawTransport, "encraw", StringComparison.OrdinalIgnoreCase))
            {
                transport = "encraw";
            }
            else
            {
                return (null, null);
            }
        }

        string? encryptionKey = null;
        if (info.TryGetProperty("key", out var keyElem) && keyElem.ValueKind != JsonValueKind.Null)
        {
            if (keyElem.ValueKind != JsonValueKind.String)
            {
                return (null, null);
            }

            encryptionKey = keyElem.GetString();
        }

        if (transport == "encraw")
        {
            if (!StreamDecryptor.TryParseKey(encryptionKey, out _))
            {
                return (null, null);
            }
        }
        else if (!string.IsNullOrEmpty(encryptionKey))
        {
            // Unexpected encryption key on an unencrypted transport.
            return (null, null);
        }

        string? url = info.TryGetProperty("url", out var direct) && direct.ValueKind == JsonValueKind.String
            ? direct.GetString() : null;
        if (!IsHttpUrl(url) && info.TryGetProperty("urls", out var urls) && urls.ValueKind == JsonValueKind.Array)
        {
            url = urls.EnumerateArray()
                .Where(x => x.ValueKind == JsonValueKind.String)
                .Select(x => x.GetString()).FirstOrDefault(IsHttpUrl);
        }
        if (!IsHttpUrl(url))
        {
            return (null, null);
        }

        int bitrate = 0;
        if (info.TryGetProperty("bitrate", out var value))
        {
            if (value.ValueKind == JsonValueKind.Number)
                value.TryGetInt32(out bitrate);
            else if (value.ValueKind == JsonValueKind.String)
                int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out bitrate);
        }

        return (url, new StreamAudioQuality
        {
            Codec = info.TryGetProperty("codec", out var codec) && codec.ValueKind == JsonValueKind.String
                ? codec.GetString() ?? "" : "",
            BitrateInKbps = bitrate,
            Transport = transport,
            Key = transport == "encraw" ? encryptionKey : null
        });
    }

    private static bool IsHttpUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
}
