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
        if (outcome.SourceReadFailed)
        {
            throw new IOException("The object store could not serve the video source. Intake will retry.");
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

    internal static bool IsTransportError(ReadOnlySpan<char> prefix, ReadOnlySpan<char> tail, bool rangeNotSatisfiable)
    {
        // FFmpeg can report a failed HTTP read only in the input error, without a protocol log line.
        return prefix.StartsWith("[tcp @ ", StringComparison.Ordinal)
            || prefix.StartsWith("[tls @ ", StringComparison.Ordinal)
            || (!rangeNotSatisfiable && (prefix.StartsWith("[http @ ", StringComparison.Ordinal)
                || prefix.StartsWith("[https @ ", StringComparison.Ordinal)))
            || tail.EndsWith(": Connection reset by peer", StringComparison.Ordinal)
            || tail.EndsWith(": Connection timed out", StringComparison.Ordinal)
            || tail.EndsWith(": Server returned 5XX Server Error reply", StringComparison.Ordinal);
    }
}
