using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Herberger.Platform.Processing.Media;

internal sealed partial class MediaScratchCleanup(MediaPreparer preparer, TimeProvider time, ILogger<MediaScratchCleanup> logger) : BackgroundService
{
    private const int BatchSize = 32;
    private static readonly TimeSpan _pendingGrace = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_pendingGrace, time);
        do
        {
            await SweepAsync(stoppingToken).ConfigureAwait(false);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private async Task SweepAsync(CancellationToken stoppingToken)
    {
        try
        {
            var scanned = 0;
            var cutoff = (time.GetUtcNow() - _pendingGrace).UtcDateTime;
            foreach (var path in Directory.EnumerateFiles(preparer.ScratchDirectory))
            {
                stoppingToken.ThrowIfCancellationRequested();
                var extension = Path.GetExtension(path);
                if ((extension == ".mp4" || (extension == ".pending" && File.GetLastWriteTimeUtc(path) <= cutoff)) &&
                    Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _))
                {
                    Reclaim(path);
                }
                if (++scanned == BatchSize)
                {
                    scanned = 0;
                    await Task.Delay(TimeSpan.FromMilliseconds(100), time, stoppingToken).ConfigureAwait(false);
                }
            }
        }
        catch (DirectoryNotFoundException)
        {
            // No preparation has created the scratch directory yet.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogScanFailed(logger, ex);
        }
    }

    private void Reclaim(string path)
    {
        FileStream exclusive;
        try
        {
            exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex)
        {
            // Active preparations hold the file open; they remove it themselves.
            LogSkipped(logger, ex);
            return;
        }
        catch (UnauthorizedAccessException ex)
        {
            LogRemovalFailed(logger, ex);
            return;
        }

        try
        {
            using (exclusive)
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogRemovalFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not scan local playback scratch files; cleanup will retry")]
    private static partial void LogScanFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Could not claim a playback scratch file; it may still be in use")]
    private static partial void LogSkipped(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not remove a playback scratch file")]
    private static partial void LogRemovalFailed(ILogger logger, Exception exception);
}
