using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Matches;

/// <summary>Archives a match, which hides it and its media from coaches without deleting anything (FR-026). Returns the new version, or null when it was already archived.</summary>
public sealed record ArchiveMatchCommand(Guid Id, DateTimeOffset Now)
{
    public Task<int?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            SqlResource.For<ArchiveMatchCommand>(),
            new { Id, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
