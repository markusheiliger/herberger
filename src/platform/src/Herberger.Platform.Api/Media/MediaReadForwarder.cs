using System.Net;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Storage;
using OpenTelemetry;
using Yarp.ReverseProxy.Forwarder;

namespace Herberger.Platform.Api.Media;

/// <summary>
/// Streams an authorized media read from the private object store (research R6): the endpoint authorizes first,
/// then this forwards the request with YARP to a 60-second presigned URL on the internal network. <c>Range</c>,
/// <c>If-Range</c> and conditional headers pass through, successful reads stream back, and a client that
/// disconnects cancels the upstream request. The presigned URL and store headers never reach the caller.
/// </summary>
public sealed partial class MediaReadForwarder(IHttpForwarder forwarder, ObjectStore objectStore, ILogger<MediaReadForwarder> logger) : IDisposable
{
    private static readonly string[] _forwardedRequestHeaders =
        ["Range", "If-Range", "If-Match", "If-None-Match", "If-Modified-Since", "If-Unmodified-Since"];

    private readonly HttpMessageInvoker _client = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        UseCookies = false,
        ActivityHeadersPropagator = null,
        ConnectTimeout = TimeSpan.FromSeconds(15),
    });

    public async Task<IResult> ForwardAsync(HttpContext context, string key)
    {
        ArgumentNullException.ThrowIfNull(context);
        Uri target;
        try
        {
            context.RequestAborted.ThrowIfCancellationRequested();
            target = new Uri(await objectStore.GetPresignedReadUrlAsync(key, head: HttpMethods.IsHead(context.Request.Method)).ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            throw StorageRequestException.Sanitize("Media read presign", ex, context.RequestAborted);
        }

        var transformer = new PresignedTransformer(target);
        ForwarderError error;
        // Outbound HTTP spans can retain the object path even when query strings are redacted.
        using (SuppressInstrumentationScope.Begin())
        {
            error = await forwarder.SendAsync(
                context,
                target.GetLeftPart(UriPartial.Authority),
                _client,
                ForwarderRequestConfig.Empty,
                transformer).ConfigureAwait(false);
        }

        if (context.RequestAborted.IsCancellationRequested)
        {
            return Results.Empty;
        }

        if (transformer.UpstreamFailureStatus is { } status)
        {
            LogUpstreamFailure(logger, (int)status);
        }

        if (error != ForwarderError.None)
        {
            LogTransportFailure(logger, error);
        }

        if ((error != ForwarderError.None || transformer.UpstreamFailureStatus is not null) && !context.Response.HasStarted)
        {
            context.Response.Clear();
            context.Response.Headers.RetryAfter = "5";
            return ProblemMapping.Problem(ProblemTypes.DependencyUnavailable, "The media store is unavailable. Try again in a moment.");
        }

        return transformer.ReadProblem is { } problem ? ProblemMapping.Problem(problem) : Results.Empty;
    }

    public void Dispose() => _client.Dispose();

    [LoggerMessage(Level = LogLevel.Warning, Message = "The media store returned HTTP {UpstreamStatus} for an authorized read")]
    private static partial void LogUpstreamFailure(ILogger logger, int upstreamStatus);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Media forwarding failed during an authorized read: {ForwarderError}")]
    private static partial void LogTransportFailure(ILogger logger, ForwarderError forwarderError);

    private sealed class PresignedTransformer(Uri target) : HttpTransformer
    {
        /// <summary>The store answered with an error other than a failed precondition or an unsatisfiable range.</summary>
        public HttpStatusCode? UpstreamFailureStatus { get; private set; }

        public ProblemType? ReadProblem { get; private set; }

        public override ValueTask TransformRequestAsync(
            HttpContext httpContext, HttpRequestMessage proxyRequest, string destinationPrefix, CancellationToken cancellationToken)
        {
            proxyRequest.RequestUri = target;
            proxyRequest.Headers.Clear();
            foreach (var name in _forwardedRequestHeaders)
            {
                if (httpContext.Request.Headers.TryGetValue(name, out var values))
                {
                    proxyRequest.Headers.TryAddWithoutValidation(name, values.ToArray());
                }
            }

            return ValueTask.CompletedTask;
        }

        public override async ValueTask<bool> TransformResponseAsync(
            HttpContext httpContext, HttpResponseMessage? proxyResponse, CancellationToken cancellationToken)
        {
            var protocolProblem = proxyResponse?.StatusCode switch
            {
                HttpStatusCode.PreconditionFailed => ProblemTypes.PreconditionFailed,
                HttpStatusCode.RequestedRangeNotSatisfiable => ProblemTypes.RangeNotSatisfiable,
                _ => null,
            };
            var headers = httpContext.Response.Headers;
            if (protocolProblem is not null && HttpMethods.IsGet(httpContext.Request.Method))
            {
                // The Platform owns the replacement body; do not copy the store's body or its representation headers.
                if (protocolProblem == ProblemTypes.RangeNotSatisfiable && proxyResponse?.Content.Headers.ContentRange is { } range)
                {
                    headers.ContentRange = range.ToString();
                }

                ReadProblem = protocolProblem;
                return false;
            }

            var proceed = await base.TransformResponseAsync(httpContext, proxyResponse, cancellationToken).ConfigureAwait(false);
            foreach (var name in headers.Keys.Where(k => k.StartsWith("x-amz-", StringComparison.OrdinalIgnoreCase) || k.Equals("Server", StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                headers.Remove(name);
            }

            headers.Remove("Location");
            headers.Remove("Content-Location");
            headers.Remove("Link");
            headers.XContentTypeOptions = "nosniff";
            if (proxyResponse is { StatusCode: >= HttpStatusCode.MultipleChoices and not HttpStatusCode.NotModified })
            {
                // Store error and redirect bodies may name the bucket and key.
                headers.ContentLength = 0;
                headers.Remove("Content-Type");
                if (protocolProblem is null)
                {
                    UpstreamFailureStatus = proxyResponse.StatusCode;
                }

                return false;
            }

            return proceed;
        }
    }
}
