// NetEase Cloud Music container reader. Format reference: Majjcom/ncmpp (MIT, THIRD-PARTY-NOTICES.md).
using System.Security.Cryptography;
using Filee.Core.Conversion;

namespace Filee.Engines.Media;

internal static class NcmAudio
{
    private sealed record Header(byte[] Mask, string Format, byte[] Metadata, byte[] Picture);

    // The original-format preset needs only the header and the first few audio bytes.
    internal static string OriginalFormat(string path)
    {
        using var input = File.OpenRead(path);
        return ReadHeader(input, false).Format;
    }

    internal static async Task<string> PrepareAsync(string path, string workDirectory, string ffmpeg,
        CancellationToken ct, bool keepTags = true, IProgress<double>? progress = null)
    {
        ct.ThrowIfCancellationRequested();
        await using var input = File.OpenRead(path);
        var header = ReadHeader(input, keepTags);
        var stem = Path.Combine(workDirectory, $"ncm-{Guid.NewGuid():N}");
        var raw = stem + "." + header.Format;
        var length = input.Length - input.Position;
        await using (var output = new FileStream(raw, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
        {
            var buffer = new byte[65536];
            long offset = 0;
            while (offset < length)
            {
                var count = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - offset)), ct);
                if (count == 0)
                    throw Invalid();
                Transform(buffer.AsSpan(0, count), header.Mask, offset);
                await output.WriteAsync(buffer.AsMemory(0, count), ct);
                offset += count;
                progress?.Report(0.015 * offset / length);
            }
        }

        return keepTags
            ? await NcmMetadata.ApplyAsync(ffmpeg, raw, stem, header.Format, header.Metadata, header.Picture, ct)
            : raw;
    }

    private static ConversionRefusedException Invalid() => new("error.ncm_unreadable");

    private static Header ReadHeader(Stream input, bool keepTags)
    {
        using var reader = new BinaryReader(input, System.Text.Encoding.UTF8, leaveOpen: true);
        try
        {
            if (!reader.ReadBytes(8).AsSpan().SequenceEqual("CTENFDAM"u8))
                throw Invalid();
            input.Position += 2;
            var keySize = reader.ReadInt32();
            if (keySize is < 32 or > 4096 || keySize % 16 != 0)
                throw Invalid();
            var mask = BuildMask(ReadBlock(keySize, keySize));
            var metadataSize = reader.ReadInt32();
            var metadata = ReadBlock(metadataSize, keepTags ? 1024 * 1024 : 0);
            input.Position += 5; // CRC and reserved byte
            var frameSize = reader.ReadUInt32();
            var pictureSize = reader.ReadUInt32();
            // Some writers leave the reserved size zero. Others pad the frame after the actual cover.
            var frame = Math.Max(frameSize, pictureSize);
            if (frame > input.Length - input.Position - 4)
                throw Invalid();
            var start = input.Position + frame;
            var picture = ReadBlock(pictureSize, keepTags ? 16 * 1024 * 1024 : 0);
            input.Position = start;
            Span<byte> prefix = stackalloc byte[4];
            input.ReadExactly(prefix);
            Transform(prefix, mask, 0);
            input.Position = start;
            var format = prefix.SequenceEqual("fLaC"u8) ? "flac"
                : prefix.StartsWith("ID3"u8) || (prefix[0] == 0xff && (prefix[1] & 0xe6) == 0xe2) ? "mp3"
                : throw Invalid();
            return new Header(mask, format, metadata, picture);
        }
        catch (Exception ex) when (ex is EndOfStreamException or CryptographicException)
        {
            throw Invalid();
        }

        byte[] ReadBlock(long size, int limit)
        {
            if (size < 0 || size > input.Length - input.Position)
                throw Invalid();
            if (size <= limit)
                return reader.ReadBytes((int)size);
            input.Position += size;
            return [];
        }
    }

    internal static byte[] Decrypt(byte[] data, string key)
    {
        using var aes = Aes.Create();
        aes.Key = Convert.FromHexString(key);
        return aes.DecryptEcb(data, PaddingMode.PKCS7);
    }

    private static byte[] BuildMask(byte[] data)
    {
        for (var i = 0; i < data.Length; i++)
            data[i] ^= 0x64;
        var plain = Decrypt(data, "687A4852416D736F356B496E62617857");
        if (plain.Length <= 17 || !plain.AsSpan().StartsWith("neteasecloudmusic"u8))
            throw Invalid();
        var key = plain.AsSpan(17);
        Span<byte> box = stackalloc byte[256];
        for (var i = 0; i < box.Length; i++)
            box[i] = (byte)i;
        var j = 0;
        for (var i = 0; i < box.Length; i++)
        {
            j = (j + box[i] + key[i % key.Length]) & 255;
            (box[i], box[j]) = (box[j], box[i]);
        }
        var mask = new byte[256];
        for (var i = 0; i < mask.Length; i++)
        {
            var index = (i + 1) & 255;
            var a = box[index];
            mask[i] = box[(a + box[(a + index) & 255]) & 255];
        }
        return mask;
    }

    private static void Transform(Span<byte> data, byte[] mask, long offset)
    {
        for (var i = 0; i < data.Length; i++)
            data[i] ^= mask[(int)((offset + i) & 255)];
    }
}
