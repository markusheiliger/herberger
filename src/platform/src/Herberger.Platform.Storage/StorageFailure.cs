using Amazon.Runtime;

namespace Herberger.Platform.Storage;

/// <summary>Describes failures without exporting exception messages, which can contain private S3 paths or response text.</summary>
public static class StorageFailure
{
    /// <summary>Returns only exception types and numeric HTTP statuses, including multipart failure causes.</summary>
    public static string Describe(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception is AggregateException aggregate
            ? string.Join("; ", aggregate.Flatten().InnerExceptions.Select(DescribeOne))
            : DescribeOne(exception);
    }

    /// <summary>Replaces a storage failure before it reaches a boundary that logs or persists exceptions.</summary>
    public static Exception Sanitize(string context, Exception exception, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var message = $"{context}: {Describe(exception)}";
        return exception switch
        {
            OperationCanceledException canceled => new OperationCanceledException(message, canceled.CancellationToken),
            TimeoutException => new TimeoutException(message),
            _ => new IOException(message),
        };
    }

    private static string DescribeOne(Exception exception) => exception switch
    {
        AmazonServiceException { StatusCode: not 0 } storage => $"object-store HTTP {(int)storage.StatusCode}",
        HttpRequestException { StatusCode: { } status } => $"HTTP {(int)status}",
        _ => exception.GetType().Name,
    };
}
