namespace Herberger.Platform.Processing.Media;

/// <summary>
/// Remuxes a video into a fast-start MP4 without re-encoding (FFmpeg stream copy) and stores it as the playback
/// rendition (research R10). Converting footage is the Client's job; the Platform only rewraps it.
/// </summary>
public sealed class MediaPreparer(IMediaProcessRunner supervisor, IHttpClientFactory clients)
{
    public const string PlaybackContentType = "video/mp4";

    /// <summary>Returns false when FFmpeg can't rewrap the video.</summary>
    public async Task<bool> PrepareAsync(string sourceUrl, Func<Stream, CancellationToken, Task> store, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var directory = Path.Combine(Path.GetTempPath(), "herberger-media");
        Directory.CreateDirectory(directory);
        var output = Path.Combine(directory, $"{Guid.NewGuid():N}.mp4");
        try
        {
            var outcome = await supervisor.RunAsync(
                FfmpegSupervisor.Ffmpeg,
                ["-nostdin", "-v", "error", "-y", "-i", sourceUrl, "-map", "0:V:0", "-map", "0:a:0?", "-c", "copy",
                 "-movflags", "+faststart", "-f", "mp4", output],
                cancellationToken).ConfigureAwait(false);
            await MediaSourceRead.RequireAvailableAsync(outcome, sourceUrl, clients, cancellationToken).ConfigureAwait(false);
            if (!outcome.Succeeded)
            {
                return false;
            }

            var file = File.OpenRead(output);
            await using (file.ConfigureAwait(false))
            {
                await store(file, cancellationToken).ConfigureAwait(false);
            }

            return true;
        }
        finally
        {
            File.Delete(output);
        }
    }
}
