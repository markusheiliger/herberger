using System.Net;
using Herberger.Platform.Storage;
using Microsoft.AspNetCore.Diagnostics;
using AmazonServiceException = Amazon.Runtime.AmazonServiceException;

namespace Herberger.Platform.Api.Problems;

/// <summary>
/// Turns an unreachable PostgreSQL or object store into a retryable <c>503</c> problem instead of a 500
/// (contracts/operations.md § Readiness).
/// </summary>
public sealed partial class DependencyFailureHandler(ILogger<DependencyFailureHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (DescribeDependencyFailure(exception) is not { } reason)
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        LogDependencyUnavailable(logger, reason);
        httpContext.Response.Headers.RetryAfter = "5";
        await ProblemMapping.Problem(
            ProblemTypes.DependencyUnavailable,
            "A service the Platform depends on is unavailable. Try again in a moment.")
            .ExecuteAsync(httpContext).ConfigureAwait(false);
        return true;
    }

    internal static string? DescribeDependencyFailure(Exception exception) => exception switch
    {
        StorageRequestException storage => storage.Outage,
        _ when ObjectStore.IsBucketUnavailable(exception) => "configured object-store bucket not found",
        Npgsql.NpgsqlException or TimeoutException or System.Net.Sockets.SocketException => PostgresOutage.Describe(exception),
        AmazonServiceException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } storage =>
            $"object-store access rejected (HTTP {(int)storage.StatusCode})",
        AmazonServiceException { StatusCode: HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests } storage =>
            $"object-store HTTP {(int)storage.StatusCode}",
        AmazonServiceException { StatusCode: >= HttpStatusCode.InternalServerError } => "object-store server error",
        HttpRequestException => "HTTP transport error",
        OperationCanceledException => null,
        _ => exception.InnerException is { } inner ? DescribeDependencyFailure(inner) : null,
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "A Platform request hit a dependency outage: {Reason}")]
    private static partial void LogDependencyUnavailable(ILogger logger, string reason);
}
