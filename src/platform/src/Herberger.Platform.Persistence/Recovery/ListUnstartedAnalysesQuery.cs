using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

/// <summary>Analyses that still need a workflow started or an existing workflow instance recorded.</summary>
public sealed record ListUnstartedAnalysesQuery(string DefinitionId, int Limit, Guid? After = null, Guid? AnalysisId = null)
{
    public async Task<IReadOnlyList<UnstartedAnalysis>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<UnstartedAnalysis>(new CommandDefinition(
            SqlResource.For<ListUnstartedAnalysesQuery>(),
            new { DefinitionId, Limit, After, AnalysisId },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }

    public sealed record UnstartedAnalysis
    {
        public Guid Id { get; init; }

        public string? ExistingInstanceId { get; init; }
    }
}
