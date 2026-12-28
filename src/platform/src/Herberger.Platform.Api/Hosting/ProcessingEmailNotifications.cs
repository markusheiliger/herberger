using Herberger.Platform.Domain.Notifications;
using Herberger.Platform.Email;
using Herberger.Platform.Email.Outbox;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Processing;

namespace Herberger.Platform.Api.Hosting;

internal sealed class ProcessingEmailNotifications(EmailOutbox outbox) : IProcessingNotifications
{
    public Task ManagerRevokedAsync(DbSession session, string recipient, string managerName, CancellationToken cancellationToken) =>
        outbox.EnqueueAsync(
            session,
            EmailTemplate.ManagerRevoked,
            recipient,
            new Dictionary<string, string?> { ["managerName"] = managerName },
            cancellationToken);

    public async Task AnalysisSettledAsync(DbSession session, Guid analysisId, string? failureReason, CancellationToken cancellationToken)
    {
        var context = await new GetAnalysisNotificationQuery(analysisId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        var recipient = context is null ? null : NotificationRules.AnalysisOutcomeRecipient(context.Requester, context.StillCoachesTeam);
        if (recipient is null)
        {
            return;
        }

        await outbox.EnqueueAsync(
            session,
            failureReason is null ? EmailTemplate.AnalysisCompleted : EmailTemplate.AnalysisFailed,
            recipient.Email,
            new Dictionary<string, string?>
            {
                ["videoName"] = context!.VideoName,
                ["matchTitle"] = context.MatchTitle,
                ["teamName"] = context.TeamName,
                ["failureReason"] = failureReason,
            },
            cancellationToken).ConfigureAwait(false);
    }
}
