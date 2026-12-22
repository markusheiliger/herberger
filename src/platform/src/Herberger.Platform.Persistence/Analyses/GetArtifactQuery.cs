using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>Loads one artifact that wasn't deleted; with a member, only when they may see its analysis.</summary>
public sealed record GetArtifactQuery(Guid Id, Guid? MemberId)
{
    public Task<ArtifactRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<ArtifactRow?>(new CommandDefinition(
            SqlResource.For<GetArtifactQuery>(),
            new { Id, MemberId },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
