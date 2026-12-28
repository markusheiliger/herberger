using Dapper;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Matches;

/// <summary>Archives a match and returns the withdrawn job IDs, or null if the match wasn't updated.</summary>
public sealed record ArchiveMatchCommand(Guid Id, DateTimeOffset Now, int ExpectedVersion)
{
    public async Task<IReadOnlyList<Guid>?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var updated = await session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<ArchiveMatchCommand>(),
            new { Id, Now, ExpectedVersion },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false) == 1;
        return updated
            ? await WithdrawAnalysisCommand.ForMatch(Id, Now).ExecuteAsync(session, cancellationToken).ConfigureAwait(false)
            : null;
    }
}
