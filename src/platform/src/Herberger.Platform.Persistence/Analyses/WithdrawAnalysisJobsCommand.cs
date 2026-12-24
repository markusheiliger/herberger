using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

internal sealed record WithdrawAnalysisJobsCommand(Guid[] AnalysisIds, DateTimeOffset Now)
{
    public async Task<IReadOnlyList<Guid>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        var jobs = await session.Connection.QueryAsync<Guid>(new CommandDefinition(
            SqlResource.For<WithdrawAnalysisJobsCommand>(), new { AnalysisIds, Now }, session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return jobs.AsList();
    }
}
