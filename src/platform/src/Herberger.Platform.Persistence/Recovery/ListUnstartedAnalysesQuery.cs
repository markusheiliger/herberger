using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

/// <summary>Unfinished analyses without a recorded workflow, with the Workflow Core instance already started for them, if any (the Platform stopped between the two steps).</summary>
public static class ListUnstartedAnalysesQuery
{
    public static async Task<IReadOnlyList<UnstartedAnalysis>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<UnstartedAnalysis>(new CommandDefinition(
            SqlResource.For(typeof(ListUnstartedAnalysesQuery)),
            null,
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
