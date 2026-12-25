namespace Herberger.Platform.Processing.Media;

internal static class MediaSourceRead
{
    public static void RequireAvailable(ProcessOutcome outcome)
    {
        if (outcome.TimedOut)
        {
            throw new IOException("The tool timed out while processing the video source. Intake will retry.");
        }

        // Check even after a zero exit: the tool can return partial metadata or a shortened rendition.
        foreach (var line in outcome.StandardError.Split('\n'))
        {
            if (line.StartsWith("[tcp @ ", StringComparison.Ordinal)
                || line.StartsWith("[tls @ ", StringComparison.Ordinal)
                || ((line.StartsWith("[http @ ", StringComparison.Ordinal) || line.StartsWith("[https @ ", StringComparison.Ordinal))
                    && !line.Contains("HTTP error 416", StringComparison.Ordinal))
                || IsUnprefixedTransportError(line.TrimEnd('\r')))
            {
                throw new IOException("The object store could not serve the video source. Intake will retry.");
            }
        }
    }

    private static bool IsUnprefixedTransportError(string line)
    {
        // FFmpeg can report a failed HTTP read only in the input error, without a protocol log line.
        var separator = line.LastIndexOf(": ", StringComparison.Ordinal);
        return separator >= 0 && line.AsSpan(separator + 2) is
            "Connection reset by peer" or "Connection timed out" or "Server returned 5XX Server Error reply";
    }
}
