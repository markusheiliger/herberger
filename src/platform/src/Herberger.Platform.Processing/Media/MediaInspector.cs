using System.Globalization;
using System.Text.Json;
using Herberger.Platform.Domain.Media;

namespace Herberger.Platform.Processing.Media;

public sealed record MediaInspection(MediaProperties Properties, int? VideoStreamIndex);

/// <summary>
/// Reads a video's container, codecs, duration, resolution, frame rate and size with <c>ffprobe</c> (FR-024, research
/// R10). Returns null when the file can't be read as media.
/// </summary>
public sealed class MediaInspector(FfmpegSupervisor supervisor)
{
    public async Task<MediaInspection?> InspectAsync(string sourceUrl, CancellationToken cancellationToken)
    {
        var outcome = await supervisor.RunAsync(
            FfmpegSupervisor.Ffprobe,
            ["-v", "error", "-rw_timeout", MediaSourceRead.TimeoutMicroseconds, "-print_format", "json", "-show_format", "-show_streams", sourceUrl],
            cancellationToken).ConfigureAwait(false);
        MediaSourceRead.ThrowIfFailed(outcome);
        return outcome.Succeeded ? ParseInspection(outcome.StandardOutput) : null;
    }

    public static MediaProperties? Parse(string json) => ParseInspection(json)?.Properties;

    private static MediaInspection? ParseInspection(string json)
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
            var properties = new MediaProperties(
                container,
                video is { } vs ? Text(vs, "codec_name") : null,
                audio is { } a ? Text(a, "codec_name") : null,
                duration is { } d ? (long)Math.Round(d * 1000) : null,
                video is { } w ? Integer(w, "width") : null,
                video is { } h ? Integer(h, "height") : null,
                video is { } f ? FrameRate(f) : null,
                Text(format, "size") is { } size && long.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) ? bytes : null);
            return new MediaInspection(properties, video is { } streamInfo ? Integer(streamInfo, "index") : null);
        }
        catch (JsonException)
        {
            return null;
        }
    }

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
