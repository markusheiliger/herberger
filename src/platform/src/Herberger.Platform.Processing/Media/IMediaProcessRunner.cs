namespace Herberger.Platform.Processing.Media;

/// <summary>Runs a supervised FFmpeg or ffprobe process.</summary>
public interface IMediaProcessRunner
{
    Task<ProcessOutcome> RunAsync(string tool, IReadOnlyList<string> arguments, CancellationToken cancellationToken, string? sourceUrl = null);
}
