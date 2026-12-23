using System.Text.Json;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Notifications;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.Email;
using Herberger.Platform.Email.Outbox;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
using Herberger.Platform.Persistence.Uploads;
using Herberger.Platform.Processing.Jobs;
using Herberger.Platform.Processing.Media;
using Microsoft.Extensions.Logging;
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
/// only coordinates; Staff Managers do the processing. Every decision is re-read from the database, so a repeated
/// step or a duplicate event changes nothing, and the workflow resumes after a restart (FR-034).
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

/// <summary>Creates the detection job unless the analysis already finished or its footage was withdrawn.</summary>
public sealed class CreateDetectionJobStep(PlatformDatabase database, IOptions<JobResourceDefaults> resources, TimeProvider time) : StepBodyAsync
{
    public AnalysisData Data { get; set; } = new();

    public override async Task<ExecutionResult> RunAsync(IStepExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var cancellationToken = context.CancellationToken;
        Data.WaitFrom = DateTime.UtcNow;
        await database.WriteAsync(
            async s =>
            {
                var analysis = await new GetAnalysisQuery(Data.AnalysisId, null).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                if (analysis is null || Analysis.IsFinalStage(EnumText.Parse<AnalysisStage>(analysis.Stage))
                    || !await new LockAnalyzableVideoQuery(analysis.VideoId).ExecuteAsync(s, cancellationToken).ConfigureAwait(false))
                {
                    Data.Finished = true;
                    return 0;
                }

                Data.JobId = await JobFactory.CreateAsync(s, Data.AnalysisId, JobKind.Detection, resources.Value, time, cancellationToken).ConfigureAwait(false);
                return 0;
            },
            cancellationToken).ConfigureAwait(false);
        return ExecutionResult.Next();
    }
}

/// <summary>Acts on the job the workflow waited for, from its stored state.</summary>
public sealed partial class SettleJobStep(
    PlatformDatabase database, EmailOutbox outbox, ObjectDeletions objectDeletions, IOptions<JobResourceDefaults> resources, TimeProvider time,
    ILogger<SettleJobStep> logger)
    : StepBodyAsync
{
    private static readonly JsonSerializerOptions _payloadJson = new(JsonSerializerDefaults.Web);

    public AnalysisData Data { get; set; } = new();

    public override async Task<ExecutionResult> RunAsync(IStepExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var cancellationToken = context.CancellationToken;

        // Events published from now on belong to the next wait; earlier ones were handled by reading the state.
        Data.WaitFrom = DateTime.UtcNow;
        await database.WriteAsync(s => SettleAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        await objectDeletions.TryDrainAsync(cancellationToken).ConfigureAwait(false);
        return ExecutionResult.Next();
    }

    private async Task<int> SettleAsync(DbSession session, CancellationToken cancellationToken)
    {
        // Lock the footage and its parents before the job, as withdrawal does. If an archive wins,
        // the withdrawn stage prevents rendering; otherwise the archive sees the new render job.
        var videoDeleted = await new GetAnalysisVideoDeletionQuery(Data.AnalysisId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        var job = await new GetJobForUpdateQuery(Data.JobId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            Data.Finished = true;
            return 0;
        }

        var kind = EnumText.Parse<JobKind>(job.Kind);
        var now = time.GetUtcNow();
        switch (EnumText.Parse<JobState>(job.State))
        {
            case JobState.Succeeded:
                if (!await CreateArtifactAsync(session, job.AnalysisId, kind, videoDeleted, cancellationToken).ConfigureAwait(false))
                {
                    LogMissingArtifact(logger, Data.JobId);
                    await FailAsync(session, "The job's result is missing or invalid. Request a new analysis.", now, cancellationToken).ConfigureAwait(false);
                    break;
                }

                if (kind == JobKind.Detection)
                {
                    if (await AdvanceAsync(session, AnalysisStage.Rendering, null, now, cancellationToken).ConfigureAwait(false))
                    {
                        Data.JobId = await JobFactory.CreateAsync(session, job.AnalysisId, JobKind.Render, resources.Value, time, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    else
                    {
                        Data.Finished = true;
                    }
                }
                else
                {
                    if (await AdvanceAsync(session, AnalysisStage.Completed, null, now, cancellationToken).ConfigureAwait(false))
                    {
                        await NotifyAsync(session, EmailTemplate.AnalysisCompleted, null, cancellationToken).ConfigureAwait(false);
                    }

                    Data.Finished = true;
                }

                break;

            case JobState.Failed:
                await FailAsync(session, Analysis.FailureReasonFor(kind), now, cancellationToken).ConfigureAwait(false);
                break;

            case JobState.Withdrawn:
                Data.Finished = true;
                break;

            default:
                // The attempt was retried; wait for the next one.
                break;
        }

        return 0;
    }

    private Task<bool> AdvanceAsync(DbSession session, AnalysisStage stage, string? reason, DateTimeOffset now, CancellationToken cancellationToken) =>
        new AdvanceAnalysisStageCommand(Data.AnalysisId, [.. Analysis.SourcesOf(stage).Select(EnumText.ToText)], EnumText.ToText(stage), reason, now)
            .ExecuteAsync(session, cancellationToken);

    private async Task FailAsync(DbSession session, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await AdvanceAsync(session, AnalysisStage.Failed, reason, now, cancellationToken).ConfigureAwait(false))
        {
            await NotifyAsync(session, EmailTemplate.AnalysisFailed, reason, cancellationToken).ConfigureAwait(false);
        }

        Data.Finished = true;
    }

    /// <summary>Stores the succeeded attempt's required artifact before the analysis advances (FR-020, FR-031).</summary>
    private async Task<bool> CreateArtifactAsync(DbSession session, Guid analysisId, JobKind kind, bool videoDeleted, CancellationToken cancellationToken)
    {
        var attempt = await new GetSucceededAttemptQuery(Data.JobId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        if (attempt?.OutcomePayload is null)
        {
            return false;
        }

        if (JsonSerializer.Deserialize<StoredOutcome>(attempt.OutcomePayload, _payloadJson)?.ArtifactUploadIds is not [var uploadId])
        {
            return false;
        }

        var artifactKind = Job.ArtifactKindOf(kind);
        var upload = await new GetUploadSessionQuery(uploadId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        if (upload is not { Session: { Status: "completed", ResultId: { } artifactId } found }
            || !found.IsArtifactForAttempt(attempt.Id)
            || !string.Equals(found.ContentType, Job.ArtifactContentTypeOf(artifactKind), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // A video deleted meanwhile keeps no results: their uploaded objects are queued for deletion instead (FR-026).
        if (videoDeleted)
        {
            await objectDeletions.QueueAsync(session, [found.TargetKey], cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await new CreateArtifactCommand(
                artifactId, analysisId, attempt.Id, artifactKind, found.TargetKey, found.ContentType, found.DeclaredSize, time.GetUtcNow())
                .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        }

        return true;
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

    [LoggerMessage(Level = LogLevel.Error, Message = "Succeeded job {JobId} has no valid completed artifact.")]
    private static partial void LogMissingArtifact(ILogger logger, Guid jobId);

    private sealed record StoredOutcome(IReadOnlyList<Guid>? ArtifactUploadIds);
}

internal static class JobFactory
{
    /// <summary>Creates the analysis's job of this kind with the configured resource needs, or returns the existing one.</summary>
    public static Task<Guid> CreateAsync(
        DbSession session, Guid analysisId, JobKind kind, JobResourceDefaults resources, TimeProvider time, CancellationToken cancellationToken)
    {
        var needs = resources.For(kind);
        return new CreateJobCommand(Ids.New(time), analysisId, EnumText.ToText(kind), needs.CpuCores, needs.MemoryMib, needs.RequiresGpu, time.GetUtcNow())
            .ExecuteAsync(session, cancellationToken);
    }
}
