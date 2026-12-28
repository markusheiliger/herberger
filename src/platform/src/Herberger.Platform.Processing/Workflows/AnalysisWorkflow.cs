using System.Text.Json;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Notifications;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Email;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
using Herberger.Platform.Persistence.Uploads;
using Herberger.Platform.Processing.Jobs;
using Microsoft.Extensions.Options;
using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace Herberger.Platform.Processing.Workflows;

/// <summary>The persisted state of one analysis workflow.</summary>
public sealed class AnalysisData
{
    public Guid AnalysisId { get; set; }

    /// <summary>The job the workflow currently waits for.</summary>
    public Guid JobId { get; set; }

    /// <summary>
    /// Only attempt-ended events published at or after this moment wake the workflow. Workflow Core stamps events
    /// with the system clock, so this uses the system clock too, not the Platform's <see cref="TimeProvider"/>.
    /// </summary>
    public DateTime WaitFrom { get; set; }

    public bool Finished { get; set; }
}

/// <summary>
/// Runs one analysis: creates the detection job, waits for its attempts to end, then creates the render job, and
/// finally records the outcome and emails the requesting coach (research R7, FR-028–FR-033, FR-038a). The workflow
/// only coordinates: Staff Managers discover and claim work and supervise Staff Containers. The assigned
/// containers perform detection and rendering (FR-032). Every decision is re-read from the database, so a
/// repeated step or a duplicate event changes nothing, and the workflow resumes after a restart (FR-027).
/// </summary>
public sealed class AnalysisWorkflow : IWorkflow<AnalysisData>
{
    public const string Name = "analysis";

    public string Id => Name;

    public int Version => 1;

    public void Build(IWorkflowBuilder<AnalysisData> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .StartWith<CreateDetectionJobStep>()
                .Input(step => step.Data, data => data)
                .OnError(WorkflowErrorHandling.Retry, TimeSpan.FromSeconds(30))
            .While(data => !data.Finished)
                .Do(then => then
                    .StartWith(_ => ExecutionResult.Next())
                    .WaitFor(JobCoordinator.AttemptEndedEvent, data => data.JobId.ToString("N"), data => data.WaitFrom)
                    .Then<SettleJobStep>()
                        .Input(step => step.Data, data => data)
                        .OnError(WorkflowErrorHandling.Retry, TimeSpan.FromSeconds(30)));
    }

    public static string ArtifactKey(Guid analysisId, string kind) => $"artifacts/{analysisId:N}/{kind}";
}

/// <summary>Creates the analysis's detection job, unless the analysis already finished.</summary>
public sealed class CreateDetectionJobStep(PlatformDatabase database, IOptions<JobResourceDefaults> resources, TimeProvider time) : StepBodyAsync
{
    public AnalysisData Data { get; set; } = new();

    public override async Task<ExecutionResult> RunAsync(IStepExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var cancellationToken = context.CancellationToken;
        var waitFrom = DateTime.UtcNow;
        var jobId = await database.WriteAsync(
            s => JobFactory.CreateAsync(s, Data.AnalysisId, JobKind.Detection, resources.Value, time, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        Data.WaitFrom = waitFrom;
        Data.Finished = jobId is null;
        Data.JobId = jobId.GetValueOrDefault();
        return ExecutionResult.Next();
    }
}

/// <summary>Acts on the job the workflow waited for, from its stored state.</summary>
public sealed class SettleJobStep(PlatformDatabase database, IEmailOutbox outbox, IOptions<JobResourceDefaults> resources, TimeProvider time)
    : StepBodyAsync
{
    private static readonly JsonSerializerOptions _payloadJson = new(JsonSerializerDefaults.Web);

    public AnalysisData Data { get; set; } = new();

    public override async Task<ExecutionResult> RunAsync(IStepExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var cancellationToken = context.CancellationToken;

        var waitFrom = DateTime.UtcNow;
        var nextJob = await database.WriteAsync(s => SettleAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        // Never checkpoint a new job ID from a rolled-back transaction. A lost checkpoint replays the old job.
        Data.WaitFrom = waitFrom;
        Data.Finished = nextJob is null;
        Data.JobId = nextJob.GetValueOrDefault();
        return ExecutionResult.Next();
    }

    private async Task<Guid?> SettleAsync(DbSession session, CancellationToken cancellationToken)
    {
        if (!await LockJobAnalysisQuery.ForJob(Data.JobId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var job = await new GetJobForUpdateQuery(Data.JobId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return null;
        }

        var kind = EnumText.Parse<JobKind>(job.Kind);
        var now = time.GetUtcNow();
        switch (EnumText.Parse<JobState>(job.State))
        {
            case JobState.Succeeded:
                var next = kind == JobKind.Detection ? AnalysisStage.Rendering : AnalysisStage.Completed;
                if (!await AdvanceAsync(session, next, null, now, cancellationToken).ConfigureAwait(false))
                {
                    return null;
                }

                await CommitRequiredArtifactAsync(session, job.AnalysisId, kind, cancellationToken).ConfigureAwait(false);
                if (kind == JobKind.Detection)
                {
                    return await JobFactory.CreateAsync(session, job.AnalysisId, JobKind.Render, resources.Value, time, cancellationToken)
                        .ConfigureAwait(false) ?? throw new InvalidOperationException($"Analysis {job.AnalysisId} did not stay in the rendering stage.");
                }

                await NotifyAsync(session, EmailTemplate.AnalysisCompleted, null, cancellationToken).ConfigureAwait(false);
                return null;

            case JobState.Failed:
                var reason = Analysis.FailureReasonFor(kind, job.FailureReason);
                if (await AdvanceAsync(session, AnalysisStage.Failed, reason, now, cancellationToken).ConfigureAwait(false))
                {
                    await NotifyAsync(session, EmailTemplate.AnalysisFailed, reason, cancellationToken).ConfigureAwait(false);
                }

                return null;

            case JobState.Withdrawn:
                return null;

            default:
                // The attempt was retried; wait for the next one.
                return job.Id;
        }
    }

    private Task<bool> AdvanceAsync(DbSession session, AnalysisStage stage, string? reason, DateTimeOffset now, CancellationToken cancellationToken) =>
        new AdvanceAnalysisStageCommand(Data.AnalysisId, [.. Analysis.SourcesOf(stage).Select(EnumText.ToText)], EnumText.ToText(stage), reason, now)
            .ExecuteAsync(session, cancellationToken);

    /// <summary>Commits the result in the same transaction as the stage change and any completion email.</summary>
    private async Task CommitRequiredArtifactAsync(DbSession session, Guid analysisId, JobKind kind, CancellationToken cancellationToken)
    {
        var artifactKind = Job.ArtifactKindOf(kind);
        var attempt = await new GetSucceededAttemptQuery(Data.JobId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        if (attempt?.OutcomePayload is not { } payload ||
            JsonSerializer.Deserialize<StoredOutcome>(payload, _payloadJson)?.ArtifactUploadIds is not { Count: 1 } ids)
        {
            throw new InvalidOperationException($"Succeeded job {Data.JobId} did not report exactly one {artifactKind} upload.");
        }

        var upload = await new GetUploadSessionQuery(ids[0]).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        if (upload is not { Session: { Status: "completed", Purpose: "artifact", ResultId: { } artifactId } found } ||
            found.OwnerJobAttemptId != attempt.Id ||
            !string.Equals(found.ContentType, Job.ArtifactContentTypeOf(artifactKind), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Succeeded job {Data.JobId} has no completed {artifactKind} upload belonging to its winning attempt.");
        }

        var committed = await new CreateArtifactCommand(
            artifactId, analysisId, attempt.Id, artifactKind, found.TargetKey, found.ContentType, found.DeclaredSize, time.GetUtcNow())
            .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        if (committed != artifactId)
        {
            throw new InvalidOperationException($"Succeeded job {Data.JobId} conflicts with another {artifactKind} artifact.");
        }
    }

    private async Task NotifyAsync(DbSession session, EmailTemplate template, string? reason, CancellationToken cancellationToken)
    {
        var context = await new GetAnalysisNotificationQuery(Data.AnalysisId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        var recipient = context is null ? null : NotificationRules.AnalysisOutcomeRecipient(context.Requester, context.StillCoachesTeam);
        if (recipient is null)
        {
            return;
        }

        await outbox.EnqueueAsync(
            session,
            template,
            recipient.Email,
            new Dictionary<string, string?>
            {
                ["videoName"] = context!.VideoName,
                ["matchTitle"] = context.MatchTitle,
                ["teamName"] = context.TeamName,
                ["failureReason"] = reason,
            },
            cancellationToken).ConfigureAwait(false);
    }

    private sealed record StoredOutcome(IReadOnlyList<Guid>? ArtifactUploadIds);
}

internal static class JobFactory
{
    /// <summary>Creates the analysis's job of this kind with the configured resource needs, or returns the existing one.</summary>
    public static Task<Guid?> CreateAsync(
        DbSession session, Guid analysisId, JobKind kind, JobResourceDefaults resources, TimeProvider time, CancellationToken cancellationToken)
    {
        var needs = resources.For(kind);
        return new CreateJobCommand(Ids.New(time), analysisId, EnumText.ToText(kind), needs.CpuCores, needs.MemoryMib, needs.RequiresGpu, time.GetUtcNow())
            .ExecuteAsync(session, cancellationToken);
    }
}
