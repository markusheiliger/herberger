using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using Herberger.Platform.Domain.Media;
using Herberger.Platform.Storage;

namespace Herberger.Platform.Processing.Media;

/// <summary>
/// Reads a video's container, codecs, duration, resolution and frame rate with <c>ffprobe</c> (FR-024, research
/// R10). Reports oversized output separately from files that can't be read as media.
/// </summary>
public sealed class MediaInspector(IMediaProcessRunner supervisor, ObjectStore objectStore, IHttpClientFactory clients)
{
    private const string EbmlDemuxer = "matroska,webm";
    private const string IsoDemuxer = "mov,mp4,m4a,3gp,3g2,mj2";
    private const string BrandlessIso = "brandless-iso";
    private const int MaxEbmlHeaderLength = 4096;

    /// <summary>Inspects the source, reporting safe storage read failures so intake can retry instead of rejecting it.</summary>
    public async Task<(MediaProperties? Properties, bool OutputLimitExceeded)> InspectAsync(string sourceKey, CancellationToken cancellationToken)
    {
        var sourceUrl = await MediaSourceRead.PresignAsync(objectStore, sourceKey, "inspection", cancellationToken).ConfigureAwait(false);
        var outcome = await supervisor.RunAsync(
            FfmpegSupervisor.Ffprobe,
            ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", sourceUrl],
            cancellationToken, sourceUrl).ConfigureAwait(false);
        await MediaSourceRead.RequireAvailableAsync(outcome, sourceUrl, clients, cancellationToken).ConfigureAwait(false);
        var properties = outcome.Succeeded && !outcome.StandardOutputTruncated ? Parse(outcome.StandardOutput) : null;
        if (properties?.Container == EbmlDemuxer)
        {
            // FFprobe does not expose the EBML DocType, which distinguishes Matroska from WebM.
            var prefix = new byte[MaxEbmlHeaderLength];
            var length = await ReadSourceRangeAsync("Matroska prefix", sourceKey, 0, prefix, cancellationToken).ConfigureAwait(false);
            properties = properties with { Container = EbmlContainer(prefix.AsSpan(0, length)) };
        }
        else if (properties?.Container == BrandlessIso)
        {
            var quickTime = properties.SizeBytes is > 0 and var size
                && await IsLegacyQuickTimeAsync(sourceKey, size, cancellationToken).ConfigureAwait(false);
            properties = properties with
            {
                Container = quickTime ? "mov" : "unknown",
            };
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

            var duration = DurationMs(format) ?? (video is { } v ? DurationMs(v) : null);
            return new MediaProperties(
                container == IsoDemuxer ? IsoContainer(format) : container,
                video is { } vs ? Text(vs, "codec_name") : null,
                audio is { } a ? Text(a, "codec_name") : null,
                duration,
                video is { } w ? Dimension(w, "width") : null,
                video is { } h ? Dimension(h, "height") : null,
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
            null => BrandlessIso,
            "isom" or "iso2" or "iso3" or "iso4" or "iso5" or "iso6" or "iso7" or "iso8" or "iso9"
                or "mp41" or "mp42" or "avc1" or "dash" or "M4V" => "mp4",
            "M4A" or "M4B" or "M4P" => "m4a",
            "mjp2" or "mj2s" => "mj2",
            _ when brand?.StartsWith("3gp", StringComparison.Ordinal) == true => "3gp",
            _ when brand?.StartsWith("3g2", StringComparison.Ordinal) == true => "3g2",
            _ => "unknown",
        };
    }

    private async Task<bool> IsLegacyQuickTimeAsync(string key, long size, CancellationToken cancellationToken)
    {
        var header = new byte[16];
        var offset = 0L;
        // Jump over payloads, including a potentially large mdat before moov, without downloading them.
        for (var i = 0; i < 16 && size - offset >= 8; i++)
        {
            var read = await ReadSourceRangeAsync("QuickTime atom header", key, offset, header, cancellationToken).ConfigureAwait(false);
            if (!ReadAtom(header.AsSpan(0, read), size - offset, out var length, out var headerSize)
                || header.AsSpan(4, 4).SequenceEqual("ftyp"u8))
            {
                break;
            }

            if (header.AsSpan(4, 4).SequenceEqual("moov"u8) && length > headerSize)
            {
                var movie = new byte[Math.Min(length - headerSize, 64 * 1024)];
                read = await ReadSourceRangeAsync("QuickTime movie payload", key, offset + headerSize, movie, cancellationToken)
                    .ConfigureAwait(false);
                return HasQuickTimeHandler(movie.AsSpan(0, read), 0);
            }

            offset += length;
        }

        return false;
    }

    private async Task<int> ReadSourceRangeAsync(
        string operation, string key, long offset, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        try
        {
            return await objectStore.ReadRangeAsync(key, offset, buffer, cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Workflow Core logs the full step exception, so raw SDK and response-stream failures cannot escape.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            cancellationToken.ThrowIfCancellationRequested();
            var message = $"Media source {operation} read failed and will be retried: {StorageFailure.Describe(ex)}";
            if (ex is TimeoutException)
            {
                throw new TimeoutException(message);
            }

            throw new IOException(message);
        }
    }

    private static bool HasQuickTimeHandler(ReadOnlySpan<byte> atoms, int depth)
    {
        while (ReadAtom(atoms, long.MaxValue, out var length, out var headerSize))
        {
            var type = atoms.Slice(4, 4);
            var payload = atoms[headerSize..(int)Math.Min(length, atoms.Length)];
            // QuickTime's media handler component type is mhlr; ISO BMFF uses a zero pre_defined field.
            if (depth == 2 && type.SequenceEqual("hdlr"u8) && payload is [0, 0, 0, 0, (byte)'m', (byte)'h', (byte)'l', (byte)'r', ..])
            {
                return true;
            }

            if ((depth == 0 && type.SequenceEqual("trak"u8) || depth == 1 && type.SequenceEqual("mdia"u8))
                && HasQuickTimeHandler(payload, depth + 1))
            {
                return true;
            }

            if (length >= atoms.Length)
            {
                break;
            }

            atoms = atoms[(int)length..];
        }

        return false;
    }

    private static bool ReadAtom(ReadOnlySpan<byte> bytes, long remaining, out long length, out int headerSize)
    {
        length = 0;
        headerSize = 8;
        if (bytes.Length < headerSize)
        {
            return false;
        }

        length = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        if (length == 1)
        {
            headerSize = 16;
            if (bytes.Length < headerSize)
            {
                return false;
            }

            length = BinaryPrimitives.ReadInt64BigEndian(bytes[8..]);
        }

        return length >= headerSize && length <= remaining;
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

    private static int? Dimension(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var pixels) && pixels > 0 ? pixels : null;

    private static long? DurationMs(JsonElement element)
    {
        if (!double.TryParse(Text(element, "duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            return null;
        }

        var milliseconds = Math.Round(seconds * 1000);
        return milliseconds is > 0 and < long.MaxValue ? (long)milliseconds : null;
    }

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
