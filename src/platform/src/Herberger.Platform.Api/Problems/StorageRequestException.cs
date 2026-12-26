using Herberger.Platform.Storage;

namespace Herberger.Platform.Api.Problems;

// Classify at the storage boundary, before dropping the original exception and all its untrusted fields.
internal sealed class StorageRequestException(string operation, string failure, string? outage, bool bucketUnavailable)
    : InvalidOperationException($"{operation} failed: {failure}")
{
    public string? Outage { get; } = outage is null ? null : $"{operation}: {outage}";
    public bool BucketUnavailable { get; } = bucketUnavailable;

    public static Exception Sanitize(string operation, Exception exception, CancellationToken cancellationToken, bool classifyOutage = true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return exception is OperationCanceledException
            ? StorageFailure.Sanitize($"{operation} failed", exception, cancellationToken)
            : new StorageRequestException(operation, StorageFailure.Describe(exception),
                classifyOutage ? DependencyFailureHandler.DescribeDependencyFailure(exception) : null,
                ObjectStore.IsBucketUnavailable(exception));
    }
}
