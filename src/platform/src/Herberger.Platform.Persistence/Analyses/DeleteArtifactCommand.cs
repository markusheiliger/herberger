using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>Marks an artifact deleted when its version matches (FR-026). Returns the deleted artifact, or null when it changed or was already deleted.</summary>
public sealed record DeleteArtifactCommand(Guid Id, DateTimeOffset Now, int ExpectedVersion)
{
    public Task<ArtifactRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<ArtifactRow?>(new CommandDefinition(
            SqlResource.For<DeleteArtifactCommand>(),
            new { Id, Now, ExpectedVersion },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
