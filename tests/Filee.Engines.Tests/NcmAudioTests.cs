using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Infrastructure;
using Filee.Engines.Media;

namespace Filee.Engines.Tests;

[Collection(nameof(FfmpegCollection))]
public class NcmAudioTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    // Independent test vector for the three-byte song key "abc". No commercial music in the fixtures.
    private static readonly byte[] EncryptedKey = Convert.FromBase64String("LM7V62nq+xRVDUW/Yd0XHfUs9W4tB2QFpHKFaLfPj70=");
    private static readonly byte[] Mask = Convert.FromBase64String(
        "/oz/aPgAlIMuEG15mP9TjeIMu/RT4UTvh7kdsy+LK2762SQQm0zI2wkcFKWwy/q9TTqC64NqLArmV3QemB98Bb/XnQ3ZBmjqxMaJ0VfWgWphHdTcWK2diOCj2el+7BQCae55wm1uad14tKNbPbI68FDSpQhQtkxwdhpcuFhVFQIrg6UJoZu8kIQ/8IaixE1tWnPMHHodftc+bFQ4vcr/YK3VJVAZBo4s4tbCO4SQLvjL8bPf9qEx9CaEret/ImgYY5jnaI6dA44OpPN+V+qBZMs2VRrrh6njfJfJXD9JixEWdnKADof15nGyHnhBi86tk0D2KhlaaLW3V88M/2dvLQ==");

    [Fact]
    public void Ncm_is_an_audio_input_only_and_older_profiles_learn_it_once()
    {
        var format = FormatRegistry.Detect("music.NCM")!;
        Assert.Equal(FormatCategory.Audio, format.Category);
        Assert.False(format.Writable);
        var ff = new FfmpegConverter();
        Assert.DoesNotContain(ff.Edges, e => e.To == "ncm");
        Assert.All(MediaEncoding.AudioTargets.Keys, to => Assert.Contains(ff.Edges, e => e.From == "ncm" && e.To == to));

        var store = new UserDataStore(fx.NewFolder());
        store.Load();
        List<string> Extensions() => store.Profiles.Single(p => p.Id == "audio").Extensions;
        Assert.True(Extensions().Remove("ncm"));
        store.Profiles.Single(p => p.Id == "audio").NcmInitialized = false;
        store.SaveSettings();
        store.SaveLibrary();
        store.Load();
        Assert.True(Extensions().Remove("ncm"));
        store.SaveLibrary();
        store.Load();
        Assert.DoesNotContain("ncm", Extensions());
    }

    [Fact]
    public async Task Damaged_optional_tags_and_padding_do_not_change_audio_across_blocks()
    {
        var folder = fx.NewFolder();
        var bytes = new byte[200003];
        new Random(1).NextBytes(bytes);
        "fLaC"u8.CopyTo(bytes);
        var path = Wrap(folder, "test", bytes, new byte[40], []);
        var result = await NcmAudio.PrepareAsync(path, folder, "", CancellationToken.None);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(result, TestContext.Current.CancellationToken));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NcmAudio.PrepareAsync(path, folder, "", new CancellationToken(true)));
    }

    [Fact]
    public void Invalid_key_length_truncation_and_unknown_payloads_are_refused()
    {
        var folder = fx.NewFolder();
        var path = Wrap(folder, "bad", "fLaCxxxx"u8.ToArray(), [], []);
        var original = File.ReadAllBytes(path);
        foreach (var at in new[] { 0, 10, 14, 46, 55, original.Length - 8 })
        {
            var damaged = original.ToArray();
            damaged.AsSpan(at, 4).Fill(255);
            File.WriteAllBytes(path, damaged);
            Assert.Equal("error.ncm_unreadable", Assert.Throws<ConversionRefusedException>(() => NcmAudio.OriginalFormat(path)).ErrorKey);
        }
        File.WriteAllBytes(path, original[..^7]);
        Assert.Throws<ConversionRefusedException>(() => NcmAudio.OriginalFormat(path));
    }

    [Theory]
    [InlineData("flac", "mp3")]
    [InlineData("mp3", "flac")]
    [InlineData("flac", "m4a")]
    [InlineData("mp3", "opus")]
    [InlineData("flac", "ogg")]
    [InlineData("flac", "wav")]
    [InlineData("mp3", "aac")]
    [InlineData("flac", "aiff")]
    [InlineData("mp3", "mp3")]
    [InlineData("flac", "flac")]
    public async Task Converts_audio_with_container_tags_and_embedded_tags(string source, string target)
    {
        var tools = Tools();
        var folder = fx.NewFolder();
        var (original, ncm) = await Song(folder, source);
        var before = SHA256.HashData(File.ReadAllBytes(ncm));
        var job = await fx.ConvertAsync([ncm], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);
        Assert.Equal("." + target, Path.GetExtension(output));
        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(ncm)));
        if (source == target)
            Assert.Equal(await PacketHash(original), await PacketHash(output));
        var probe = await Run(tools.Ffprobe, ["-v", "error", "-show_streams", "-show_format", "-of", "json", output]);
        using var doc = JsonDocument.Parse(probe);
        var streams = doc.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        var audio = streams.Single(s => s.GetProperty("codec_type").GetString() == "audio");
        var tags = (target is "opus" or "ogg" ? audio : doc.RootElement.GetProperty("format")).GetProperty("tags")
            .EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString(), StringComparer.OrdinalIgnoreCase);
        Assert.Equal("月亮 #1;=测试", tags["title"]);
        Assert.Equal("甲 / Singer B", tags["artist"]);
        Assert.Equal("专辑", tags["album"]);
        Assert.Equal("Jazz", tags["genre"]);
        if (target is not ("wav" or "aac"))
            Assert.Contains(streams, s => s.GetProperty("disposition").GetProperty("attached_pic").GetInt32() == 1);
        if (target is "flac" or "mp3")
        {
            Assert.Equal("3", tags["track"]);
            Assert.Equal("2024", tags["date"]);
            Assert.Equal("2", tags["disc"]);
            Assert.Contains(tags, p => p.Key.StartsWith("lyrics", StringComparison.OrdinalIgnoreCase) && p.Value == "第一行\n第二行");
        }
    }

    [Fact]
    public async Task Mixed_batch_copies_each_original_codec_and_honours_explicit_bitrate()
    {
        var folder = fx.NewFolder();
        var (mp3, first) = await Song(folder, "mp3");
        var (flac, second) = await Song(folder, "flac");
        var job = await fx.ConvertAsync([first, second], new Preset { TargetFormat = BuiltInData.SameAsAudio });
        Assert.Equal(2, job.Outputs.Count());
        foreach (var input in new[] { mp3, flac })
        {
            var output = job.Outputs.Single(o => Path.GetExtension(o) == Path.GetExtension(input));
            Assert.Equal(await PacketHash(input), await PacketHash(output));
        }
        var encoded = await fx.ConvertAsync([first], new Preset { TargetFormat = "mp3", Media = { AudioBitrateKbps = 128 } });
        Assert.NotEqual(await PacketHash(mp3), await PacketHash(Assert.Single(encoded.Outputs)));
    }

    private static (string Ffmpeg, string Ffprobe) Tools()
    {
        var tools = FfmpegConverter.Locate();
        Assert.SkipUnless(tools.HasValue, "FFmpeg is not installed");
        return tools.Value;
    }

    private static async Task<string> Run(string exe, string[] args)
    {
        var result = await ProcessRunner.RunAsync(exe, args, TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StandardError);
        return result.StandardOutput;
    }

    private static Task<string> PacketHash(string path) => Run(Tools().Ffmpeg,
        ["-v", "error", "-i", path, "-map", "0:a:0", "-c", "copy", "-f", "hash", "-hash", "sha256", "-"]);

    private static async Task<(string Original, string Ncm)> Song(string folder, string format)
    {
        var original = Path.Combine(folder, "source." + format);
        await Run(Tools().Ffmpeg, ["-v", "error", "-f", "lavfi", "-i", "sine=frequency=440:duration=2",
            "-metadata", "genre=Jazz", "-b:a", "192k", original]);
        var cover = EngineFixture.MakeImage(folder, format + ".png", ImageMagick.MagickFormat.Png, 48, 48);
        const string json = """
            music:{"musicName":"月亮 #1;=测试","artist":[["甲",42],["Singer B",99]],"album":"专辑","trackNumber":3,
            "year":2024,"disc":2,"lyrics":"第一行\n第二行","format":"wrong","musicId":9876}
            """;
        using var aes = Aes.Create();
        aes.Key = Convert.FromHexString("2331346C6A6B5F215C5D2630553C2728");
        var encoded = Convert.ToBase64String(aes.EncryptEcb(Encoding.UTF8.GetBytes(json), PaddingMode.PKCS7));
        var tags = Encoding.ASCII.GetBytes("163 key(Don't modify):" + encoded);
        return (original, Wrap(folder, "音乐 " + format, File.ReadAllBytes(original), tags, File.ReadAllBytes(cover)));
    }

    private static string Wrap(string folder, string name, byte[] audio, byte[] metadata, byte[] picture)
    {
        var path = Path.Combine(folder, name + ".NCM");
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("CTENFDAM"u8);
        writer.Write((ushort)0);
        writer.Write(EncryptedKey.Length);
        writer.Write(EncryptedKey);
        writer.Write(metadata.Length);
        writer.Write(metadata.Select(b => (byte)(b ^ 0x63)).ToArray());
        writer.Write(new byte[5]);
        writer.Write(picture.Length + 13);
        writer.Write(picture.Length);
        writer.Write(picture);
        writer.Write(new byte[13]);
        for (var i = 0; i < audio.Length; i++)
            writer.Write((byte)(audio[i] ^ Mask[i % Mask.Length]));
        return path;
    }
}
