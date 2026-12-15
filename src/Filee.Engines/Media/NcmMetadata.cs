using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Filee.Engines.Media;

internal static class NcmMetadata
{
    // Merge the container's tags with the embedded ones once. Filee's normal audio path can
    // then carry the combined tags and front cover to each target (including Ogg comments).
    internal static async Task<string> ApplyAsync(string ffmpeg, string raw, string stem, string format,
        byte[] encrypted, byte[] picture, CancellationToken ct)
    {
        var tags = ReadTags(encrypted);
        var mime = CoverArt.MimeOf(picture);
        if (tags.Count == 0 && mime is null)
            return raw;

        var metadata = stem + ".ffmeta";
        if (tags.Count > 0)
        {
            var lines = tags.Select(pair => pair.Key + "=" + CoverArt.Escape(pair.Value));
            await File.WriteAllLinesAsync(metadata, lines.Prepend(";FFMETADATA1"), ct);
        }
        var cover = stem + (mime == "image/png" ? ".png" : ".jpg");
        if (mime is not null)
            await File.WriteAllBytesAsync(cover, picture, ct);
        var tagged = stem + "-tagged." + format;
        if (mime is not null && await RemuxAsync(true))
            return tagged;
        // A damaged optional picture shouldn't cost the song its text tags.
        return tags.Count > 0 && await RemuxAsync(false) ? tagged : raw;

        async Task<bool> RemuxAsync(bool attach)
        {
            List<string> args = ["-nostdin", "-v", "error", "-y", "-f", format, "-i", raw];
            if (tags.Count > 0)
                args.AddRange(["-f", "ffmetadata", "-i", metadata]);
            if (attach)
                args.AddRange(["-f", mime == "image/png" ? "png_pipe" : "jpeg_pipe", "-i", cover]);
            args.AddRange(["-map", "0:a:0", "-map", attach ? tags.Count > 0 ? "2:v:0" : "1:v:0" : "0:v?",
                "-c", "copy"]);
            if (attach)
                args.AddRange(["-disposition:v:0", "attached_pic", "-metadata:s:v:0", "comment=Cover (front)"]);
            if (tags.Count > 0)
                args.AddRange(["-map_metadata", "1"]);
            args.AddRange(["-map_metadata", "0", "-progress", "pipe:1", tagged]);
            var result = await FfmpegRunner.RunAsync(ffmpeg, args, null, ct);
            return result.ExitCode == 0 && new FileInfo(tagged).Length > 0;
        }
    }

    internal static Dictionary<string, string> ReadTags(byte[] data)
    {
        Dictionary<string, string> tags = [];
        if (data.Length <= 22)
            return tags;
        try
        {
            for (var i = 0; i < data.Length; i++)
                data[i] ^= 0x63;
            var cipher = Convert.FromBase64String(Encoding.ASCII.GetString(data, 22, data.Length - 22));
            var json = NcmAudio.Decrypt(cipher, "2331346C6A6B5F215C5D2630553C2728");
            var offset = Array.IndexOf(json, (byte)'{');
            if (offset < 0)
                return tags;
            using var doc = JsonDocument.Parse(json.AsMemory(offset));
            var music = doc.RootElement;
            if (music.TryGetProperty("mainMusic", out var main) && main.ValueKind == JsonValueKind.Object)
                music = main;

            Add("title", "musicName", "title", "name");
            Add("artist", "artist", "artists");
            Add("album", "album", "albumName");
            Add("album_artist", "albumArtist", "albumArtists");
            Add("track", "track", "trackNumber", "trackNo", "no");
            Add("disc", "disc", "discNumber", "cd");
            Add("date", "date", "year");
            Add("genre", "genre");
            Add("composer", "composer");
            Add("copyright", "copyright");
            Add("lyrics", "lyrics", "lyric");
            Add("comment", "comment");
            Add("NETEASE_MUSIC_ID", "musicId");
            Add("NETEASE_ALBUM_ID", "albumId");
            Add("NETEASE_ALIAS", "alias");
            Add("NETEASE_TRANSLATION", "transNames");
            if (!tags.ContainsKey("date") && music.TryGetProperty("publishTime", out var timestamp)
                && timestamp.ValueKind == JsonValueKind.Number && timestamp.TryGetInt64(out var ms) && ms is > 0 and <= 253402300799999)
                tags["date"] = DateTimeOffset.FromUnixTimeMilliseconds(ms).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

            void Add(string tag, params string[] fields)
            {
                foreach (var field in fields)
                {
                    if (!music.TryGetProperty(field, out var value))
                        continue;
                    var text = value.ValueKind == JsonValueKind.Array
                        ? string.Join(" / ", value.EnumerateArray().Select(Name).Where(s => !string.IsNullOrWhiteSpace(s)))
                        : Name(value);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        tags[tag] = text.Replace("\0", "").ReplaceLineEndings("\n").Trim();
                        break;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or JsonException or InvalidOperationException)
        {
            // Metadata is optional. The audio has an independent key and may still be intact.
        }
        return tags;
    }

    // NetEase artists are usually [name, id] pairs. Never include the numeric id as a performer.
    private static string? Name(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.Array when value.GetArrayLength() > 0 && value[0].ValueKind == JsonValueKind.String => value[0].GetString(),
        JsonValueKind.Object when value.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String => name.GetString(),
        _ => null,
    };
}
