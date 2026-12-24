using Microsoft.Extensions.Logging;
using WorkflowCore.Interface;

namespace Herberger.Platform.Processing.Jobs;

/// <summary>Wakes the workflow for an attempt whose outcome is already committed.</summary>
public partial class AttemptEndPublisher(IWorkflowHost host, ILogger<AttemptEndPublisher> logger)
{
    public async Task<bool> TryPublishAsync(Guid jobId, AttemptEndedData outcome, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await PublishAsync(jobId, outcome).ConfigureAwait(false);
            return true;
        }
#pragma warning disable CA1031 // The committed outcome stays authoritative; reconciliation retries delivery.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogPublishFailed(logger, ex, jobId);
            return false;
        }
    }

    protected virtual Task PublishAsync(Guid jobId, AttemptEndedData outcome) =>
        host.PublishEvent(JobCoordinator.AttemptEndedEvent, jobId.ToString("N"), outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Publishing the attempt-ended event for job {JobId} failed")]
    private static partial void LogPublishFailed(ILogger logger, Exception exception, Guid jobId);
}
