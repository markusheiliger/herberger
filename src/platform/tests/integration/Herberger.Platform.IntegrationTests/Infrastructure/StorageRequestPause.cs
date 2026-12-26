using Amazon.Runtime;

namespace Herberger.Platform.IntegrationTests.Infrastructure;

internal sealed class StorageRequestPause(Func<HttpRequestMessage, bool> matches, bool afterResponse = false) : HttpClientFactory
{
    private readonly TaskCompletionSource _paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _resumed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _armed;

    public Task Paused => _paused.Task;

    public void Arm() => Volatile.Write(ref _armed, 1);

    public void Resume() => _resumed.TrySetResult();

    public override HttpClient CreateHttpClient(IClientConfig clientConfig) => new(new PauseHandler(this));

    private Task StallAsync(CancellationToken cancellationToken)
    {
        _paused.SetResult();
        return _resumed.Task.WaitAsync(cancellationToken);
    }

    private sealed class PauseHandler(StorageRequestPause pause) : DelegatingHandler(new HttpClientHandler())
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var stall = pause.Matches(request) && Interlocked.Exchange(ref pause._armed, 0) != 0;
            if (stall && !pause.AfterResponse)
            {
                await pause.StallAsync(cancellationToken);
            }

            var response = await base.SendAsync(request, cancellationToken);
            if (!stall || !pause.AfterResponse || !response.IsSuccessStatusCode)
            {
                return response;
            }

            var resumed = false;
            try
            {
                // Let RustFS commit the operation before withholding its reply from the SDK.
                await response.Content.LoadIntoBufferAsync(cancellationToken);
                await pause.StallAsync(cancellationToken);
                resumed = true;
                return response;
            }
            finally
            {
                if (!resumed)
                {
                    response.Dispose();
                }
            }
        }
    }

    private bool AfterResponse => afterResponse;

    private bool Matches(HttpRequestMessage request) => matches(request);
}
