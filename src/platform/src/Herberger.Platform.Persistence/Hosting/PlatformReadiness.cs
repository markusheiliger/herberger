namespace Herberger.Platform.Persistence.Hosting;

/// <summary>
/// Signals once that the Platform became ready: initialization succeeded and the database and object store are
/// reachable. Background processing waits for it, so nothing runs against a database that initialization hasn't
/// prepared (FR-035, research R8). Readiness is decided by the Api's readiness gate, which raises this signal.
/// </summary>
public sealed class PlatformReadiness
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsReady => _ready.Task.IsCompleted;

    public void MarkReady() => _ready.TrySetResult();

    public Task WhenReadyAsync(CancellationToken cancellationToken) => _ready.Task.WaitAsync(cancellationToken);
}
