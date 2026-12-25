using System.Globalization;
using System.Text.Json;
using Herberger.Platform.Domain.Media;
using Herberger.Platform.Storage;

namespace Herberger.Platform.Processing.Media;

/// <summary>
/// Reads a video's container, codecs, duration, resolution and frame rate with <c>ffprobe</c> (FR-024, research
/// R10). Reports oversized output separately from files that can't be read as media.
/// </summary>
public sealed class MediaInspector(FfmpegSupervisor supervisor, ObjectStore objectStore)
{
    private const string EbmlDemuxer = "matroska,webm";
    private const int MaxEbmlHeaderLength = 4096;

    public async Task<(MediaProperties? Properties, bool OutputLimitExceeded)> InspectAsync(string sourceKey, CancellationToken cancellationToken)
    {
        var sourceUrl = await objectStore.GetPresignedReadUrlAsync(sourceKey, ObjectStore.ProcessingReadLifetime).ConfigureAwait(false);
        var outcome = await supervisor.RunAsync(
            FfmpegSupervisor.Ffprobe,
            ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", sourceUrl],
            cancellationToken).ConfigureAwait(false);
        MediaSourceRead.RequireAvailable(outcome);
        var properties = outcome.Succeeded && !outcome.StandardOutputTruncated ? Parse(outcome.StandardOutput) : null;
        if (properties?.Container == EbmlDemuxer)
        {
            // FFprobe does not expose the EBML DocType, which distinguishes Matroska from WebM.
            var prefix = new byte[MaxEbmlHeaderLength];
            var length = await objectStore.ReadPrefixAsync(sourceKey, prefix, cancellationToken).ConfigureAwait(false);
            properties = properties with { Container = EbmlContainer(prefix.AsSpan(0, length)) };
        }

        return (properties, outcome.StandardOutputTruncated);
    }

    public static MediaProperties? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!root.TryGetProperty("format", out var format) || Text(format, "format_name") is not { } container)
            {
                return null;
            }

            JsonElement? video = null;
            JsonElement? audio = null;
            if (root.TryGetProperty("streams", out var streams))
            {
                foreach (var stream in streams.EnumerateArray())
                {
                    var type = Text(stream, "codec_type");
                    if (type == "video" && video is null && !IsAttachedPicture(stream))
                    {
                        video = stream;
                    }
                    else if (type == "audio" && audio is null)
                    {
                        audio = stream;
                    }
                }
            }

            var duration = Seconds(format, "duration") ?? (video is { } v ? Seconds(v, "duration") : null);
            return new MediaProperties(
                container == "mov,mp4,m4a,3gp,3g2,mj2" ? IsoContainer(format) : container,
                video is { } vs ? Text(vs, "codec_name") : null,
                audio is { } a ? Text(a, "codec_name") : null,
                duration is { } d ? (long)Math.Round(d * 1000) : null,
                video is { } w ? Integer(w, "width") : null,
                video is { } h ? Integer(h, "height") : null,
                video is { } f ? FrameRate(f) : null,
                long.TryParse(Text(format, "size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size > 0 ? size : null);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string IsoContainer(JsonElement format)
    {
        var brand = format.TryGetProperty("tags", out var tags) ? Text(tags, "major_brand")?.TrimEnd() : null;
        return brand switch
        {
            "qt" => "mov",
            "isom" or "iso2" or "iso3" or "iso4" or "iso5" or "iso6" or "iso7" or "iso8" or "iso9"
                or "mp41" or "mp42" or "avc1" or "dash" or "M4V" => "mp4",
            "M4A" or "M4B" or "M4P" => "m4a",
            "mjp2" or "mj2s" => "mj2",
            _ when brand?.StartsWith("3gp", StringComparison.Ordinal) == true => "3gp",
            _ when brand?.StartsWith("3g2", StringComparison.Ordinal) == true => "3g2",
            _ => "unknown",
        };
    }

    private static string EbmlContainer(ReadOnlySpan<byte> prefix)
    {
        if (prefix is not [0x1A, 0x45, 0xDF, 0xA3, ..])
        {
            return "unknown";
        }

        prefix = prefix[4..];
        var headerLength = ReadEbmlSize(ref prefix);
        if (headerLength < 0 || headerLength > prefix.Length)
        {
            return "unknown";
        }

        var header = prefix[..headerLength];
        while (!header.IsEmpty)
        {
            // EBML header element IDs are at most four bytes and the marker bit is part of the ID.
            var idLength = VintLength(header[0]);
            if (idLength > 4 || idLength > header.Length)
            {
                break;
            }

            var docType = header[..idLength] is [0x42, 0x82];
            header = header[idLength..];
            var length = ReadEbmlSize(ref header);
            if (length < 0 || length > header.Length)
            {
                break;
            }

            if (docType)
            {
                return header[..length].SequenceEqual("matroska"u8) ? "matroska" :
                    header[..length].SequenceEqual("webm"u8) ? "webm" : "unknown";
            }

            header = header[length..];
        }

        return "unknown";
    }

    private static int ReadEbmlSize(ref ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return -1;
        }

        var length = VintLength(bytes[0]);
        if (length > 8 || length > bytes.Length)
        {
            return -1;
        }

        long size = bytes[0] & (0xFF >> length);
        for (var i = 1; i < length; i++)
        {
            size = (size << 8) | bytes[i];
        }

        bytes = bytes[length..];
        return size >= (1L << (7 * length)) - 1 || size > MaxEbmlHeaderLength ? -1 : (int)size;
    }

    private static int VintLength(byte first) => System.Numerics.BitOperations.LeadingZeroCount((uint)first) - 23;

    private static bool IsAttachedPicture(JsonElement stream) =>
        stream.TryGetProperty("disposition", out var disposition)
        && disposition.TryGetProperty("attached_pic", out var attached)
        && attached.ValueKind == JsonValueKind.Number && attached.GetInt32() == 1;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Integer(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : null;

    private static double? Seconds(JsonElement element, string name) =>
        Text(element, name) is { } text && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            ? seconds
            : null;

    private static double? FrameRate(JsonElement stream)
    {
        foreach (var name in new[] { "avg_frame_rate", "r_frame_rate" })
        {
            var parts = Text(stream, name)?.Split('/');
            if (parts is [var numerator, var denominator]
                && double.TryParse(numerator, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                && double.TryParse(denominator, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                && n > 0 && d > 0)
            {
                return Math.Round(n / d, 3);
            }
        }

        return null;
    }
}
