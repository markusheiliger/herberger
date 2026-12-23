using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>Stores a waiting analysis only for an accepted, non-withdrawn video (FR-025–FR-027).</summary>
public sealed record CreateAnalysisCommand(Guid Id, Guid VideoId, Guid RequestedBy, DateTimeOffset Now)
{
    public async Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!await new LockAnalyzableVideoQuery(VideoId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        await session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<CreateAnalysisCommand>(),
            new { Id, VideoId, RequestedBy, Now },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return true;
    }
}
