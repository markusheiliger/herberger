using System.Net;
using Amazon.Runtime;

namespace Herberger.Platform.IntegrationTests.Infrastructure;

internal sealed class StorageRequestFailure(
    Func<HttpRequestMessage, bool> matches, HttpStatusCode statusCode, string? errorCode = null, bool includeObjectPath = false,
    Func<HttpRequestMessage, Exception>? exception = null)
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
                ? failure.FailAsync(request)
                : base.SendAsync(request, cancellationToken);
        }
    }

    public static IOException PrivatePathFailure(HttpRequestMessage request) =>
        new($"Private storage failure at {Uri.UnescapeDataString(request.RequestUri?.PathAndQuery ?? "")}");

    private Task<HttpResponseMessage> FailAsync(HttpRequestMessage request) => exception is null
        ? Task.FromResult(CreateResponse(request))
        : Task.FromException<HttpResponseMessage>(exception(request));

    private HttpResponseMessage CreateResponse(HttpRequestMessage request) => new(statusCode)
    {
        Content = errorCode is null ? null : new StringContent(
            $"<Error><Code>{errorCode}</Code><Message>private storage diagnostic" +
            $"{(includeObjectPath ? ": " + System.Security.SecurityElement.Escape(request.RequestUri?.AbsolutePath) : "")}</Message></Error>",
            System.Text.Encoding.UTF8, "application/xml"),
    };
}
