using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.AccessDenials;

/// <summary>Removes Access Denial entries that occurred before <see cref="OlderThan"/> (90-day retention, FR-005).</summary>
public sealed record PurgeAccessDenialsCommand(DateTimeOffset OlderThan)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<PurgeAccessDenialsCommand>(), new { OlderThan }, session.Transaction, cancellationToken: cancellationToken));
    }
}
