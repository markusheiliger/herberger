namespace Herberger.Platform.Processing.Media;

internal static class MediaSourceRead
{
    // Bound a stalled network read independently of the overall probe or remux timeout.
    public const string TimeoutMicroseconds = "30000000";

    public static void ThrowIfFailed(ProcessOutcome outcome)
    {
        // FFmpeg can exit successfully after a partial read. Inspect protocol errors even on exit code zero.
        if (outcome.StandardError.Split('\n').Any(line =>
            line.StartsWith("[http @ ", StringComparison.Ordinal) ||
            line.StartsWith("[https @ ", StringComparison.Ordinal) ||
            line.StartsWith("[tcp @ ", StringComparison.Ordinal) ||
            line.StartsWith("[tls @ ", StringComparison.Ordinal) ||
            line.Contains("Connection timed out", StringComparison.Ordinal)))
        {
            throw new IOException("The media source could not be read from the object store.");
        }
    }
}
