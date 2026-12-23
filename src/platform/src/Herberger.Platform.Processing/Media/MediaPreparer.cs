using Herberger.Platform.Storage;

namespace Herberger.Platform.Processing.Media;

/// <summary>
/// Remuxes a video into a fast-start MP4 without re-encoding (FFmpeg stream copy) and stores it as the playback
/// rendition (research R10). Converting footage is the Client's job; the Platform only rewraps it.
/// </summary>
public class MediaPreparer(FfmpegSupervisor supervisor, ObjectStore objectStore)
{
    public const string PlaybackContentType = "video/mp4";

    /// <summary>Returns false for media that can't be rewrapped; storage failures and timeouts throw.</summary>
    public virtual async Task<bool> PrepareAsync(string sourceUrl, string playbackKey, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(Path.GetTempPath(), "herberger-media");
        Directory.CreateDirectory(directory);
        var output = Path.Combine(directory, $"{Guid.NewGuid():N}.mp4");
        try
        {
            var outcome = await supervisor.RunAsync(
                FfmpegSupervisor.Ffmpeg,
                ["-nostdin", "-v", FfmpegSupervisor.SourceReadLogLevel, "-y", "-i", sourceUrl, "-map", "0:v:0", "-map", "0:a:0?", "-c", "copy",
                 "-movflags", "+faststart", "-f", "mp4", output],
                cancellationToken).ConfigureAwait(false);
            outcome.EnsureSourceReadCompleted(FfmpegSupervisor.Ffmpeg);
            // Intake holds the rendition lock, so any multipart upload already present belongs to an interrupted attempt.
            await objectStore.AbortMultipartUploadsForKeyAsync(playbackKey, cancellationToken).ConfigureAwait(false);
            if (!outcome.Succeeded)
            {
                return false;
            }

            await objectStore.PutMultipartFileAsync(playbackKey, output, PlaybackContentType, cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            File.Delete(output);
        }
    }
}
