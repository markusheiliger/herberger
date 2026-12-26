namespace Herberger.Platform.Processing.Media;

/// <summary>
/// Remuxes a video into a fast-start MP4 without re-encoding (FFmpeg stream copy) and stores it as the playback
/// rendition (research R10). Converting footage is the Client's job; the Platform only rewraps it.
/// </summary>
public sealed class MediaPreparer(IMediaProcessRunner supervisor, IHttpClientFactory clients)
{
    public const string PlaybackContentType = "video/mp4";

    internal string ScratchDirectory { get; init; } = Path.Combine(Path.GetTempPath(), "herberger-media");

    /// <summary>Returns false when the footage cannot be rewrapped, and throws for retryable I/O failures.</summary>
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
                cancellationToken, sourceUrl).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (outcome.ScratchWriteFailed)
            {
                throw new IOException("FFmpeg could not write the playback scratch file. Check local disk space and permissions. Intake will retry.");
            }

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

    internal static bool IsScratchWriteError(ReadOnlySpan<char> prefix, ReadOnlySpan<char> tail)
    {
        var separator = tail.LastIndexOf(": ", StringComparison.Ordinal);
        // Only output-side diagnostics count; an input or codec failure is not a local write failure.
        return separator >= 0 && tail[(separator + 2)..] is
                ("No space left on device" or "Disk quota exceeded" or "Read-only file system"
                or "Permission denied" or "Input/output error" or "File too large" or "No such file or directory")
            && (prefix.StartsWith("[out#", StringComparison.Ordinal)
                || prefix.StartsWith("Error opening output", StringComparison.Ordinal)
                || prefix.StartsWith("Error muxing a packet", StringComparison.Ordinal)
                || prefix.StartsWith("Error writing header", StringComparison.Ordinal)
                || prefix.StartsWith("Error writing trailer", StringComparison.Ordinal)
                || prefix.StartsWith("Error closing file", StringComparison.Ordinal)
                || prefix.StartsWith("av_interleaved_write_frame()", StringComparison.Ordinal));
    }
}
