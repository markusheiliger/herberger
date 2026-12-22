using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>What the outcome email of an analysis needs: the requesting member, whether they still coach the team, and the names shown in the email (FR-038a, FR-038b).</summary>
public sealed record GetAnalysisNotificationQuery(Guid AnalysisId)
{
    public async Task<AnalysisNotification?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var row = await session.Connection.QuerySingleOrDefaultAsync<NotificationRow>(new CommandDefinition(
            SqlResource.For<GetAnalysisNotificationQuery>(),
            new { AnalysisId },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        var member = await new Members.GetMemberForAuthQuery(row.RequestedBy, null).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        return new AnalysisNotification(member, row.StillCoachesTeam, row.VideoName, row.MatchTitle, row.TeamName);
    }

    private sealed record NotificationRow
    {
        public Guid RequestedBy { get; init; }

        public bool StillCoachesTeam { get; init; }

        public string VideoName { get; init; } = string.Empty;

        public string MatchTitle { get; init; } = string.Empty;

        public string TeamName { get; init; } = string.Empty;
    }
}
