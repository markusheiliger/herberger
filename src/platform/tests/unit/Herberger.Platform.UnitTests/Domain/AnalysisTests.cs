using Herberger.Platform.Domain.Processing;

namespace Herberger.Platform.UnitTests.Domain;

/// <summary>Domain rules used by the durable analysis workflow (FR-033).</summary>
public sealed class AnalysisTests
{
    [Fact]
    public void Detection_can_retry_and_only_rendering_can_complete()
    {
        Assert.Equal([AnalysisStage.Detecting], Analysis.SourcesOf(AnalysisStage.Waiting));
        Assert.Equal([AnalysisStage.Waiting], Analysis.SourcesOf(AnalysisStage.Detecting));
        Assert.Contains(AnalysisStage.Detecting, Analysis.SourcesOf(AnalysisStage.Rendering));
        Assert.Equal([AnalysisStage.Rendering], Analysis.SourcesOf(AnalysisStage.Completed));
    }

    [Theory]
    [InlineData(AnalysisStage.Completed)]
    [InlineData(AnalysisStage.Failed)]
    [InlineData(AnalysisStage.Withdrawn)]
    public void A_finished_analysis_cannot_transition_again(AnalysisStage terminal)
    {
        foreach (var target in Enum.GetValues<AnalysisStage>())
        {
            Assert.DoesNotContain(terminal, Analysis.SourcesOf(target));
        }
    }

    [Fact]
    public void Failure_keeps_a_public_cause_but_omits_internal_details()
    {
        Assert.Contains(JobAttempt.ResourceNeedsUnmetReason, Analysis.FailureReasonFor(JobKind.Render, JobAttempt.ResourceNeedsUnmetReason), StringComparison.Ordinal);
        Assert.Equal(Analysis.FailureReasonFor(JobKind.Detection), Analysis.FailureReasonFor(JobKind.Detection, "Internal failure at /private/model.py"));
    }
}
