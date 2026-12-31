using Herberger.Platform.Api.Problems;

namespace Herberger.Platform.Api.Readiness;

/// <summary>
/// Answers every request except health checks with <c>503 not-ready</c> until initialization has succeeded, and
/// serves <c>/health/ready</c> (FR-035, FR-039).
/// </summary>
public sealed class ReadinessMiddleware(RequestDelegate next, ReadinessGate gate)
{
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (IsHealthProbe(context.Request.Path))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        if (await gate.AllowsRequestsAsync(context.RequestAborted).ConfigureAwait(false))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        context.Response.Headers.RetryAfter = "5";
        await ProblemMapping.Problem(
            ProblemTypes.NotReady,
            "The club's Platform is starting or its initialization has not succeeded. Try again shortly; if it persists, tell the operator.")
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    internal static bool IsHealthProbe(PathString path) => path.Equals("/health/live") || path.Equals("/health/ready");
}

public static class ReadinessEndpoints
{
    /// <summary><c>GET /health/ready</c>: no authentication and no club data.</summary>
    public static IEndpointRouteBuilder MapReadiness(this IEndpointRouteBuilder app)
    {
        app.MapGet("/health/ready", async (ReadinessGate gate, CancellationToken cancellationToken) =>
        {
            var report = await gate.CheckAsync(cancellationToken).ConfigureAwait(false);
            return report.IsReady
                ? Results.Ok(new { status = report.Status })
                : Results.Json(new { status = report.Status, check = report.Check }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }).ExcludeFromDescription().AllowAnonymous();
        return app;
    }
}
