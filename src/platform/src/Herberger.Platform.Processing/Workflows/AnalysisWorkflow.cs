using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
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
/// only coordinates; Staff Managers claim jobs and Staff Containers do the processing. Every decision is re-read from the database, so a repeated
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

/// <summary>Creates the analysis's detection job, unless the analysis already finished.</summary>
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
                if (analysis is null || Analysis.IsFinalStage(EnumText.Parse<AnalysisStage>(analysis.Stage)))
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
public sealed class SettleJobStep(PlatformDatabase database, IProcessingNotifications notifications, IOptions<JobResourceDefaults> resources, TimeProvider time)
    : StepBodyAsync
{
    public AnalysisData Data { get; set; } = new();

    public override async Task<ExecutionResult> RunAsync(IStepExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var cancellationToken = context.CancellationToken;

        var jobId = Data.JobId;
        var nextWaitFrom = DateTime.UtcNow;
        await database.WriteAsync(s => SettleAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (Data.JobId == jobId)
        {
            Data.WaitFrom = nextWaitFrom;
        }

        // A new job has a different event key. Keep the earlier bound: its outcome may already have
        // been published if creating the job committed before the previous workflow checkpoint did.
        return ExecutionResult.Next();
    }

    private async Task<int> SettleAsync(DbSession session, CancellationToken cancellationToken)
    {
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
                        await notifications.AnalysisSettledAsync(session, Data.AnalysisId, null, cancellationToken).ConfigureAwait(false);
                    }

                    Data.Finished = true;
                }

                break;

            case JobState.Failed:
                var reason = Analysis.FailureReasonFor(kind, job.FailureReason);
                if (await AdvanceAsync(session, AnalysisStage.Failed, reason, now, cancellationToken).ConfigureAwait(false))
                {
                    await notifications.AnalysisSettledAsync(session, Data.AnalysisId, reason, cancellationToken).ConfigureAwait(false);
                }

                Data.Finished = true;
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
