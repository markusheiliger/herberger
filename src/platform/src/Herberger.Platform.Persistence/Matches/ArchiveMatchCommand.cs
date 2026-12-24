using Dapper;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Matches;

/// <summary>Archives a match and withdraws its unfinished analyses without deleting media (FR-026).</summary>
public sealed record ArchiveMatchCommand(Guid Id, DateTimeOffset Now)
{
    public async Task<IReadOnlyList<Guid>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var version = await session.Connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            SqlResource.For<ArchiveMatchCommand>(),
            new { Id, Now },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return version is null ? [] : await WithdrawAnalysisCommand.ForMatch(Id, Now)
            .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
    }
}
