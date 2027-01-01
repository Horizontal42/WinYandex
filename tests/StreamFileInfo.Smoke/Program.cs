using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services;

int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    checks++;
}

static string ComputeExpectedSign(long ts, string trackId, string quality, string codecs, string transports)
{
    byte[] key = Encoding.UTF8.GetBytes("kzqU4XhfCaY6B6JTHODeq5");
    string message = $"{ts}{trackId}{quality}{codecs.Replace(",", "")}{transports.Replace(",", "")}";
    return Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(message))).TrimEnd('=');
}

// --- 1. Query generation & HMAC-SHA256 signing for hq, lq, lossless ---
var query = StreamFileInfo.CreateQuery("12345:678", AudioQualityPreference.Mp3Preferred, 1700000000);
// Independent HMAC-SHA256 vector generated with Node.js crypto.
Check(query == "ts=1700000000&trackId=12345%3A678&quality=hq&codecs=mp3&transports=raw&sign=tJ3Z93Uy67JSUvBlaCp7JYxlgVLfNQLX%2BXJ7H1EIWTg", "Signed HQ MP3 query");
Check(StreamFileInfo.CreateQuery("1", AudioQualityPreference.AacPreferred, 1).Contains("quality=hq&codecs=aac&transports=raw&"), "AAC preference query");
Check(StreamFileInfo.CreateQuery("1", AudioQualityPreference.HighestBitrate, 1).Contains("quality=hq&codecs=mp3%2Caac&transports=raw&"), "Highest bitrate codecs");

var lqQuery = StreamFileInfo.CreateQuery("12345:678", AudioQualityPreference.LowQuality, 1700000000);
string expectedLqSign = Uri.EscapeDataString(ComputeExpectedSign(1700000000, "12345:678", "lq", "aac,mp3", "raw"));
Check(lqQuery == $"ts=1700000000&trackId=12345%3A678&quality=lq&codecs=aac%2Cmp3&transports=raw&sign={expectedLqSign}", "Signed LQ query");

var losslessQuery = StreamFileInfo.CreateQuery("12345:678", AudioQualityPreference.Lossless, 1700000000);
string expectedLosslessSign = Uri.EscapeDataString(ComputeExpectedSign(1700000000, "12345:678", "lossless", "flac,flac-mp4,aac-mp4,aac,he-aac,mp3", "raw,encraw"));
Check(losslessQuery == $"ts=1700000000&trackId=12345%3A678&quality=lossless&codecs=flac%2Cflac-mp4%2Caac-mp4%2Caac%2Che-aac%2Cmp3&transports=raw%2Cencraw&sign={expectedLosslessSign}", "Signed Lossless query with raw,encraw");

// --- 2. StreamFileInfo.Parse for raw & encraw responses + badges ---
var modern = StreamFileInfo.Parse("""{"result":{"fileInfo":{"url":"https://cdn.example/song","codec":"mp3","bitrate":320,"transport":"raw"}}}""");
Check(modern.Url == "https://cdn.example/song" && modern.Quality?.BitrateInKbps == 320 && modern.Quality.Codec == "mp3" && !modern.Quality.IsEncrypted && modern.Quality.BadgeText == "320k", "V2 raw MP3 fileInfo");

var legacy = StreamFileInfo.Parse("""{"result":{"downloadInfo":{"urls":["https://cdn.example/old"],"codec":"aac","bitrate":"192","transport":"raw"}}}""");
Check(legacy.Url == "https://cdn.example/old" && legacy.Quality?.BitrateInKbps == 192 && legacy.Quality.BadgeText == "AAC", "Legacy downloadInfo");

Check(StreamFileInfo.Parse("""{"fileInfo":{"url":"https://cdn.example/direct"}}""").Url != null, "Unwrapped response");
Check(StreamFileInfo.Parse("""{"result":{"fileInfo":{"url":"invalid","urls":[null,"file:///local","https://cdn.example/fallback"]}}}""").Url == "https://cdn.example/fallback", "Alternate valid URL");

var rawFlac = StreamFileInfo.Parse("""{"result":{"fileInfo":{"url":"https://cdn.example/lossless.flac","codec":"flac","bitrate":1024,"transport":"raw"}}}""");
Check(rawFlac.Url == "https://cdn.example/lossless.flac" && rawFlac.Quality != null && rawFlac.Quality.IsLossless && !rawFlac.Quality.IsEncrypted && rawFlac.Quality.Transport == "raw" && rawFlac.Quality.Key == null && rawFlac.Quality.BadgeText == "FLAC", "Raw FLAC parsing");

var encFlac = StreamFileInfo.Parse("""{"result":{"fileInfo":{"url":"https://cdn.example/enc.flac","codec":"flac","bitrate":980,"transport":"encraw","key":"00112233445566778899aabbccddeeff"}}}""");
Check(encFlac.Url == "https://cdn.example/enc.flac" && encFlac.Quality != null && encFlac.Quality.IsLossless && encFlac.Quality.IsEncrypted && encFlac.Quality.Transport == "encraw" && encFlac.Quality.Key == "00112233445566778899aabbccddeeff" && encFlac.Quality.BadgeText == "FLAC", "Encrypted FLAC encraw parsing");

var encFlacMp4 = StreamFileInfo.Parse("""{"result":{"fileInfo":{"url":"https://cdn.example/enc.mp4","codec":"flac-mp4","bitrate":0,"transport":"ENCRAW","key":"00112233445566778899AABBCCDDEEFF"}}}""");
Check(encFlacMp4.Url == "https://cdn.example/enc.mp4" && encFlacMp4.Quality != null && encFlacMp4.Quality.IsLossless && encFlacMp4.Quality.IsEncrypted && encFlacMp4.Quality.Transport == "encraw" && encFlacMp4.Quality.BadgeText == "FLAC" && encFlacMp4.Quality.DisplayText == "FLAC-MP4", "Encrypted flac-mp4 parsing & zero-bitrate DisplayText");
var decryptedClone = encFlacMp4.Quality!.CloneDecrypted(isCached: true);
Check(!decryptedClone.IsEncrypted && decryptedClone.Transport == "raw" && decryptedClone.Key == null && decryptedClone.IsCached && decryptedClone.BadgeText == "FLAC", "CloneDecrypted clears key");

var lqAac = StreamFileInfo.Parse("""{"result":{"fileInfo":{"url":"https://cdn.example/lq.aac","codec":"aac","bitrate":64,"transport":"raw"}}}""");
Check(lqAac.Quality != null && lqAac.Quality.IsLowQuality && lqAac.Quality.BadgeText == "LQ", "LQ AAC 64kbps badge");
var lqMp3 = StreamFileInfo.Parse("""{"result":{"fileInfo":{"url":"https://cdn.example/lq.mp3","codec":"mp3","bitrate":128,"transport":"raw"}}}""");
Check(lqMp3.Quality != null && lqMp3.Quality.IsLowQuality && lqMp3.Quality.BadgeText == "LQ", "LQ MP3 128kbps badge");
var hqAacMp4 = StreamFileInfo.Parse("""{"result":{"fileInfo":{"url":"https://cdn.example/hq.m4a","codec":"aac-mp4","bitrate":256,"transport":"raw"}}}""");
Check(hqAacMp4.Quality != null && !hqAacMp4.Quality.IsLowQuality && hqAacMp4.Quality.BadgeText == "AAC", "HQ aac-mp4 256kbps badge");

foreach (var json in new[]
{
    "{}", "null", "[]", "{\"result\":null}", "{\"result\":[]}",
    """{"result":{"fileInfo":null}}""",
    """{"result":{"fileInfo":{"url":"file:///local"}}}""",
    """{"result":{"fileInfo":{"url":"https://cdn.example/crypt","transport":"encraw"}}}""",
    """{"result":{"fileInfo":{"url":"https://cdn.example/crypt","transport":"encraw","key":""}}}""",
    """{"result":{"fileInfo":{"url":"https://cdn.example/crypt","transport":"encraw","key":"deadbeef"}}}""",
    """{"result":{"fileInfo":{"url":"https://cdn.example/crypt","transport":"encraw","key":"00112233445566778899aabbccddeefg"}}}""",
    """{"result":{"fileInfo":{"url":"https://cdn.example/crypt","key":"deadbeef"}}}""",
    """{"result":{"fileInfo":{"url":"https://cdn.example/crypt","transport":"raw","key":"00112233445566778899aabbccddeeff"}}}""",
    """{"result":{"fileInfo":{"url":"https://cdn.example/hls","transport":"hls"}}}""",
    """{"result":{"fileInfo":{"url":123}}}"""
})
{
    Check(StreamFileInfo.Parse(json).Url == null, "Unusable response: " + json);
}
bool malformedRejected = false;
try { StreamFileInfo.Parse("{"); }
catch (JsonException) { malformedRejected = true; }
Check(malformedRejected, "Malformed JSON");

// --- 3. AES-128-CTR decryption unit tests ---
Check(StreamDecryptor.TryParseKey("2b7e151628aed2a6abf7158809cf4f3c", out var nistKey) && nistKey.Length == 16, "Parse valid AES-128 key");
Check(!StreamDecryptor.TryParseKey("deadbeef", out _), "Reject short AES key");
Check(!StreamDecryptor.TryParseKey("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz", out _), "Reject non-hex AES key");
Check(!StreamDecryptor.TryParseKey(null, out _), "Reject null AES key");

// NIST SP 800-38A F.5.1 / F.5.2 CTR-AES128 official test vector.
byte[] nistCounter = Convert.FromHexString("f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff");
byte[] nistPlaintext = Convert.FromHexString(
    "6bc1bee22e409f96e93d7e117393172a" +
    "ae2d8a571e03ac9c9eb76fac45af8e51" +
    "30c81c46a35ce411e5fbc1191a0a52ef" +
    "f69f2445df4f9b17ad2b417be66c3710");
byte[] nistCiphertext = Convert.FromHexString(
    "874d6191b620e3261bef6864990db6ce" +
    "9806f66b7970fdff8617187bb9fffdff" +
    "5ae4df3edbd5d35e5b4f09020db03eab" +
    "1e031dda2fbe03d1792170a0f3009cee");
byte[] nistDecrypted = StreamDecryptor.DecryptBytes(nistCiphertext, nistKey, nistCounter);
Check(nistDecrypted.AsSpan().SequenceEqual(nistPlaintext), "NIST SP 800-38A CTR-AES128 vector");

// Yandex encraw zero-counter multi-block test (>260 blocks to verify 0xFF -> 0x0100 big-endian carry + tail bytes).
byte[] yandexKey = Convert.FromHexString("00112233445566778899aabbccddeeff");
byte[] syntheticFlac = new byte[16 * 270 + 7];
syntheticFlac[0] = (byte)'f';
syntheticFlac[1] = (byte)'L';
syntheticFlac[2] = (byte)'a';
syntheticFlac[3] = (byte)'C';
for (int i = 4; i < syntheticFlac.Length; i++)
{
    syntheticFlac[i] = (byte)((i * 31 + 17) & 0xFF);
}

byte[] referenceCiphertext = new byte[syntheticFlac.Length];
using (var refAes = Aes.Create())
{
    refAes.Key = yandexKey;
    byte[] counter = new byte[16];
    byte[] ks = new byte[16];
    for (int offset = 0; offset < syntheticFlac.Length; offset += 16)
    {
        refAes.EncryptEcb(counter, ks, PaddingMode.None);
        int take = Math.Min(16, syntheticFlac.Length - offset);
        for (int j = 0; j < take; j++)
        {
            referenceCiphertext[offset + j] = (byte)(syntheticFlac[offset + j] ^ ks[j]);
        }
        for (int c = 15; c >= 0; c--)
        {
            if (++counter[c] != 0) break;
        }
    }
}

byte[] decryptedBytes = StreamDecryptor.DecryptBytes(referenceCiphertext, yandexKey);
Check(decryptedBytes.AsSpan().SequenceEqual(syntheticFlac), "Yandex encraw zero-counter multi-block decrypt");

using (var chunkedInput = new ChunkedReadStream(referenceCiphertext, [1, 3, 5, 7, 13, 16, 17, 31, 63, 257]))
using (var decryptedStreamOut = new MemoryStream())
{
    await StreamDecryptor.DecryptStreamAsync(chunkedInput, decryptedStreamOut, yandexKey);
    Check(decryptedStreamOut.ToArray().AsSpan().SequenceEqual(syntheticFlac), "Yandex encraw streaming decrypt across irregular chunks");
}

// Header validation & container extension resolution
Check(StreamDecryptor.HasValidAudioHeader(syntheticFlac.AsSpan(0, 16), "flac"), "Valid fLaC header");
Check(!StreamDecryptor.HasValidAudioHeader(referenceCiphertext.AsSpan(0, 16), "flac"), "Reject encrypted garbage as FLAC");
byte[] mp4Header = [0x00, 0x00, 0x00, 0x20, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'i', (byte)'s', (byte)'o', (byte)'m'];
Check(StreamDecryptor.HasValidAudioHeader(mp4Header, "flac-mp4"), "Valid flac-mp4 ftyp header");
Check(StreamDecryptor.ResolveFileExtension("flac", syntheticFlac.AsSpan(0, 16)) == ".flac", "Resolve .flac extension");
Check(StreamDecryptor.ResolveFileExtension("flac", mp4Header) == ".mp4", "Resolve .mp4 extension when FLAC is MP4-wrapped");
Check(StreamDecryptor.ResolveFileExtension("aac-mp4", mp4Header) == ".m4a", "Resolve .m4a extension for aac-mp4");
Check(StreamDecryptor.ResolveFileExtension("mp3") == ".mp3", "Resolve .mp3 extension");

// --- 4. Existing AudioGain & replacement badge checks ---
Check(AudioGain.Normalize(null, null) == 1, "Missing loudness");
Check(AudioGain.Normalize(double.NaN, 0) == 1, "Invalid loudness");
Check(AudioGain.Normalize(-30, null) == 1, "No boost with missing peak");
Check(AudioGain.Normalize(-30, double.NaN) == 1, "No boost with invalid peak");
Check(AudioGain.Normalize(-30, -30) == 2.5, "Maximum boost");
Check(Math.Abs(AudioGain.Normalize(-30, -3) - Math.Pow(10, 3.0 / 20)) < 1e-8, "True peak ceiling");
Check(AudioGain.Normalize(-8, null) < 0.51, "Attenuate loud tracks");
Check(AudioGain.Crossfade(0) == (1, 0) && AudioGain.Crossfade(1) == (0, 1), "Fade endpoints");
Check(Enumerable.Range(0, 101).All(i =>
{
    var (left, right) = AudioGain.Crossfade(i / 100.0);
    return left >= 0 && right >= 0 && Math.Abs(left + right - 1) < 1e-9;
}), "No correlated peak boost during overlap");
Check(new StreamAudioQuality { IsReplacement = true, IsLocalFile = true }.BadgeText == "FILE", "Local replacement badge");
Check(new StreamAudioQuality { IsReplacement = true }.BadgeText == "WEB", "Network replacement badge");

// AppVersionComparer checks (SemVer, legacy 0.9.xx, and post-release -hotfix suffixes)
Check(AppVersionComparer.IsNewerVersion("1.1.0-hotfix", "1.1.0"), "Hotfix newer than base release");
Check(!AppVersionComparer.IsNewerVersion("1.1.0", "1.1.0-hotfix"), "Base release not newer than its hotfix");
Check(!AppVersionComparer.IsNewerVersion("1.1.0-hotfix", "1.1.0-hotfix"), "Same hotfix not newer");
Check(AppVersionComparer.IsNewerVersion("1.1.0-hotfix.2", "1.1.0-hotfix"), "Hotfix.2 newer than hotfix");
Check(AppVersionComparer.IsNewerVersion("1.1.0-hotfix2", "1.1.0-hotfix"), "Hotfix2 newer than hotfix");
Check(AppVersionComparer.IsNewerVersion("1.1.0-hotfix.10", "1.1.0-hotfix.2"), "Hotfix numeric ordering (10 > 2)");
Check(AppVersionComparer.IsNewerVersion("1.1.1", "1.1.0-hotfix"), "Next patch newer than previous hotfix");
Check(!AppVersionComparer.IsNewerVersion("1.1.0-hotfix", "1.1.1"), "Previous hotfix not newer than next patch");
Check(AppVersionComparer.IsNewerVersion("1.2.0", "1.2.0-rc.1"), "Stable release newer than RC");
Check(AppVersionComparer.IsNewerVersion("1.2.0-rc.2", "1.2.0-rc.1"), "RC.2 newer than RC.1");
Check(AppVersionComparer.IsNewerVersion("1.2.0-beta.1", "1.2.0-alpha.2"), "Beta newer than alpha");
Check(AppVersionComparer.IsNewerVersion("v1.1.1-hotfix+abc123", "1.1.1"), "Hotfix with build metadata newer than base");
Check(AppVersionComparer.IsNewerVersion("1.0.0", "0.9.99"), "1.0.0 newer than legacy 0.9.99");
Check(AppVersionComparer.IsNewerVersion("0.9.99", "0.9.95"), "Legacy 0.9.99 newer than 0.9.95");

LibraryChecks.Run(Check);
Console.WriteLine($"Passed {checks} checks.");

sealed class ChunkedReadStream(byte[] data, int[] pattern) : Stream
{
    private int _pos;
    private int _step;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => data.Length;
    public override long Position { get => _pos; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_pos >= data.Length) return 0;
        int limit = pattern[_step++ % pattern.Length];
        int take = Math.Min(Math.Min(count, limit), data.Length - _pos);
        Buffer.BlockCopy(data, _pos, buffer, offset, take);
        _pos += take;
        return take;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_pos >= data.Length) return ValueTask.FromResult(0);
        int limit = pattern[_step++ % pattern.Length];
        int take = Math.Min(Math.Min(buffer.Length, limit), data.Length - _pos);
        data.AsSpan(_pos, take).CopyTo(buffer.Span);
        _pos += take;
        return ValueTask.FromResult(take);
    }
}
