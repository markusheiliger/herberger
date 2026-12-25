using Dapper;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Teams;

/// <summary>
/// Archives an active team, which hides it from coaches (data-model.md Team.archived_at, FR-026). Returns the
/// result of the archive, false when the version is stale or the team is already archived.
/// </summary>
public sealed record ArchiveTeamCommand(Guid Id, DateTimeOffset Now, int ExpectedVersion)
{
    public async Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var version = await session.Connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            SqlResource.For<ArchiveTeamCommand>(),
            new { Id, Now, ExpectedVersion },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (version is null)
        {
            return false;
        }

        await WithdrawAnalysisCommand.ForTeam(Id, Now).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
