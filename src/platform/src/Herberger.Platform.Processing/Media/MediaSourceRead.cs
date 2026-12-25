using System.Net;
using System.Net.Http.Headers;

namespace Herberger.Platform.Processing.Media;

internal static class MediaSourceRead
{
    internal const string ClientName = "MediaSourceRead";

    public static async Task RequireAvailableAsync(
        ProcessOutcome outcome, string sourceUrl, IHttpClientFactory clients, CancellationToken cancellationToken)
    {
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

        if (outcome.TimedOut)
        {
            if (!await CanReadSourceAsync(sourceUrl, clients, cancellationToken).ConfigureAwait(false))
            {
                throw new IOException("The object store could not serve the video source after the media tool timed out. Intake will retry.");
            }

            throw new MediaToolTimeoutException();
        }
    }

    private static async Task<bool> CanReadSourceAsync(string sourceUrl, IHttpClientFactory clients, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        using var client = clients.CreateClient(ClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, sourceUrl);
        request.Headers.Range = new RangeHeaderValue(0, 0);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange is not { From: 0, To: 0 })
            {
                return false;
            }

            await using var body = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            return await body.ReadAsync(new byte[1], deadline.Token).ConfigureAwait(false) == 1;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
            || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // Do not propagate transport errors that may contain the presigned URL.
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    internal sealed class MediaToolTimeoutException() : TimeoutException("The media tool timed out while the source was available.");

    private static bool IsUnprefixedTransportError(string line)
    {
        // FFmpeg can report a failed HTTP read only in the input error, without a protocol log line.
        var separator = line.LastIndexOf(": ", StringComparison.Ordinal);
        return separator >= 0 && line.AsSpan(separator + 2) is
            "Connection reset by peer" or "Connection timed out" or "Server returned 5XX Server Error reply";
    }
}
