using Herberger.Platform.Domain.Members;
using Herberger.Platform.Domain.Notifications;
using Herberger.Platform.Domain.Processing;

namespace Herberger.Platform.UnitTests.Domain;

/// <summary>data-model.md Job.state and JobAttempt rules (FR-028a, FR-030, FR-038a).</summary>
public sealed class JobTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Claim_moves_an_available_job_to_claimed_and_counts_the_attempt()
    {
        var job = NewJob();

        var claimed = job.Claim();

        Assert.True(claimed.IsSuccess);
        Assert.Equal(1, claimed.Value);
        Assert.Equal(JobState.Claimed, job.State);
        Assert.False(job.Claim().IsSuccess);
    }

    [Fact]
    public void Success_ends_the_job()
    {
        var job = NewJob();
        job.Claim();

        Assert.Equal(JobSettlement.Succeeded, job.EndAttempt(AttemptResult.Succeeded, null));
        Assert.Equal(JobState.Succeeded, job.State);
        Assert.True(job.IsFinal);
        Assert.False(job.Claim().IsSuccess);
        Assert.False(job.Withdraw().IsSuccess);
    }

    [Theory]
    [InlineData(AttemptResult.Failed)]
    [InlineData(AttemptResult.Expired)]
    public void Failed_or_expired_attempts_retry_until_the_third_then_fail_the_job(AttemptResult result)
    {
        var job = NewJob();

        for (var attempt = 1; attempt < Job.MaxAttempts; attempt++)
        {
            Assert.Equal(attempt, job.Claim().Value);
            Assert.Equal(JobSettlement.Retry, job.EndAttempt(result, "boom"));
            Assert.Equal(JobState.Available, job.State);
        }

        Assert.Equal(Job.MaxAttempts, job.Claim().Value);
        Assert.Equal(JobSettlement.FinalFailure, job.EndAttempt(result, "boom"));
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("boom", job.FailureReason);
        Assert.False(job.Claim().IsSuccess);
    }

    [Fact]
    public void Withdrawal_ends_available_and_claimed_jobs()
    {
        var available = NewJob();
        Assert.True(available.Withdraw().IsSuccess);
        Assert.Equal(JobState.Withdrawn, available.State);

        var claimed = NewJob();
        claimed.Claim();
        Assert.Equal(JobSettlement.Withdrawn, claimed.EndAttempt(AttemptResult.Withdrawn, null));
        Assert.Equal(JobState.Withdrawn, claimed.State);
        Assert.Equal(JobSettlement.Unchanged, claimed.EndAttempt(AttemptResult.Failed, "late"));
    }

    [Theory]
    [InlineData(JobState.Available, 0)]
    [InlineData(JobState.Succeeded, 1)]
    [InlineData(JobState.Failed, 3)]
    [InlineData(JobState.Withdrawn, 1)]
    public void Ending_an_attempt_of_a_job_that_is_not_claimed_changes_nothing(JobState state, int attempts)
    {
        var job = Job.Restore(Guid.NewGuid(), Guid.NewGuid(), JobKind.Detection, new ResourceNeeds(1, 1, false), state, attempts, null);

        foreach (var result in Enum.GetValues<AttemptResult>())
        {
            Assert.Equal(JobSettlement.Unchanged, job.EndAttempt(result, "stale"));
            Assert.Equal(state, job.State);
            Assert.Equal(attempts, job.AttemptCount);
        }

        if (state != JobState.Available)
        {
            Assert.False(job.Claim().IsSuccess);
            Assert.False(job.Withdraw().IsSuccess);
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(Job.MaxAttempts + 1)]
    public void Restore_rejects_attempt_counts_outside_the_limit(int attempts) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Job.Restore(
            Guid.NewGuid(), Guid.NewGuid(), JobKind.Detection, new ResourceNeeds(1, 1, false), JobState.Available, attempts, null));

    [Fact]
    public void Unknown_attempt_result_does_not_settle_a_claim()
    {
        var job = NewJob();
        job.Claim();

        Assert.Throws<ArgumentOutOfRangeException>(() => job.EndAttempt((AttemptResult)int.MaxValue, null));
        Assert.Equal(JobState.Claimed, job.State);
    }

    [Fact]
    public void Successful_retry_clears_the_previous_failure_reason()
    {
        var job = NewJob();
        job.Claim();
        job.EndAttempt(AttemptResult.Expired, JobAttempt.ExpiredReason);
        Assert.Equal(2, job.Claim().Value);

        Assert.Equal(JobSettlement.Succeeded, job.EndAttempt(AttemptResult.Succeeded, null));
        Assert.Null(job.FailureReason);
    }

    [Theory]
    [InlineData(true, false, AttemptResult.Succeeded)]
    [InlineData(true, true, AttemptResult.Failed)]
    [InlineData(false, false, AttemptResult.Failed)]
    [InlineData(false, true, AttemptResult.Failed)]
    public void Outcome_with_unmet_resource_needs_is_a_failure(bool reportedSuccess, bool resourceNeedsUnmet, AttemptResult expected)
    {
        Assert.Equal(expected, JobAttempt.ResultOf(reportedSuccess, resourceNeedsUnmet));
        if (resourceNeedsUnmet)
        {
            Assert.Equal(JobAttempt.ResourceNeedsUnmetReason, JobAttempt.FailureReasonOf(true));
        }
    }

    [Fact]
    public void Reported_failure_uses_the_platform_reason() =>
        Assert.Equal(JobAttempt.DefaultFailureReason, JobAttempt.FailureReasonOf(false));

    [Fact]
    public void Claim_expires_5_minutes_after_the_last_progress_or_the_claim()
    {
        Assert.False(JobAttempt.IsExpired(_now, null, _now.AddMinutes(5).AddTicks(-1)));
        Assert.True(JobAttempt.IsExpired(_now, null, _now.AddMinutes(5)));
        Assert.False(JobAttempt.IsExpired(_now, _now.AddMinutes(4), _now.AddMinutes(8)));
        Assert.True(JobAttempt.IsExpired(_now, _now.AddMinutes(4), _now.AddMinutes(9)));
    }

    [Fact]
    public void Resource_needs_fit_within_a_Manager_s_limits()
    {
        var needs = new ResourceNeeds(2, 4096, RequiresGpu: true);

        Assert.True(needs.FitsWithin(null, null, null));
        Assert.True(needs.FitsWithin(2, 4096, true));
        Assert.False(needs.FitsWithin(1.5m, null, null));
        Assert.False(needs.FitsWithin(null, 2048, null));
        Assert.False(needs.FitsWithin(null, null, false));
        Assert.NotNull(ResourceNeeds.Validate(0, 1));
        Assert.Null(ResourceNeeds.Validate(0.5m, 1));
    }

    [Fact]
    public void Artifact_kind_matches_the_job_kind()
    {
        Assert.Equal("detection-results", Job.ArtifactKindOf(JobKind.Detection));
        Assert.Equal("overlay-video", Job.ArtifactKindOf(JobKind.Render));
    }

    [Fact]
    public void Job_failed_emails_go_to_active_administrators_with_notifications_on()
    {
        var on = Member("on", true, MemberStatus.Active, true);
        var members = new[]
        {
            on,
            Member("off", true, MemberStatus.Active, false),
            Member("revoked", true, MemberStatus.Revoked, true),
            Member("coach", false, MemberStatus.Active, true),
        };

        Assert.Equal([on], NotificationRules.JobFailedRecipients(members));
        Assert.Equal("rig@example.net", NotificationRules.ManagerRevokedRecipient("rig@example.net"));
    }

    private static Job NewJob() => Job.Restore(
        Guid.NewGuid(), Guid.NewGuid(), JobKind.Detection, new ResourceNeeds(1, 1024, false), JobState.Available, 0, null);

    private static Member Member(string name, bool isAdministrator, MemberStatus status, bool notifications) => new()
    {
        Id = Guid.NewGuid(),
        Email = $"{name}@example.org",
        DisplayName = name,
        IsAdministrator = isAdministrator,
        Status = status,
        SecurityStamp = "stamp",
        NotificationEmailsEnabled = notifications,
    };
}
