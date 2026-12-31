using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Matches;

/// <summary>Archives a match at its expected version, hiding but not deleting its media (FR-026).</summary>
public sealed record ArchiveMatchCommand(Guid Id, DateTimeOffset Now, int ExpectedVersion)
{
    public Task<int?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            SqlResource.For<ArchiveMatchCommand>(),
            new { Id, Now, ExpectedVersion },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
