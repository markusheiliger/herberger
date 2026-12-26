namespace Herberger.Platform.Storage;

/// <summary>Bounds a storage attempt while keeping caller cancellation distinct from storage timeouts.</summary>
public static class StorageDeadline
{
    public static Task RunAsync(
        Func<CancellationToken, Task> operation, TimeSpan budget, TimeProvider time, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return RunAsync(async token =>
        {
            await operation(token).ConfigureAwait(false);
            return true;
        }, budget, time, cancellationToken);
    }

    public static async Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> operation, TimeSpan budget, TimeProvider time, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        using var deadline = new CancellationTokenSource(budget, time);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            var result = await operation(attempt.Token).ConfigureAwait(false);
            attempt.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException ex) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The object store did not confirm the operation before its deadline.", ex);
        }
    }
}
