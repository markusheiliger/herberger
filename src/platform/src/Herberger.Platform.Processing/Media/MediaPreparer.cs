namespace Herberger.Platform.Processing.Media;

/// <summary>
/// Remuxes a video into a fast-start MP4 without re-encoding (FFmpeg stream copy) and stores it as the playback
/// rendition (research R10). Converting footage is the Client's job; the Platform only rewraps it.
/// </summary>
public sealed class MediaPreparer(IMediaProcessRunner supervisor, IHttpClientFactory clients)
{
    public const string PlaybackContentType = "video/mp4";

    internal string ScratchDirectory { get; init; } = Path.Combine(Path.GetTempPath(), "herberger-media");

    /// <summary>Returns false when FFmpeg can't rewrap the video.</summary>
    public async Task<bool> PrepareAsync(string sourceUrl, Func<Stream, CancellationToken, Task> store, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        Directory.CreateDirectory(ScratchDirectory);
        var output = Path.Combine(ScratchDirectory, $"{Guid.NewGuid():N}.mp4");
        var staging = Path.ChangeExtension(output, ".pending");
        var file = new FileStream(staging, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
        await using var lease = file.ConfigureAwait(false);
        // Publish the rendition name only after the shared file lock is held. FFmpeg writes through
        // its own descriptor; the cleanup worker must acquire an exclusive lock before unlinking.
        var scratch = staging;
        try
        {
            File.Move(staging, output);
            scratch = output;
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

            await store(file, cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            File.Delete(scratch);
        }
    }
}
