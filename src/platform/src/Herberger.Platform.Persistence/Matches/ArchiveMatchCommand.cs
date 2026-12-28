using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Matches;

/// <summary>Archives a match at the expected version. Returns false if it is already archived or the version no longer matches.</summary>
public sealed record ArchiveMatchCommand(Guid Id, DateTimeOffset Now, int ExpectedVersion)
{
    public async Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return await session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<ArchiveMatchCommand>(),
            new { Id, Now, ExpectedVersion },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false) == 1;
    }
}
