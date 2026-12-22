using WorkflowCore.Interface;

namespace Herberger.Platform.Processing.Workflows;

/// <summary>Starts media intake for a completed video upload.</summary>
public sealed class MediaIntake(IWorkflowHost host)
{
    public Task<string> StartAsync(Guid videoId) =>
        host.StartWorkflow(MediaIntakeWorkflow.Name, 1, new MediaIntakeData { VideoId = videoId }, videoId.ToString("N"));
}
