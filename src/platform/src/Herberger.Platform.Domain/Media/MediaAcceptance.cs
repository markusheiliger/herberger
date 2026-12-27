using System.Globalization;

namespace Herberger.Platform.Domain.Media;

/// <summary>
/// Decides whether inspected media is accepted (research R10). A rejection reason says what is wrong and what to
/// do next, and never contains file paths or object-store locations (FR-025).
/// </summary>
public static class MediaAcceptance
{
    public const string UnreadableReason =
        "The file could not be read as a video. Check that the upload is a complete video file and upload it again.";

    public const string UnverifiedPropertiesReason =
        "The video's duration or resolution could not be verified. Import the complete video through the Client so it can be converted, then upload it again.";

    /// <summary>Returns null when accepted, otherwise the rejection reason.</summary>
    public static string? Evaluate(MediaProperties properties, MediaLimits limits)
    {
        ArgumentNullException.ThrowIfNull(properties);
        ArgumentNullException.ThrowIfNull(limits);
        if (!limits.AcceptedContainers.Contains(properties.Container, StringComparer.OrdinalIgnoreCase))
        {
            return "Unsupported file format: use MP4, MOV or MKV. Import the video through the Client so it can be converted.";
        }

        if (properties.VideoCodec is null)
        {
            return "The file has no video track. Upload a file that contains the match footage.";
        }

        if (!limits.AcceptedVideoCodecs.Contains(properties.VideoCodec, StringComparer.OrdinalIgnoreCase))
        {
            return "Unsupported codec: import the video through the Client so it can be converted.";
        }

        if (properties.AudioCodec is not null && !limits.AcceptedAudioCodecs.Contains(properties.AudioCodec, StringComparer.OrdinalIgnoreCase))
        {
            return "Unsupported audio codec: import the video through the Client so it can be converted.";
        }

        if (properties.DurationMs is null or <= 0 || properties.Width is null or <= 0 || properties.Height is null or <= 0)
        {
            return UnverifiedPropertiesReason;
        }

        if (properties.Width > limits.MaxWidth || properties.Height > limits.MaxHeight)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"The resolution is above {limits.MaxWidth}×{limits.MaxHeight}. Import the video through the Client so it can be scaled down.");
        }

        var maxSeconds = limits.MaxDurationSeconds;
        if (properties.DurationMs > maxSeconds * 1000L)
        {
            var duration = maxSeconds % 3600 == 0
                ? string.Create(CultureInfo.InvariantCulture, $"{maxSeconds / 3600} {(maxSeconds == 3600 ? "hour" : "hours")}")
                : string.Create(CultureInfo.InvariantCulture, $"{maxSeconds} {(maxSeconds == 1 ? "second" : "seconds")}");
            return $"The video is longer than {duration}. Split it into shorter parts and upload them separately.";
        }

        return null;
    }
}
