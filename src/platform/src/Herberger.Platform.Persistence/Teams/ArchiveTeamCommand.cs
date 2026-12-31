using Dapper;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Teams;

/// <summary>
/// Archives an active team and withdraws its unfinished analyses (FR-026). Returns the withdrawn jobs,
/// or null when the version is stale or the team is already archived.
/// </summary>
public sealed record ArchiveTeamCommand(Guid Id, DateTimeOffset Now, int ExpectedVersion)
{
    public async Task<IReadOnlyList<Guid>?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var version = await session.Connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            SqlResource.For<ArchiveTeamCommand>(),
            new { Id, Now, ExpectedVersion },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return version is null ? null : await WithdrawAnalysisCommand.ForTeam(Id, Now).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
    }
}
