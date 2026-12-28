using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Domain.Authorization;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Persistence.AccessDenials;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Api.Authorization;

/// <summary>
/// Records every authorization-caused 401, 403 and 404 in the Access Denial audit (FR-005). Only the route
/// template is stored, never the values in the URL.
/// </summary>
public sealed partial class AccessDenialRecorder(PlatformDatabase database, TimeProvider time, ILogger<AccessDenialRecorder> logger)
{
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
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await database.WriteAsync(s => command.ExecuteAsync(s, CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (attempt < 3 && (ex is Npgsql.NpgsqlException { IsTransient: true } or TimeoutException))
            {
                LogRecordRetry(logger, command.Operation, attempt);
            }
            catch (Exception ex) when (ex is Npgsql.NpgsqlException or TimeoutException)
            {
                LogRecordFailed(logger, command.Operation, ex);
                return;
            }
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Retrying access denial for {Operation} after failed attempt {Attempt}")]
    private static partial void LogRecordRetry(ILogger logger, string operation, int attempt);
}
