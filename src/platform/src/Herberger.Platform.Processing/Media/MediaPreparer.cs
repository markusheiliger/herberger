using System.Globalization;

namespace Herberger.Platform.Processing.Media;

/// <summary>
/// Remuxes a video into a temporary fast-start MP4 without re-encoding (FFmpeg stream copy).
/// </summary>
public class MediaPreparer(FfmpegSupervisor supervisor)
{
    public const string PlaybackContentType = "video/mp4";

    /// <summary>Returns a stream that deletes the temporary rendition on disposal, or null if FFmpeg can't rewrap it.</summary>
    public virtual async Task<FileStream?> PrepareAsync(string sourceUrl, int videoStreamIndex, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(Path.GetTempPath(), "herberger-media");
        Directory.CreateDirectory(directory);
        var output = Path.Combine(directory, $"{Guid.NewGuid():N}.mp4");
        FileStream? file = null;
        try
        {
            var outcome = await supervisor.RunAsync(
                FfmpegSupervisor.Ffmpeg,
                ["-nostdin", "-v", "error", "-xerror", "-y", "-rw_timeout", MediaSourceRead.TimeoutMicroseconds, "-i", sourceUrl,
                 "-map", "0:" + videoStreamIndex.ToString(CultureInfo.InvariantCulture), "-map", "0:a:0?", "-c", "copy",
                 "-movflags", "+faststart", "-f", "mp4", output],
                cancellationToken).ConfigureAwait(false);
            MediaSourceRead.ThrowIfFailed(outcome);
            if (!outcome.Succeeded)
            {
                return null;
            }

            file = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);
            return file;
        }
        finally
        {
            if (file is null)
            {
                File.Delete(output);
            }
        }
    }
}
