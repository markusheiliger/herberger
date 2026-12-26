using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>Stores a processing result, or returns the existing artifact of the same Artifact.analysis_id and Artifact.kind, so a duplicate outcome creates no second artifact (FR-031).</summary>
public sealed record CreateArtifactCommand(Guid Id, Guid AnalysisId, Guid JobAttemptId, string Kind, string ObjectKey, string ContentType, long SizeBytes, DateTimeOffset Now)
{
    public async Task<Guid> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var artifactId = await session.Connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            SqlResource.For<CreateArtifactCommand>(),
            new { Id, AnalysisId, JobAttemptId, Kind, ObjectKey, ContentType, SizeBytes, Now },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return artifactId ?? throw new InvalidOperationException($"Attempt {JobAttemptId} does not belong to analysis {AnalysisId}.");
    }
}
