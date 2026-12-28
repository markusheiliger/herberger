using System.Globalization;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Notifications;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Email;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
using Microsoft.Extensions.Logging;
using WorkflowCore.Interface;

namespace Herberger.Platform.Processing.Jobs;

public enum ClaimStatus
{
    Claimed,
    NotFound,
    Conflict,
    ManagerInactive,
}

public sealed record ClaimResult(ClaimStatus Status, Guid AttemptId, DateTimeOffset ClaimExpiresAt);

/// <summary>The data of a <see cref="JobCoordinator.AttemptEndedEvent"/>, keyed by the job's ID.</summary>
public sealed record AttemptEndedData(Guid AttemptId, string Result);

/// <summary>
/// Coordinates jobs for Staff Managers; it never runs detection or rendering itself (FR-032). Every attempt that
/// ends — by outcome, release, expiry or revocation — settles its job in the same transaction: the job succeeds, is
/// made available again, or after <see cref="Job.MaxAttempts"/> attempts fails and captures the eligible opted-in
/// administrators at failure time (FR-030, FR-038a, FR-038b). Later transactions queue one outbox row per captured
/// recipient in bounded pages and checkpoint each page atomically. After settlement commits, a Workflow Core
/// <see cref="AttemptEndedEvent"/> keyed by the job is published (research R7).
/// </summary>
public sealed partial class JobCoordinator(
    PlatformDatabase database,
    IEmailOutbox outbox,
    IWorkflowHost workflows,
    TimeProvider time,
    ILogger<JobCoordinator> logger)
{
    public const string AttemptEndedEvent = "job-attempt-ended";

    /// <summary>Claims a job for a Manager with a guarded update; of concurrent claimants exactly one wins (SC-010).</summary>
    public Task<ClaimResult> ClaimAsync(Guid jobId, Guid managerId, byte[] credentialHash, CancellationToken cancellationToken) =>
        database.WriteAsync(
            async session =>
            {
                if (await new GetActiveManagerForUpdateQuery(managerId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false) is null)
                {
                    return new ClaimResult(ClaimStatus.ManagerInactive, default, default);
                }

                if (!await LockJobAnalysisQuery.ForJob(jobId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false))
                {
                    return new ClaimResult(ClaimStatus.NotFound, default, default);
                }

                var row = await new GetJobForUpdateQuery(jobId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                if (row is null)
                {
                    return new ClaimResult(ClaimStatus.NotFound, default, default);
                }

                var claimed = row.ToJob().Claim();
                if (!claimed.IsSuccess)
                {
                    return new ClaimResult(ClaimStatus.Conflict, default, default);
                }

                var grantedAt = time.GetUtcNow();
                var attemptId = Ids.New(time);
                if (!await new ClaimJobCommand(jobId, row.Version, claimed.Value, attemptId, managerId, credentialHash, grantedAt)
                    .ExecuteAsync(session, cancellationToken).ConfigureAwait(false))
                {
                    return new ClaimResult(ClaimStatus.Conflict, default, default);
                }

                var stage = row.ToJob().Kind == JobKind.Detection ? AnalysisStage.Detecting : AnalysisStage.Rendering;
                await AdvanceAsync(session, row.AnalysisId, stage, grantedAt, cancellationToken).ConfigureAwait(false);
                return new ClaimResult(ClaimStatus.Claimed, attemptId, JobAttempt.ExpiresAt(grantedAt, null));
            },
            cancellationToken);

    /// <summary>Releases a Manager's own unexpired claim as a failed attempt. Returns false when there is no such claim.</summary>
    public async Task<bool> ReleaseAsync(Guid attemptId, Guid managerId, CancellationToken cancellationToken)
    {
        var ended = await database.WriteAsync(
            async session =>
            {
                if (await new GetActiveManagerForUpdateQuery(managerId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false) is null)
                {
                    return [];
                }

                if (!await LockJobAnalysisQuery.ForOwnedOpenAttempt(attemptId, managerId)
                        .ExecuteAsync(session, cancellationToken).ConfigureAwait(false) ||
                    !await new LockOwnedOpenJobAttemptQuery(attemptId, managerId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false))
                {
                    return [];
                }

                var now = time.GetUtcNow();
                var attempt = await new ReleaseClaimCommand(attemptId, managerId, JobAttempt.ReleasedReason, now)
                    .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                if (attempt is null)
                {
                    return [];
                }

                return await SettleAsync(session, [attempt], AttemptResult.Failed, JobAttempt.ReleasedReason, cancellationToken).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
        await PublishAsync(ended, AttemptResult.Failed).ConfigureAwait(false);
        return ended.Count > 0;
    }

    /// <summary>Records progress and renews the claim; returns the new expiry, or null when the attempt already ended.</summary>
    public Task<DateTimeOffset?> ReportProgressAsync(Guid attemptId, short? percent, CancellationToken cancellationToken) =>
        database.WriteAsync<DateTimeOffset?>(async session =>
        {
            if (await new LockActiveJobAttemptQuery(attemptId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false) is null)
            {
                return null;
            }

            var now = time.GetUtcNow();
            return await new RecordProgressCommand(attemptId, percent, now).ExecuteAsync(session, cancellationToken).ConfigureAwait(false)
                ? JobAttempt.ExpiresAt(now, now)
                : null;
        }, cancellationToken);

    /// <summary>
    /// Resolves a validation failure against current claim state, serialized with outcome writes. An open claim
    /// can receive the validation error; a settled claim instead returns its saved outcome, if any.
    /// </summary>
    public Task<(bool CanReport, string? Stored)> CheckOutcomeReportAsync(Guid attemptId, CancellationToken cancellationToken) =>
        database.WriteAsync<(bool CanReport, string? Stored)>(async session =>
        {
            var current = await new LockActiveJobAttemptQuery(attemptId, LockAnalysis: true)
                .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
            var canReport = current is { EndedAt: null } && !JobAttempt.IsExpired(current.ClaimedAt, current.LastProgressAt, time.GetUtcNow());
            return (canReport, current?.OutcomePayload);
        }, cancellationToken);

    /// <summary>
    /// Stores the first outcome of an attempt and settles its job. A repeated report changes nothing and returns
    /// the stored outcome (FR-031). Returns null when the attempt ended without an outcome.
    /// </summary>
    public async Task<string?> ReportOutcomeAsync(
        Guid attemptId, AttemptResult result, string? failureReason, Func<DateTimeOffset, string> createPayload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(createPayload);
        var (stored, ended) = await database.WriteAsync<(string? Stored, IReadOnlyList<EndedAttempt> Ended)>(
            async session =>
            {
                var existing = await new LockActiveJobAttemptQuery(attemptId, LockAnalysis: true)
                    .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                if (existing is null || existing.EndedAt is not null)
                {
                    return (existing?.OutcomePayload, []);
                }

                var now = time.GetUtcNow();
                var payloadJson = createPayload(now);
                var attempt = await new RecordOutcomeCommand(attemptId, EnumText.ToText(result), failureReason, payloadJson, now)
                    .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                if (attempt is null)
                {
                    return (null, []);
                }

                var settled = await SettleAsync(session, [attempt], result, failureReason, cancellationToken).ConfigureAwait(false);
                return (payloadJson, settled);
            },
            cancellationToken).ConfigureAwait(false);
        await PublishAsync(ended, result).ConfigureAwait(false);
        return stored;
    }

    /// <summary>Ends one batch of claims without progress for 5 minutes as expired (FR-030).</summary>
    public Task<int> ExpireStaleClaimsAsync(CancellationToken cancellationToken) =>
        SettleClaimsAsync(revoked: false, cancellationToken);

    /// <summary>Ends one batch of open claims belonging to revoked registrations.</summary>
    public Task<int> SettleRevokedClaimsAsync(CancellationToken cancellationToken) =>
        SettleClaimsAsync(revoked: true, cancellationToken);

    private async Task<int> SettleClaimsAsync(bool revoked, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var result = revoked ? AttemptResult.Failed : AttemptResult.Expired;
        var reason = revoked ? JobAttempt.RevokedReason : JobAttempt.ExpiredReason;
        Guid[] settling = [];
        IReadOnlyList<EndedAttempt> ended;
        try
        {
            ended = await database.WriteAsync(
                async session =>
                {
                    var swept = await new ExpireStaleClaimsCommand(now - JobAttempt.ClaimLifetime, reason, now, revoked)
                        .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                    if (revoked)
                    {
                        settling = [.. swept.Select(attempt => attempt.ManagerId).Distinct()];
                    }

                    var attempts = await SettleAsync(session, [.. swept.Select(attempt => new EndedAttempt(attempt.AttemptId, attempt.JobId))],
                        result, reason, cancellationToken).ConfigureAwait(false);
                    if (settling.Length > 0)
                    {
                        await new MarkRevocationSettlementCommand(settling, Retrying: false).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                    }

                    return attempts;
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (settling.Length > 0 && exception is not OperationCanceledException)
        {
            LogSettlementRetry(logger, exception);
            await database.WriteAsync(
                session => new MarkRevocationSettlementCommand(settling, Retrying: true).ExecuteAsync(session, cancellationToken),
                cancellationToken).ConfigureAwait(false);
            throw;
        }

        await PublishAsync(ended, result).ConfigureAwait(false);
        return ended.Count;
    }

    /// <summary>
    /// Revokes a registration immediately and queues the revocation email to its contact address. The sweep
    /// settles its open attempts separately (User Story 5 scenario 2, FR-038a). Returns false
    /// when the registration doesn't exist or was already revoked.
    /// </summary>
    public async Task<bool> RevokeManagerAsync(DbSession session, Guid managerId, Guid revokedBy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.Transaction is null)
        {
            throw new InvalidOperationException("Revoking a Staff Manager requires a transaction.");
        }

        var now = time.GetUtcNow();
        var manager = await new GetActiveManagerForUpdateQuery(managerId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        if (manager is null)
        {
            return false;
        }

        if (!await new RevokeManagerCommand(managerId, revokedBy, now).ExecuteAsync(session, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("A locked active Staff Manager registration changed unexpectedly.");
        }

        await outbox.EnqueueAsync(
            session,
            EmailTemplate.ManagerRevoked,
            NotificationRules.ManagerRevokedRecipient(manager.ContactEmail),
            new Dictionary<string, string?>(),
            cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task<IReadOnlyList<EndedAttempt>> SettleAsync(
        DbSession session, IReadOnlyList<EndedAttempt> attempts, AttemptResult result, string? failureReason, CancellationToken cancellationToken)
    {
        foreach (var attempt in attempts)
        {
            var row = await new GetJobForUpdateQuery(attempt.JobId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("An attempt's job is missing.");
            var job = row.ToJob();
            var settlement = job.EndAttempt(result, failureReason);
            if (settlement == JobSettlement.Unchanged)
            {
                continue;
            }

            if (!await new SaveJobStateCommand(job.Id, EnumText.ToText(job.State), job.AttemptCount, job.FailureReason, row.Version)
                .ExecuteAsync(session, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException("A locked job changed unexpectedly.");
            }

            if (settlement == JobSettlement.Retry && job.Kind == JobKind.Detection)
            {
                await AdvanceAsync(session, job.AnalysisId, AnalysisStage.Waiting, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            }

            if (settlement == JobSettlement.FinalFailure)
            {
                await JobFailureNotifications.CaptureAsync(session, job.Id, cancellationToken).ConfigureAwait(false);
            }
        }

        return attempts;
    }

    /// <summary>Queues one page of notices and checkpoints that page in the same transaction.</summary>
    public Task<bool> AnnounceJobFailuresAsync(CancellationToken cancellationToken) =>
        database.WriteAsync(async session =>
        {
            var pending = await JobFailureNotifications.TakeAsync(session, cancellationToken).ConfigureAwait(false);
            if (pending is null)
            {
                return false;
            }

            var job = await new GetJobQuery(pending.JobId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The failed job is missing.");
            var model = new Dictionary<string, string?>
            {
                ["jobKind"] = job.Kind,
                ["analysisId"] = job.AnalysisId.ToString(),
                ["attemptCount"] = job.AttemptCount.ToString(CultureInfo.InvariantCulture),
                ["failureReason"] = JobAttempt.PublicFailureReason(job.FailureReason) ?? JobAttempt.DefaultFailureReason,
            };
            var recipients = await JobFailureNotifications.ListRecipientsAsync(session, pending, cancellationToken).ConfigureAwait(false);
            foreach (var recipient in recipients)
            {
                await outbox.EnqueueAsync(session, EmailTemplate.JobFailed, recipient.Email, model, cancellationToken).ConfigureAwait(false);
            }

            await JobFailureNotifications.AdvanceAsync(session, job.Id,
                recipients.Count == JobFailureNotifications.BatchSize ? recipients[^1].Id : null, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>Moves the analysis to a stage when the stage rules allow it; otherwise leaves it unchanged.</summary>
    private static Task<bool> AdvanceAsync(DbSession session, Guid analysisId, AnalysisStage stage, DateTimeOffset now, CancellationToken cancellationToken) =>
        new AdvanceAnalysisStageCommand(analysisId, [.. Analysis.SourcesOf(stage).Select(EnumText.ToText)], EnumText.ToText(stage), null, now)
            .ExecuteAsync(session, cancellationToken);

    /// <summary>
    /// Publishes one event per ended attempt. The outcome is already stored, so a failure here only delays the
    /// workflow; the reconciler republishes events that were never consumed.
    /// </summary>
    private async Task PublishAsync(IReadOnlyList<EndedAttempt> ended, AttemptResult result)
    {
        foreach (var attempt in ended)
        {
            try
            {
                await workflows.PublishEvent(
                    AttemptEndedEvent,
                    attempt.JobId.ToString("N"),
                    new AttemptEndedData(attempt.AttemptId, EnumText.ToText(result))).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // The stored outcome stays authoritative; see the summary.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogPublishFailed(logger, ex, attempt.JobId);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Publishing the attempt-ended event for job {JobId} failed.")]
    private static partial void LogPublishFailed(ILogger logger, Exception exception, Guid jobId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not settle revoked Staff Manager attempts; recording the retry.")]
    private static partial void LogSettlementRetry(ILogger logger, Exception exception);
}
