using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>Stores a new analysis in the waiting stage. Returns false unless the video is accepted and not deleted (data-model.md Video.inspection_state, FR-025).</summary>
public sealed record CreateAnalysisCommand(Guid Id, Guid VideoId, Guid RequestedBy, DateTimeOffset Now)
{
    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleAsync<bool>(new CommandDefinition(
            SqlResource.For<CreateAnalysisCommand>(),
            new { Id, VideoId, RequestedBy, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
