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
/// made available again, or after <see cref="Job.MaxAttempts"/> attempts fails and the job-failed emails are queued
/// (FR-030, FR-038a). After the commit, a Workflow Core <see cref="AttemptEndedEvent"/> keyed by the job is published
/// (research R7).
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
    public async Task<ClaimResult> ClaimAsync(Guid jobId, Guid managerId, byte[] credentialHash, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var attemptId = Ids.New(time);
        var status = await database.WriteAsync(
            async session =>
            {
                if (await new GetActiveManagerForUpdateQuery(managerId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false) is null)
                {
                    return ClaimStatus.ManagerInactive;
                }

                var row = await new GetJobForUpdateQuery(jobId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                if (row is null)
                {
                    return ClaimStatus.NotFound;
                }

                var claimed = row.ToJob().Claim();
                if (!claimed.IsSuccess)
                {
                    return ClaimStatus.Conflict;
                }

                if (!await new ClaimJobCommand(jobId, row.Version, claimed.Value, attemptId, managerId, credentialHash, now)
                    .ExecuteAsync(session, cancellationToken).ConfigureAwait(false))
                {
                    return ClaimStatus.Conflict;
                }

                var stage = row.ToJob().Kind == JobKind.Detection ? AnalysisStage.Detecting : AnalysisStage.Rendering;
                await AdvanceAsync(session, row.AnalysisId, stage, now, cancellationToken).ConfigureAwait(false);
                return ClaimStatus.Claimed;
            },
            cancellationToken).ConfigureAwait(false);
        return new ClaimResult(status, attemptId, JobAttempt.ExpiresAt(now, null));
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
    public Task<DateTimeOffset?> ReportProgressAsync(Guid attemptId, short? percent, CancellationToken cancellationToken) =>
        database.WriteAsync<DateTimeOffset?>(async session =>
        {
            var now = await ClockAfterLockAsync(session, attemptId, cancellationToken).ConfigureAwait(false);
            return await new RecordProgressCommand(attemptId, percent, now).ExecuteAsync(session, cancellationToken).ConfigureAwait(false)
                ? JobAttempt.ExpiresAt(now, now)
                : null;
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
                var now = await ClockAfterLockAsync(session, attemptId, cancellationToken).ConfigureAwait(false);
                var payloadJson = createPayload(now);
                var attempt = await new RecordOutcomeCommand(attemptId, EnumText.ToText(result), failureReason, payloadJson, now)
                    .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                if (attempt is null)
                {
                    var existing = await new GetJobAttemptQuery(attemptId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                    return (existing?.OutcomePayload, []);
                }

                var settled = await SettleAsync(session, [attempt], result, failureReason, cancellationToken).ConfigureAwait(false);
                return (payloadJson, settled);
            },
            cancellationToken).ConfigureAwait(false);
        await PublishAsync(ended, result).ConfigureAwait(false);
        return stored;
    }

    // Sampling before the lock can renew an already expired claim if this transaction had to wait.
    private async Task<DateTimeOffset> ClockAfterLockAsync(DbSession session, Guid attemptId, CancellationToken cancellationToken)
    {
        await new LockJobAttemptQuery(attemptId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        return time.GetUtcNow();
    }

    /// <summary>Ends every open attempt without progress for 5 minutes as expired (FR-030). Returns how many ended.</summary>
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
    /// Revokes a registration: ends every open attempt it claimed as failed, which invalidates their credentials,
    /// and queues the revocation email to its contact address (User Story 5 scenario 2, FR-038a). Returns false
    /// when the registration doesn't exist or was already revoked.
    /// </summary>
    public async Task<bool> RevokeManagerAsync(Guid managerId, Guid revokedBy, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var (revoked, ended) = await database.WriteAsync<(bool Revoked, IReadOnlyList<EndedAttempt> Ended)>(
            async session =>
            {
                // Lock in a separate statement so revocation sees attempts committed while waiting for the lock.
                var manager = await new GetActiveManagerForUpdateQuery(managerId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                if (manager is null)
                {
                    return (false, []);
                }

                var attempts = await new RevokeManagerCommand(managerId, revokedBy, JobAttempt.RevokedReason, now)
                    .ExecuteAsync(session, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("A locked active Staff Manager registration changed unexpectedly.");
                await outbox.EnqueueAsync(
                    session,
                    EmailTemplate.ManagerRevoked,
                    NotificationRules.ManagerRevokedRecipient(manager.ContactEmail),
                    new Dictionary<string, string?> { ["managerName"] = manager.DisplayName },
                    cancellationToken).ConfigureAwait(false);
                var settled = await SettleAsync(session, attempts, AttemptResult.Failed, JobAttempt.RevokedReason, cancellationToken).ConfigureAwait(false);
                return (true, settled);
            },
            cancellationToken).ConfigureAwait(false);
        await PublishAsync(ended, AttemptResult.Failed).ConfigureAwait(false);
        return revoked;
    }

    private async Task<IReadOnlyList<EndedAttempt>> SettleAsync(
        DbSession session, IReadOnlyList<EndedAttempt> attempts, AttemptResult result, string? failureReason, CancellationToken cancellationToken)
    {
        IReadOnlyList<Domain.Members.Member>? administrators = null;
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
                administrators ??= NotificationRules.JobFailedRecipients(
                    await ListAdministratorsQuery.ExecuteAsync(session, cancellationToken).ConfigureAwait(false));
                foreach (var administrator in administrators)
                {
                    await outbox.EnqueueAsync(
                        session,
                        EmailTemplate.JobFailed,
                        administrator.Email,
                        new Dictionary<string, string?>
                        {
                            ["jobKind"] = EnumText.ToText(job.Kind),
                            ["analysisId"] = job.AnalysisId.ToString(),
                            ["attemptCount"] = job.AttemptCount.ToString(CultureInfo.InvariantCulture),
                            ["failureReason"] = job.FailureReason,
                        },
                        cancellationToken).ConfigureAwait(false);
                }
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
