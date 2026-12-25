using System.Globalization;
using System.Text.Json;
using Herberger.Platform.Domain.Media;

namespace Herberger.Platform.Processing.Media;

/// <summary>
/// Reads a video's container, codecs, duration, resolution and frame rate with <c>ffprobe</c> (FR-024, research
/// R10). Reports oversized output separately from files that can't be read as media.
/// </summary>
public sealed class MediaInspector(FfmpegSupervisor supervisor)
{
    public async Task<(MediaProperties? Properties, bool OutputLimitExceeded)> InspectAsync(string sourceUrl, CancellationToken cancellationToken)
    {
        var outcome = await supervisor.RunAsync(
            FfmpegSupervisor.Ffprobe,
            ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", sourceUrl],
            cancellationToken).ConfigureAwait(false);
        MediaSourceRead.RequireAvailable(outcome);
        return (outcome.Succeeded && !outcome.StandardOutputTruncated ? Parse(outcome.StandardOutput) : null, outcome.StandardOutputTruncated);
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
                container,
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
