using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Matches;

/// <summary>Loads one match. With <see cref="VisibleToMemberId"/> it returns the match only when that member may reach it: assigned to its team, and neither the team nor the match archived (data-model.md Authorization Rules).</summary>
public sealed record GetMatchQuery(Guid Id, Guid? VisibleToMemberId, bool IncludeArchived = false)
{
    public Task<MatchRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<MatchRow>(new CommandDefinition(
            SqlResource.For<GetMatchQuery>(),
            new { Id, VisibleToMemberId, IncludeArchived },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
