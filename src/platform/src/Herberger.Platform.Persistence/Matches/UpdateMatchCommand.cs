using Dapper;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Teams;

namespace Herberger.Platform.Persistence.Matches;

/// <summary>Returns whether the coach can write and the new version if the conditional update succeeded.</summary>
public sealed record UpdateMatchCommand(Guid Id, Guid MemberId, string SecurityStamp, string Title, DateTimeOffset? KickoffAt, string? Notes, int ExpectedVersion)
{
    public async Task<(bool Authorized, int? Version)> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!await CoachWriteAccess.LockAsync(session, MemberId, SecurityStamp, null, Id, cancellationToken).ConfigureAwait(false))
        {
            return (false, null);
        }

        return await session.Connection.QuerySingleAsync<(bool Authorized, int? Version)>(new CommandDefinition(
            SqlResource.For<UpdateMatchCommand>(),
            new { Id, MemberId, Title, KickoffAt, Notes, ExpectedVersion },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }
}
