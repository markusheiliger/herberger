using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Matches;

/// <summary>Updates a match that isn't archived. Returns the new version, or null when the version is stale.</summary>
public sealed record UpdateMatchCommand(Guid Id, string Title, DateTimeOffset? KickoffAt, string? Notes, int ExpectedVersion)
{
    public Task<int?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            SqlResource.For<UpdateMatchCommand>(),
            new { Id, Title, KickoffAt, Notes, ExpectedVersion },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
