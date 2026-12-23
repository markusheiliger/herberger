using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Revokes an active registration and, in the same statement, ends every open attempt it claimed as failed, which invalidates their job credentials. Returns null when the registration wasn't active.</summary>
public sealed record RevokeManagerCommand(Guid Id, Guid RevokedBy, string Reason, DateTimeOffset Now)
{
    public async Task<IReadOnlyList<EndedAttempt>?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        // Take the lock before the statement that reads attempts so its snapshot includes any claim we waited for.
        if (await new LockActiveManagerQuery(Id).ExecuteAsync(session, cancellationToken).ConfigureAwait(false) is null)
        {
            return null;
        }

        var rows = (await session.Connection.QueryAsync<RevokedRow>(new CommandDefinition(
            SqlResource.For<RevokeManagerCommand>(),
            new { Id, RevokedBy, Reason, Now },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList();
        return rows.Count == 0
            ? null
            : rows.Where(r => r.AttemptId is not null).Select(r => new EndedAttempt(r.AttemptId!.Value, r.JobId!.Value)).ToList();
    }

    private sealed record RevokedRow(Guid ManagerId, Guid? AttemptId, Guid? JobId);
}
