using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>The inputs a job may read: the accepted video's playback file, and for render jobs also the detection results. Deleted media is never listed.</summary>
public sealed record ListJobInputsQuery(Guid JobId)
{
    public async Task<IReadOnlyList<JobInputRow>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<JobInputRow>(new CommandDefinition(
            SqlResource.For<ListJobInputsQuery>(),
            new { JobId },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }
}
