using System.Globalization;
using System.Net;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Storage;
using Yarp.ReverseProxy.Forwarder;

namespace Herberger.Platform.Api.Media;

/// <summary>
/// Streams an authorized media read from the private object store (research R6): the endpoint authorizes first,
/// then this forwards the request with YARP to a 60-second presigned URL on the internal network. <c>Range</c>,
/// <c>If-Range</c> and conditional headers pass through, the response streams back unchanged, and a client that
/// disconnects cancels the upstream request. The presigned URL and store headers never reach the caller.
/// </summary>
public sealed class MediaReadForwarder(IHttpForwarder forwarder, ObjectStore objectStore) : IDisposable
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
        var target = new Uri(await objectStore.GetPresignedReadUrlAsync(key, head: HttpMethods.IsHead(context.Request.Method)).ConfigureAwait(false));
        var transformer = new PresignedTransformer(target);
        var error = await forwarder.SendAsync(
            context,
            target.GetLeftPart(UriPartial.Authority),
            _client,
            ForwarderRequestConfig.Empty,
            transformer).ConfigureAwait(false);
        if ((error != ForwarderError.None || transformer.UpstreamFailed) && !context.Response.HasStarted)
        {
            context.Response.Clear();
            context.Response.Headers.RetryAfter = "5";
            return ProblemMapping.Problem(ProblemTypes.DependencyUnavailable, "The media store is unavailable. Try again in a moment.");
        }

        if (!context.Response.HasStarted && transformer.ConditionalProblem is { } problem)
        {
            context.Response.ContentLength = null;
            if (problem == ProblemTypes.RangeNotSatisfiable && !context.Response.Headers.ContainsKey("Content-Range")
                && await objectStore.GetInfoAsync(key, context.RequestAborted).ConfigureAwait(false) is { } info)
            {
                context.Response.Headers.ContentRange = "bytes */" + info.SizeBytes.ToString(CultureInfo.InvariantCulture);
            }

            return ProblemMapping.Problem(problem);
        }

        return Results.Empty;
    }

    public void Dispose() => _client.Dispose();

    private sealed class PresignedTransformer(Uri target) : HttpTransformer
    {
        /// <summary>The store answered with an error other than a failed precondition or an unsatisfiable range.</summary>
        public bool UpstreamFailed { get; private set; }
        public ProblemType? ConditionalProblem { get; private set; }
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
            var proceed = await base.TransformResponseAsync(httpContext, proxyResponse, cancellationToken).ConfigureAwait(false);
            var headers = httpContext.Response.Headers;
            foreach (var name in headers.Keys.Where(k => k.StartsWith("x-amz-", StringComparison.OrdinalIgnoreCase) || k.Equals("Server", StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                headers.Remove(name);
            }

            headers.XContentTypeOptions = "nosniff";
            headers.Remove("Location");
            headers.Remove("Content-Location");
            if (proxyResponse is { StatusCode: >= HttpStatusCode.BadRequest })
            {
                // Store error bodies name the bucket and key, so they never reach the caller.
                headers.ContentLength = null;
                headers.Remove("Content-Type");
                ConditionalProblem = proxyResponse.StatusCode switch
                {
                    HttpStatusCode.PreconditionFailed => ProblemTypes.PreconditionFailed,
                    HttpStatusCode.RequestedRangeNotSatisfiable => ProblemTypes.RangeNotSatisfiable,
                    _ => null,
                };
                UpstreamFailed = ConditionalProblem is null;
                return false;
            }

            return proceed;
        }
    }
}
