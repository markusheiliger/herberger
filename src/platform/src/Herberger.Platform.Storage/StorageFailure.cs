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

    private static string DescribeOne(Exception exception) => exception switch
    {
        AmazonServiceException { StatusCode: not 0 } storage => $"object-store HTTP {(int)storage.StatusCode}",
        HttpRequestException { StatusCode: { } status } => $"HTTP {(int)status}",
        _ => exception.GetType().Name,
    };
}
