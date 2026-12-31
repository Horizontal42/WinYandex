#nullable enable

using System.Buffers;
using System.Security.Cryptography;

namespace YMusic.WinUI.Services;

/// <summary>
/// Streaming and in-memory AES-128-CTR decryptor and container header validator
/// for Yandex Music <c>encraw</c> audio streams.
/// </summary>
internal static class StreamDecryptor
{
    private const int BlockSize = 16;
    private const int BatchBlockCount = 256; // 4096 bytes per native AES-ECB batch
    private const int StreamBufferSize = 81920; // Multiple of 16 bytes

    internal static bool TryParseKey(string? keyHex, out byte[] key)
    {
        key = Array.Empty<byte>();
        if (string.IsNullOrEmpty(keyHex) || keyHex.Length != 32)
        {
            return false;
        }

        byte[] buffer = new byte[BlockSize];
        for (int i = 0; i < BlockSize; i++)
        {
            int hi = ParseHexNibble(keyHex[i * 2]);
            int lo = ParseHexNibble(keyHex[i * 2 + 1]);
            if (hi < 0 || lo < 0)
            {
                return false;
            }
            buffer[i] = (byte)((hi << 4) | lo);
        }

        key = buffer;
        return true;
    }

    private static int ParseHexNibble(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1
    };

    internal static byte[] DecryptBytes(
        ReadOnlySpan<byte> ciphertext,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> initialCounter = default)
    {
        ValidateKeyAndCounter(key, initialCounter);
        byte[] output = new byte[ciphertext.Length];
        if (ciphertext.IsEmpty)
        {
            return output;
        }

        using var state = new AesCtrState(key, initialCounter);
        state.Transform(ciphertext, output);
        return output;
    }

    internal static async Task DecryptStreamAsync(
        Stream input,
        Stream output,
        ReadOnlyMemory<byte> key,
        ReadOnlyMemory<byte> initialCounter = default,
        CancellationToken cancellationToken = default)
    {
        ValidateKeyAndCounter(key.Span, initialCounter.Span);

        using var state = new AesCtrState(key.Span, initialCounter.Span);
        byte[] readBuffer = ArrayPool<byte>.Shared.Rent(StreamBufferSize);
        byte[] writeBuffer = ArrayPool<byte>.Shared.Rent(StreamBufferSize);
        try
        {
            while (true)
            {
                int bytesRead = await input.ReadAsync(readBuffer.AsMemory(0, StreamBufferSize), cancellationToken)
                    .ConfigureAwait(false);
                if (bytesRead == 0)
                {
                    break;
                }

                state.Transform(readBuffer.AsSpan(0, bytesRead), writeBuffer.AsSpan(0, bytesRead));
                await output.WriteAsync(writeBuffer.AsMemory(0, bytesRead), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(readBuffer);
            ArrayPool<byte>.Shared.Return(writeBuffer);
        }
    }

    internal static bool HasValidAudioHeader(ReadOnlySpan<byte> header, string? codec)
    {
        if (header.Length < 4)
        {
            return false;
        }

        bool isFlac = IsFlacHeader(header);
        bool isId3 = IsId3Header(header);
        bool isMp4 = IsMp4Header(header);
        bool isAdts = IsAdtsHeader(header);
        bool isAdif = IsAdifHeader(header);
        bool isMp3Frame = IsMp3FrameSync(header);

        if (string.IsNullOrWhiteSpace(codec))
        {
            return isFlac || isId3 || isMp4 || isAdts || isAdif || isMp3Frame;
        }

        if (codec.Contains("mp4", StringComparison.OrdinalIgnoreCase))
        {
            return isMp4 || isFlac;
        }

        if (codec.StartsWith("flac", StringComparison.OrdinalIgnoreCase))
        {
            return isFlac || isId3 || isMp4;
        }

        if (codec.Contains("aac", StringComparison.OrdinalIgnoreCase))
        {
            return isMp4 || isAdts || isId3 || isAdif;
        }

        if (codec.Contains("mp3", StringComparison.OrdinalIgnoreCase))
        {
            return isId3 || isMp3Frame;
        }

        return isFlac || isId3 || isMp4 || isAdts || isAdif || isMp3Frame;
    }

    internal static string ResolveFileExtension(string? codec, ReadOnlySpan<byte> header = default)
    {
        if (header.Length >= 4 && IsFlacHeader(header))
        {
            return ".flac";
        }

        if (header.Length >= 8 && IsMp4Header(header))
        {
            return codec?.Contains("aac", StringComparison.OrdinalIgnoreCase) == true ? ".m4a" : ".mp4";
        }

        if (string.IsNullOrWhiteSpace(codec))
        {
            return ".mp3";
        }

        if (codec.Equals("flac-mp4", StringComparison.OrdinalIgnoreCase))
        {
            return ".mp4";
        }

        if (codec.StartsWith("flac", StringComparison.OrdinalIgnoreCase))
        {
            return ".flac";
        }

        if (codec.Contains("aac", StringComparison.OrdinalIgnoreCase) &&
            codec.Contains("mp4", StringComparison.OrdinalIgnoreCase))
        {
            return ".m4a";
        }

        if (codec.Contains("aac", StringComparison.OrdinalIgnoreCase))
        {
            return ".aac";
        }

        return ".mp3";
    }

    private static bool IsFlacHeader(ReadOnlySpan<byte> header) =>
        header.Length >= 4 &&
        header[0] == (byte)'f' &&
        header[1] == (byte)'L' &&
        header[2] == (byte)'a' &&
        header[3] == (byte)'C';

    private static bool IsId3Header(ReadOnlySpan<byte> header) =>
        header.Length >= 3 &&
        header[0] == (byte)'I' &&
        header[1] == (byte)'D' &&
        header[2] == (byte)'3';

    private static bool IsAdifHeader(ReadOnlySpan<byte> header) =>
        header.Length >= 4 &&
        header[0] == (byte)'A' &&
        header[1] == (byte)'D' &&
        header[2] == (byte)'I' &&
        header[3] == (byte)'F';

    private static bool IsMp4Header(ReadOnlySpan<byte> header) =>
        header.Length >= 8 &&
        ((header[4] == (byte)'f' && header[5] == (byte)'t' && header[6] == (byte)'y' && header[7] == (byte)'p') ||
         (header[4] == (byte)'s' && header[5] == (byte)'t' && header[6] == (byte)'y' && header[7] == (byte)'p') ||
         (header[4] == (byte)'m' && header[5] == (byte)'o' && header[6] == (byte)'o' && header[7] == (byte)'v'));

    private static bool IsAdtsHeader(ReadOnlySpan<byte> header) =>
        header.Length >= 2 &&
        header[0] == 0xFF &&
        (header[1] & 0xF0) == 0xF0;

    private static bool IsMp3FrameSync(ReadOnlySpan<byte> header) =>
        header.Length >= 2 &&
        header[0] == 0xFF &&
        (header[1] & 0xE0) == 0xE0;

    private static void ValidateKeyAndCounter(ReadOnlySpan<byte> key, ReadOnlySpan<byte> initialCounter)
    {
        if (key.Length != BlockSize)
        {
            throw new ArgumentException("AES-128-CTR requires a 16-byte key.", nameof(key));
        }

        if (!initialCounter.IsEmpty && initialCounter.Length != BlockSize)
        {
            throw new ArgumentException("AES-128-CTR counter block must be 16 bytes.", nameof(initialCounter));
        }
    }

    private sealed class AesCtrState : IDisposable
    {
        private readonly Aes _aes;
        private readonly byte[] _counter = new byte[BlockSize];
        private readonly byte[] _currentKeystream = new byte[BlockSize];
        private readonly byte[] _counterBatch = new byte[BatchBlockCount * BlockSize];
        private readonly byte[] _keystreamBatch = new byte[BatchBlockCount * BlockSize];
        private int _keystreamRemaining;

        internal AesCtrState(ReadOnlySpan<byte> key, ReadOnlySpan<byte> initialCounter)
        {
            _aes = Aes.Create();
            _aes.Key = key.ToArray();
            if (!initialCounter.IsEmpty)
            {
                initialCounter.CopyTo(_counter);
            }
        }

        internal void Transform(ReadOnlySpan<byte> source, Span<byte> destination)
        {
            int length = source.Length;
            int offset = 0;

            if (_keystreamRemaining > 0)
            {
                int take = Math.Min(_keystreamRemaining, length);
                int ksStart = BlockSize - _keystreamRemaining;
                for (int i = 0; i < take; i++)
                {
                    destination[i] = (byte)(source[i] ^ _currentKeystream[ksStart + i]);
                }

                offset += take;
                _keystreamRemaining -= take;
            }

            int fullBlocks = (length - offset) / BlockSize;
            while (fullBlocks > 0)
            {
                int batchBlocks = Math.Min(fullBlocks, BatchBlockCount);
                int batchBytes = batchBlocks * BlockSize;

                for (int b = 0; b < batchBlocks; b++)
                {
                    Buffer.BlockCopy(_counter, 0, _counterBatch, b * BlockSize, BlockSize);
                    IncrementBigEndian(_counter);
                }

                _aes.EncryptEcb(
                    _counterBatch.AsSpan(0, batchBytes),
                    _keystreamBatch.AsSpan(0, batchBytes),
                    PaddingMode.None);

                for (int i = 0; i < batchBytes; i++)
                {
                    destination[offset + i] = (byte)(source[offset + i] ^ _keystreamBatch[i]);
                }

                offset += batchBytes;
                fullBlocks -= batchBlocks;
            }

            int tail = length - offset;
            if (tail > 0)
            {
                _aes.EncryptEcb(_counter, _currentKeystream, PaddingMode.None);
                IncrementBigEndian(_counter);

                for (int i = 0; i < tail; i++)
                {
                    destination[offset + i] = (byte)(source[offset + i] ^ _currentKeystream[i]);
                }

                _keystreamRemaining = BlockSize - tail;
            }
        }

        private static void IncrementBigEndian(byte[] counter)
        {
            for (int i = counter.Length - 1; i >= 0; i--)
            {
                if (++counter[i] != 0)
                {
                    break;
                }
            }
        }

        public void Dispose()
        {
            Array.Clear(_counter, 0, _counter.Length);
            Array.Clear(_currentKeystream, 0, _currentKeystream.Length);
            Array.Clear(_counterBatch, 0, _counterBatch.Length);
            Array.Clear(_keystreamBatch, 0, _keystreamBatch.Length);
            _aes.Dispose();
        }
    }
}
