using System.Net;
using System.Net.Http.Headers;
using Herberger.Platform.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using OpenTelemetry;

namespace Herberger.Platform.Processing.Media;

internal sealed class MediaSourceRead(string sourceUrl, IHttpClientFactory clients)
{
    internal const string ClientName = "MediaSourceRead";
    private static readonly TimeSpan _readTimeout = TimeSpan.FromSeconds(5);
    private int _pendingReads;
    private int _failed;

    public bool HasPendingRead => Volatile.Read(ref _pendingReads) != 0;
    public bool Failed => Volatile.Read(ref _failed) != 0;

    internal static async Task<string> PresignAsync(ObjectStore store, string key, string operation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string url;
        try
        {
            url = await store.GetPresignedReadUrlAsync(key, ObjectStore.ProcessingReadLifetime).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            throw StorageFailure.Sanitize($"Media source {operation} presign failed and will be retried", ex, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return url;
    }

    public async Task<ProcessOutcome> RunAsync(Func<string, Task<ProcessOutcome>> run, CancellationToken cancellationToken)
    {
        // Keep seeks and streaming, but observe the upstream I/O separately from tool-side backpressure.
        var path = $"/{Guid.NewGuid():N}";
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var client = clients.CreateClient(ClientName);
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelCore().ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        await using var host = app.ConfigureAwait(false);
        app.Run(async context =>
        {
            if (!HttpMethods.IsGet(context.Request.Method) || context.Request.Path != path)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            using var requestLifetime = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.Token);
            await ForwardAsync(context, client, requestLifetime.Token).ConfigureAwait(false);
        });
        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await run(app.Urls.Single() + path).ConfigureAwait(false);
        }
        finally
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
            using var shutdown = new CancellationTokenSource(_readTimeout);
            await app.StopAsync(shutdown.Token).ConfigureAwait(false);
        }
    }

    private async Task ForwardAsync(HttpContext context, HttpClient client, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, sourceUrl);
        if (RangeHeaderValue.TryParse(context.Request.Headers.Range, out var range))
        {
            request.Headers.Range = range;
        }

        try
        {
            using var response = await ReadAsync(
                ct => SendSourceRequestAsync(client, request, ct), cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                context.Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
                return;
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new SourceReadException();
            }

            context.Response.StatusCode = (int)response.StatusCode;
            context.Response.ContentLength = response.Content.Headers.ContentLength;
            context.Response.ContentType = response.Content.Headers.ContentType?.ToString();
            context.Response.Headers.ContentRange = response.Content.Headers.ContentRange?.ToString();
            await using var body = await ReadAsync(response.Content.ReadAsStreamAsync, cancellationToken).ConfigureAwait(false);
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = await ReadAsync(ct => body.ReadAsync(buffer.AsMemory(), ct).AsTask(), cancellationToken).ConfigureAwait(false)) != 0)
            {
                await context.Response.Body.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (SourceReadException)
        {
            Volatile.Write(ref _failed, 1);
            if (context.Response.HasStarted)
            {
                context.Abort();
            }
            else
            {
                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            }
        }
    }

    private async Task<T> ReadAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_readTimeout);
        Interlocked.Increment(ref _pendingReads);
        try
        {
            return await read(deadline.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
            || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Volatile.Write(ref _failed, 1);
            throw new SourceReadException();
        }
        finally
        {
            Interlocked.Decrement(ref _pendingReads);
        }
    }

    private sealed class SourceReadException : IOException
    {
    }

    public static async Task RequireAvailableAsync(
        ProcessOutcome outcome, string sourceUrl, IHttpClientFactory clients, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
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
        deadline.CancelAfter(_readTimeout);
        using var client = clients.CreateClient(ClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, sourceUrl);
        request.Headers.Range = new RangeHeaderValue(0, 0);
        try
        {
            using var response = await SendSourceRequestAsync(client, request, deadline.Token).ConfigureAwait(false);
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

    private static async Task<HttpResponseMessage> SendSourceRequestAsync(
        HttpClient client, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Factory logging is disabled separately; HTTP spans can still capture the private object path.
        using var suppression = SuppressInstrumentationScope.Begin();
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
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
