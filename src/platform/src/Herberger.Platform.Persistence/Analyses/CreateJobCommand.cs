using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>Creates or reuses a job with declared resource needs (FR-028a). Returns null if the analysis is no longer active.</summary>
public sealed record CreateJobCommand(Guid Id, Guid AnalysisId, string Kind, decimal RequiredCpuCores, int RequiredMemoryMib, bool RequiresGpu, DateTimeOffset Now)
{
    public Task<Guid?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            SqlResource.For<CreateJobCommand>(),
            new { Id, AnalysisId, Kind, RequiredCpuCores, RequiredMemoryMib, RequiresGpu, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
