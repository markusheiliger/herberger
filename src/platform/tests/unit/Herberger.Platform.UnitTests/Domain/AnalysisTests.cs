using Herberger.Platform.Domain.Processing;

namespace Herberger.Platform.UnitTests.Domain;

/// <summary>data-model.md Analysis.stage transitions and Analysis.stage_changed_at (FR-033).</summary>
public sealed class AnalysisTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Only_an_accepted_video_can_be_analysed()
    {
        Assert.False(Analysis.Request(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), videoMayBeAnalysed: false, _now).IsSuccess);
        var analysis = Analysis.Request(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), videoMayBeAnalysed: true, _now).Value!;
        Assert.Equal((AnalysisStage.Waiting, _now), (analysis.Stage, analysis.StageChangedAt));
    }

    [Fact]
    public void An_analysis_runs_detection_then_rendering_and_records_each_change()
    {
        var analysis = NewAnalysis();

        Assert.True(analysis.MoveTo(AnalysisStage.Detecting, _now.AddMinutes(1)).IsSuccess);
        Assert.True(analysis.MoveTo(AnalysisStage.Waiting, _now.AddMinutes(2)).IsSuccess);
        Assert.True(analysis.MoveTo(AnalysisStage.Detecting, _now.AddMinutes(3)).IsSuccess);
        Assert.True(analysis.MoveTo(AnalysisStage.Rendering, _now.AddMinutes(4)).IsSuccess);
        Assert.True(analysis.MoveTo(AnalysisStage.Rendering, _now.AddMinutes(5)).IsSuccess);
        Assert.Equal(_now.AddMinutes(4), analysis.StageChangedAt);
        Assert.True(analysis.MoveTo(AnalysisStage.Completed, _now.AddMinutes(6)).IsSuccess);

        Assert.True(analysis.IsFinal);
        Assert.Equal(_now.AddMinutes(6), analysis.StageChangedAt);
    }

    [Fact]
    public void A_finished_analysis_doesnt_change_again()
    {
        var analysis = NewAnalysis();
        Assert.True(analysis.Fail(Analysis.FailureReasonFor(JobKind.Render), _now).IsSuccess);

        Assert.Equal(Analysis.RenderingFailedReason, analysis.FailureReason);
        Assert.False(analysis.Withdraw(_now).IsSuccess);
        Assert.False(analysis.MoveTo(AnalysisStage.Rendering, _now).IsSuccess);
    }

    [Fact]
    public void Waiting_can_not_skip_to_completed_and_failing_needs_a_reason()
    {
        var analysis = NewAnalysis();

        Assert.False(analysis.MoveTo(AnalysisStage.Completed, _now).IsSuccess);
        Assert.False(analysis.MoveTo(AnalysisStage.Failed, _now).IsSuccess);
        Assert.False(analysis.Fail(" ", _now).IsSuccess);
        Assert.Equal(AnalysisStage.Waiting, analysis.Stage);
    }

    [Theory]
    [InlineData(JobAttempt.ResourceNeedsUnmetReason, "couldn't provide the resources")]
    [InlineData(JobAttempt.ExpiredReason, "stopped reporting progress")]
    [InlineData(JobAttempt.RevokedReason, "access was revoked")]
    [InlineData(JobAttempt.ReleasedReason, "released the job")]
    public void Known_failure_causes_give_coaches_a_next_action(string cause, string explanation)
    {
        var reason = Analysis.FailureReasonFor(JobKind.Detection, cause);
        Assert.Contains(explanation, reason, StringComparison.Ordinal);
        Assert.Contains("Ask a club administrator", reason, StringComparison.Ordinal);
    }

    private static Analysis NewAnalysis() => Analysis.Restore(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), AnalysisStage.Waiting, _now, null);
}
