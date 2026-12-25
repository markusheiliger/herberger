using Dapper;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Matches;

/// <summary>Archives a match and withdraws its analysis jobs (FR-026).</summary>
public sealed record ArchiveMatchCommand(Guid Id, DateTimeOffset Now)
{
    public async Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var version = await session.Connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            SqlResource.For<ArchiveMatchCommand>(),
            new { Id, Now },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (version is null)
        {
            return false;
        }

        await WithdrawAnalysisCommand.ForMatch(Id, Now).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
