using System.Diagnostics;
using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Api.Routing;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
using Microsoft.AspNetCore.Authentication;
using Npgsql;

namespace Herberger.Platform.Api.Staff;

/// <summary>Correlates attempt requests and records their rejections without attributing foreign claims.</summary>
internal sealed partial class StaffAttemptRequests(
    RequestDelegate next, PlatformDatabase database, TimeProvider time, ILogger<StaffAttemptRequests> logger)
{
    internal const string AssociatedAttemptKey = "herberger.associated-attempt";

    public async Task InvokeAsync(HttpContext context)
    {
        JobAttemptRow? attempt = null;
        if (context.Request.Path.StartsWithSegments(ApiRoutes.StaffJob))
        {
            await context.AuthenticateAsync(PlatformClaims.JobScheme).ConfigureAwait(false);
            attempt = context.Items[StaffCredentialHandler.AttemptKey] as JobAttemptRow;
        }
        else if (context.Request.Path.StartsWithSegments(ApiRoutes.StaffManager)
            && Guid.TryParse(context.Request.RouteValues["attemptId"]?.ToString(), out var attemptId)
            && (await context.AuthenticateAsync(PlatformClaims.StaffManagerScheme).ConfigureAwait(false)).Succeeded)
        {
            var candidate = await database.ReadAsync(s => new GetJobAttemptQuery(attemptId).ExecuteAsync(s, context.RequestAborted), context.RequestAborted)
                .ConfigureAwait(false);
            if (candidate?.ManagerId == context.GetCurrentManager().Id)
            {
                attempt = candidate;
            }
        }

        if (attempt is null)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        context.Items[AssociatedAttemptKey] = attempt;
        using var activity = StartTrace(attempt.TraceId);
        context.Response.OnStarting(() => RecordResponseAsync(context, attempt));
        await next(context).ConfigureAwait(false);
    }

    internal static Activity? StartTrace(string traceId) =>
        Activity.Current?.TraceId.ToHexString() == traceId
            ? null
            : new Activity("Staff attempt").SetParentId(ActivityTraceId.CreateFromString(traceId.AsSpan()), ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded).Start();

    private async Task RecordResponseAsync(HttpContext context, JobAttemptRow attempt)
    {
        using var activity = StartTrace(attempt.TraceId);
        var status = context.Response.StatusCode;
        LogResponse(logger, context.Request.Method, status, attempt.Id, attempt.TraceId);
        if (status < StatusCodes.Status400BadRequest)
        {
            return;
        }

        var type = context.Items[ProblemMapping.ResponseTypeKey] as string ?? ProblemMapping.ForStatus(status).Type;
        try
        {
            await database.WriteAsync(s => new RecordAttemptRejectionCommand(attempt.Id, type, time.GetUtcNow()).ExecuteAsync(s, context.RequestAborted),
                context.RequestAborted).ConfigureAwait(false);
        }
        catch (NpgsqlException error)
        {
            LogAuditFailed(logger, error, attempt.Id, type);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Staff {Method} returned {Status} for attempt {AttemptId} (trace {AttemptTraceId}).")]
    internal static partial void LogResponse(ILogger logger, string method, int status, Guid attemptId, string attemptTraceId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recording rejection {ProblemType} for attempt {AttemptId} failed.")]
    private static partial void LogAuditFailed(ILogger logger, Exception exception, Guid attemptId, string problemType);
}
