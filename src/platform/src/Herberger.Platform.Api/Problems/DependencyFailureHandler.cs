using Microsoft.AspNetCore.Diagnostics;

namespace Herberger.Platform.Api.Problems;

/// <summary>
/// Turns an unreachable PostgreSQL or object store into a retryable <c>503</c> problem instead of a 500
/// (contracts/operations.md § Readiness).
/// </summary>
public sealed class DependencyFailureHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (!IsDependencyFailure(exception))
        {
            return false;
        }

        httpContext.Response.Headers.RetryAfter = "5";
        await ProblemMapping.Problem(
            ProblemTypes.DependencyUnavailable,
            "A service the Platform depends on is unavailable. Try again in a moment.")
            .ExecuteAsync(httpContext).ConfigureAwait(false);
        return true;
    }

    public static bool IsDependencyFailure(Exception exception) => exception switch
    {
        Npgsql.PostgresException => false,
        Npgsql.NpgsqlException or TimeoutException or System.Net.Sockets.SocketException => true,
        Amazon.Runtime.AmazonServiceException { StatusCode: >= System.Net.HttpStatusCode.InternalServerError } => true,
        HttpRequestException => true,
        _ => exception.InnerException is not null && IsDependencyFailure(exception.InnerException),
    };
}
