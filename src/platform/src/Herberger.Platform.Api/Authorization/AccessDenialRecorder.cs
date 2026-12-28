using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Domain.Authorization;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Persistence.AccessDenials;
using Herberger.Platform.Persistence.Sql;
using Npgsql;

namespace Herberger.Platform.Api.Authorization;

/// <summary>
/// Records every authorization-caused 401, 403 and 404 in the Access Denial audit (FR-005). Only the route
/// template is stored, never the values in the URL.
/// </summary>
public sealed partial class AccessDenialRecorder(PlatformDatabase database, TimeProvider time, ILogger<AccessDenialRecorder> logger)
{
    private const int MaxAttempts = 3;

    public async Task RecordAsync(HttpContext context, DenialReason reason)
    {
        ArgumentNullException.ThrowIfNull(context);
        var kind = context.User.GetCallerKind();
        var command = new RecordAccessDenialCommand(
            Ids.New(time),
            time.GetUtcNow(),
            kind,
            kind == CallerKind.Anonymous ? null : context.User.GetSubjectId(),
            OperationOf(context),
            reason);
        // Keep the audit independent of the caller disconnecting, but bound the delay to the denial response.
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await database.WriteAsync(s => command.ExecuteAsync(s, budget.Token), budget.Token).ConfigureAwait(false);
                    return;
                }
                catch (Exception ex) when (attempt < MaxAttempts && ex is (NpgsqlException { IsTransient: true } or TimeoutException))
                {
                    // The original commit may have succeeded; retry the same entry ID in a fresh transaction.
                    await Task.Delay(TimeSpan.FromMilliseconds(25 * attempt), budget.Token).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException
            || (ex is OperationCanceledException && budget.IsCancellationRequested))
        {
            LogRecordFailed(logger, command.Operation, ex);
        }
    }

    /// <summary>The method and route template, for example <c>GET /api/client/v1/matches/{matchId}</c>.</summary>
    public static string OperationOf(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var template = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
        return $"{context.Request.Method} {(template is null ? "(unmatched)" : "/" + template.TrimStart('/'))}";
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not record an access denial for {Operation}")]
    private static partial void LogRecordFailed(ILogger logger, string operation, Exception exception);
}
