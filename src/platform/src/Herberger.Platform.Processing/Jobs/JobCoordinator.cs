using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Notifications;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.Email;
using Herberger.Platform.Email.Outbox;
using Herberger.Platform.Persistence.Analyses;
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
}

public sealed record ClaimResult(ClaimStatus Status, Guid AttemptId, DateTimeOffset ClaimExpiresAt, string? TraceId);

/// <summary>The data of a <see cref="JobCoordinator.AttemptEndedEvent"/>, keyed by the job's ID.</summary>
public sealed record AttemptEndedData(Guid AttemptId, string Result);

/// <summary>
/// Coordinates jobs for Staff Managers; it never runs detection or rendering itself (FR-032). Every attempt that
/// ends — by outcome, release, expiry or revocation — settles its job in the same transaction: the job succeeds, is
/// made available again, or after <see cref="Job.MaxAttempts"/> attempts fails and the job-failure recipients are captured
/// (FR-030, FR-038a). After the commit, a Workflow Core <see cref="AttemptEndedEvent"/> keyed by the job is published
/// (research R7).
/// </summary>
public sealed partial class JobCoordinator(
    PlatformDatabase database,
    EmailOutbox outbox,
    IWorkflowHost workflows,
    TimeProvider time,
    ILogger<JobCoordinator> logger)
{
    public const string AttemptEndedEvent = "job-attempt-ended";

    /// <summary>Claims a job for a Manager with a guarded update; of concurrent claimants exactly one wins (SC-010).</summary>
    public async Task<ClaimResult> ClaimAsync(Guid jobId, Guid managerId, byte[] credentialHash, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var attemptId = Ids.New(time);
        var (status, traceId) = await database.WriteAsync<(ClaimStatus, string?)>(
            async session =>
            {
                var row = await new GetJobForUpdateQuery(jobId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                if (row is null)
                {
                    return (ClaimStatus.NotFound, null);
                }

                var claimed = row.ToJob().Claim();
                if (!claimed.IsSuccess)
                {
                    return (ClaimStatus.Conflict, null);
                }

                var traceId = await new ClaimJobCommand(jobId, row.Version, claimed.Value, attemptId, managerId, credentialHash, now)
                    .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                if (traceId is null)
                {
                    return (ClaimStatus.Conflict, null);
                }

                var stage = row.ToJob().Kind == JobKind.Detection ? AnalysisStage.Detecting : AnalysisStage.Rendering;
                await AdvanceAsync(session, row.AnalysisId, stage, now, cancellationToken).ConfigureAwait(false);
                return (ClaimStatus.Claimed, traceId);
            },
            cancellationToken).ConfigureAwait(false);
        return new ClaimResult(status, attemptId, JobAttempt.ExpiresAt(now, null), traceId);
    }

    /// <summary>Releases a Manager's own open claim; it counts as a failed attempt. Returns false when there is no such claim.</summary>
    public async Task<bool> ReleaseAsync(Guid attemptId, Guid managerId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var ended = await database.WriteAsync(
            async session =>
            {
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
    public async Task<DateTimeOffset?> ReportProgressAsync(Guid attemptId, short? percent, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var renewed = await database.WriteAsync(
            s => new RecordProgressCommand(attemptId, percent, now).ExecuteAsync(s, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        return renewed ? JobAttempt.ExpiresAt(now, now) : null;
    }

    /// <summary>
    /// Stores the first outcome of an attempt and settles its job. A repeated report changes nothing and returns
    /// the stored outcome (FR-031). Returns null when the attempt ended without an outcome.
    /// </summary>
    public async Task<string?> ReportOutcomeAsync(
        Guid attemptId, AttemptResult result, string? failureReason, string payloadJson, CreateArtifactCommand? artifact, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var (stored, ended) = await database.WriteAsync<(string? Stored, IReadOnlyList<EndedAttempt> Ended)>(
            async session =>
            {
                var attempt = await new RecordOutcomeCommand(attemptId, EnumText.ToText(result), failureReason, payloadJson, now)
                    .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                if (attempt is null)
                {
                    var existing = await new GetJobAttemptQuery(attemptId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                    return (existing?.OutcomePayload, []);
                }

                if (artifact is not null)
                {
                    await artifact.ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                }

                var settled = await SettleAsync(session, [attempt], result, failureReason, cancellationToken).ConfigureAwait(false);
                return (payloadJson, settled);
            },
            cancellationToken).ConfigureAwait(false);
        await PublishAsync(ended, result).ConfigureAwait(false);
        return stored;
    }

    /// <summary>Expires a bounded batch of open attempts without progress for 5 minutes (FR-030).</summary>
    public async Task<int> ExpireStaleClaimsAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var ended = await database.WriteAsync(
            async session =>
            {
                var expired = await new ExpireStaleClaimsCommand(now - JobAttempt.ClaimLifetime, JobAttempt.ExpiredReason, now)
                    .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                return await SettleAsync(session, expired, AttemptResult.Expired, JobAttempt.ExpiredReason, cancellationToken).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
        await PublishAsync(ended, AttemptResult.Expired).ConfigureAwait(false);
        return ended.Count;
    }

    /// <summary>
    /// Revokes access immediately, queues a revocation email, and marks open attempts for background settlement.
    /// </summary>
    public async Task<StaffManagerRow?> RevokeManagerAsync(Guid managerId, Guid revokedBy, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        return await database.WriteAsync<StaffManagerRow?>(
            async session =>
            {
                if (await new RevokeManagerCommand(managerId, revokedBy, now).ExecuteAsync(session, cancellationToken).ConfigureAwait(false) == 0)
                {
                    return null;
                }

                var manager = await new GetManagerQuery(managerId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("The revoked registration no longer exists.");
                await outbox.EnqueueAsync(
                    session,
                    EmailTemplate.ManagerRevoked,
                    NotificationRules.ManagerRevokedRecipient(manager.ContactEmail),
                    new Dictionary<string, string?> { ["managerName"] = manager.DisplayName },
                    cancellationToken).ConfigureAwait(false);
                return manager;
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Processes one batch of open attempts and checkpoints the Manager's settlement.</summary>
    public async Task<int> SettleRevokedManagerAsync(Guid managerId, CancellationToken cancellationToken)
    {
        var ended = await database.WriteAsync(
            async session =>
            {
                var reason = JobAttempt.RevokedReason;
                var attempts = await new EndRevokedManagerAttemptsCommand(managerId, time.GetUtcNow(), reason)
                    .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                var settled = await SettleAsync(session, attempts, AttemptResult.Failed, reason, cancellationToken).ConfigureAwait(false);
                await new SetManagerSettlementStatusCommand(managerId, "completed").ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                return settled;
            },
            cancellationToken).ConfigureAwait(false);
        await PublishAsync(ended, AttemptResult.Failed).ConfigureAwait(false);
        return ended.Count;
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
                await new CaptureJobFailureRecipientsCommand(job.Id, time.GetUtcNow())
                    .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
            }
        }

        return attempts;
    }

    /// <summary>Moves the analysis to a stage when the stage rules allow it; otherwise leaves it unchanged.</summary>
    private static Task<bool> AdvanceAsync(DbSession session, Guid analysisId, AnalysisStage stage, DateTimeOffset now, CancellationToken cancellationToken) =>
        new AdvanceAnalysisStageCommand(analysisId, [.. Analysis.SourcesOf(stage).Select(EnumText.ToText)], EnumText.ToText(stage), null, now)
            .ExecuteAsync(session, cancellationToken);

    /// <summary>
    /// Publishes one event per ended attempt. The outcome is already stored, so a failure here only delays the
    /// workflow; the startup reconciler republishes events that were never consumed.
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
}
