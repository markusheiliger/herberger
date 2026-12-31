using Dapper;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Matches;

/// <summary>Archives a match at its expected version, hiding but not deleting its media (FR-026).</summary>
public sealed record ArchiveMatchCommand(Guid Id, DateTimeOffset Now, int ExpectedVersion)
{
    public async Task<IReadOnlyList<Guid>?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var version = await session.Connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            SqlResource.For<ArchiveMatchCommand>(),
            new { Id, Now, ExpectedVersion },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return version is null ? null : await WithdrawAnalysisCommand.ForMatch(Id, Now).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
    }
}
