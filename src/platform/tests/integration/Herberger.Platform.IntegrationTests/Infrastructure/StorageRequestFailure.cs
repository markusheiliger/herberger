using System.Net;
using Amazon.Runtime;

namespace Herberger.Platform.IntegrationTests.Infrastructure;

internal sealed class StorageRequestFailure(
    Func<HttpRequestMessage, bool> matches, HttpStatusCode statusCode, string? errorCode = null, bool includeObjectPath = false)
    : HttpClientFactory
{
    private int _enabled;

    public void FailRequests() => Volatile.Write(ref _enabled, 1);

    public void RestoreRequests() => Volatile.Write(ref _enabled, 0);

    public override HttpClient CreateHttpClient(IClientConfig clientConfig) => new(new Handler(this));

    private bool ShouldFail(HttpRequestMessage request) => Volatile.Read(ref _enabled) != 0 && matches(request);

    private sealed class Handler(StorageRequestFailure failure) : DelegatingHandler(new HttpClientHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return failure.ShouldFail(request)
                ? Task.FromResult(failure.CreateResponse(request))
                : base.SendAsync(request, cancellationToken);
        }
    }

    private HttpResponseMessage CreateResponse(HttpRequestMessage request) => new(statusCode)
    {
        Content = errorCode is null ? null : new StringContent(
            $"<Error><Code>{errorCode}</Code><Message>private storage diagnostic" +
            $"{(includeObjectPath ? ": " + System.Security.SecurityElement.Escape(request.RequestUri?.AbsolutePath) : "")}</Message></Error>",
            System.Text.Encoding.UTF8, "application/xml"),
    };
}
