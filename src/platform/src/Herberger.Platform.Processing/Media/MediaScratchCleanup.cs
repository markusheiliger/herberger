using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Herberger.Platform.Processing.Media;

internal sealed partial class MediaScratchCleanup(MediaPreparer preparer, ILogger<MediaScratchCleanup> logger) : BackgroundService
{
    private const int BatchSize = 32;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var scanned = 0;
            foreach (var path in Directory.EnumerateFiles(preparer.ScratchDirectory))
            {
                stoppingToken.ThrowIfCancellationRequested();
                var extension = Path.GetExtension(path);
                if ((extension == ".mp4" || (extension == ".pending" && File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddMinutes(-1))) &&
                    Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _))
                {
                    Reclaim(path);
                }
                catch (DirectoryNotFoundException)
                {
                    // No preparation has created the scratch directory yet.
                }

                if (++scanned == BatchSize)
                {
                    scanned = 0;
                    await Task.Delay(TimeSpan.FromMilliseconds(100), stoppingToken).ConfigureAwait(false);
                }
            }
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not scan local playback scratch files at startup")]
    private static partial void LogScanFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Could not claim a playback scratch file; it may still be in use")]
    private static partial void LogSkipped(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not remove a playback scratch file")]
    private static partial void LogRemovalFailed(ILogger logger, Exception exception);
}
