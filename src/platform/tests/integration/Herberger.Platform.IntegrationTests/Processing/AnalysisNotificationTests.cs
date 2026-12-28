using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Email.Dispatch;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.IntegrationTests.Processing;

/// <summary>
/// An analysis outcome emails only the coach who requested it, and only while they are active, have notification
/// emails on and still coach the team (FR-038a, FR-038b).
/// </summary>
[Collection(DependenciesCollection.Name)]
public sealed class AnalysisNotificationTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Fact]
    public async Task Only_the_requesting_coach_is_emailed_when_the_analysis_completes()
    {
        await using var relay = new SmtpCaptureServer();
        await using var factory = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore, relay.Port);
        using var club = await AnalysisDriver.ClubAsync(factory);
        await AssignOtherCoachAsync(club);
        var analysisId = await club.RequestAsync();

        var credential = await ClaimRenderAsync(club, analysisId);
        await AnalysisDriver.SucceedAsync(factory, credential, "overlay-video", [1, 2, 3]);
        await club.WaitForStageAsync(analysisId, "completed");

        Assert.Equal([club.CoachMember.Email], await RecipientsAsync(factory, "analysis-completed"), StringComparer.OrdinalIgnoreCase);
        var dispatcher = factory.Services.GetRequiredService<EmailDispatcher>();
        Assert.Equal(1, await dispatcher.DispatchDueAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, await dispatcher.DispatchDueAsync(TestContext.Current.CancellationToken));
        var delivered = Assert.Single(relay.Messages);
        Assert.Equal(club.CoachMember.Email, Assert.Single(delivered.To.Mailboxes).Address);
        Assert.Contains("Open the match", delivered.TextBody, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("notifications-off")]
    [InlineData("revoked")]
    [InlineData("unassigned")]
    public async Task Completion_sends_no_email_when_the_requester_is_no_longer_eligible(string change)
    {
        await using var relay = new SmtpCaptureServer();
        await using var factory = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore, relay.Port);
        using var club = await AnalysisDriver.ClubAsync(factory);
        await AssignOtherCoachAsync(club);
        var analysisId = await club.RequestAsync();
        var credential = await ClaimRenderAsync(club, analysisId);

        await ChangeRequesterEligibilityAsync(club, change);
        await AnalysisDriver.SucceedAsync(factory, credential, "overlay-video", [1, 2, 3]);
        await club.WaitForStageAsync(analysisId, "completed");

        Assert.Empty(await RecipientsAsync(factory, "analysis-completed"));
        var dispatcher = factory.Services.GetRequiredService<EmailDispatcher>();
        Assert.Equal(0, await dispatcher.DispatchDueAsync(TestContext.Current.CancellationToken));
        Assert.Empty(relay.Messages);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("notifications-off")]
    [InlineData("revoked")]
    [InlineData("unassigned")]
    public async Task A_final_failure_emails_the_requesting_coach_only_while_they_may_receive_it(string change)
    {
        await using var factory = await AnalysisWorkflowTests.CreateAsync(postgres, objectStore);
        using var club = await AnalysisDriver.ClubAsync(factory);
        await AssignOtherCoachAsync(club);
        var analysisId = await club.RequestAsync();
        var jobId = await club.WaitForJobAsync(analysisId, "detection");

        if (change != "none")
        {
            await ChangeRequesterEligibilityAsync(club, change);
        }

        await club.FailAsync(jobId, 3);
        await club.WaitForStageAsync(analysisId, "failed");

        var recipients = await RecipientsAsync(factory, "analysis-failed");
        if (change == "none")
        {
            Assert.Equal([club.CoachMember.Email], recipients, StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            Assert.Empty(recipients);
        }

        // Administrators hear about the failed job itself, not the analysis.
        Assert.DoesNotContain(club.Administrator.Email, recipients, StringComparer.OrdinalIgnoreCase);
    }

    private static async Task AssignOtherCoachAsync(AnalysisDriver club)
    {
        var otherCoach = await Seed.MemberAsync(club.Factory, "Olga Other", false);
        await Seed.ExecuteAsync(club.Factory, "INSERT INTO app.team_assignment (team_id, member_id, assigned_at) VALUES (@TeamId, @Id, now())", new { club.TeamId, otherCoach.Id });
    }

    private static async Task<string> ClaimRenderAsync(AnalysisDriver club, Guid analysisId)
    {
        var detection = await club.WaitForJobAsync(analysisId, "detection");
        var (_, detectionCredential) = await club.Manager.ClaimAsync(detection);
        await AnalysisDriver.SucceedAsync(club.Factory, detectionCredential, "detection-results", "{}"u8.ToArray());
        var render = await club.WaitForJobAsync(analysisId, "render");
        var (_, renderCredential) = await club.Manager.ClaimAsync(render);
        return renderCredential;
    }

    private static Task ChangeRequesterEligibilityAsync(AnalysisDriver club, string change)
    {
        var sql = change switch
        {
            "notifications-off" => "UPDATE app.member SET notification_emails_enabled = false WHERE id = @Id",
            "revoked" => "UPDATE app.member SET status = 'revoked' WHERE id = @Id",
            "unassigned" => "DELETE FROM app.team_assignment WHERE team_id = @TeamId AND member_id = @Id",
            _ => throw new ArgumentOutOfRangeException(nameof(change), change, "Unknown requester eligibility change."),
        };
        return Seed.ExecuteAsync(club.Factory, sql, new { club.TeamId, club.CoachMember.Id });
    }

    private static async Task<string[]> RecipientsAsync(PlatformFactory factory, string template) =>
        await Seed.QueryAsync<string[]?>(
            factory, "SELECT array_agg(recipient::text) FROM app.email_delivery WHERE template = @template", new { template }) ?? [];
}
