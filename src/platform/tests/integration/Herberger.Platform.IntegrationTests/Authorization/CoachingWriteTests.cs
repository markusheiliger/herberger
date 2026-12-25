using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Members;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Teams;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.IntegrationTests.Authorization;

[Collection(DependenciesCollection.Name)]
public sealed class CoachingWriteTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Theory]
    [InlineData("roster")]
    [InlineData("team")]
    [InlineData("member")]
    public async Task Match_archive_rechecks_access_before_withdrawing_work(string change)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var member = await Seed.MemberAsync(factory, "Coach", false);
        using var client = await ClientSession.SignInAsync(factory, member);
        var teamId = await MediaSeed.TeamAsync(factory, "Race team", member.Id);
        var matchId = await MediaSeed.MatchAsync(factory, teamId, member.Id);
        var alreadyArchived = await MediaSeed.MatchAsync(factory, teamId, member.Id);
        for (var i = 0; i < 2; i++)
        {
            using var archived = await client.SendAsync(HttpMethod.Post, $"/matches/{alreadyArchived}/archive");
            Assert.Equal(HttpStatusCode.NoContent, archived.StatusCode);
        }

        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, member.Id, [1, 2, 3]);
        var (analysisId, jobId) = await StaffSeed.JobAsync(factory, video.Id, member.Id);
        var teamVersion = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.team WHERE id = @teamId", new { teamId });
        var memberVersion = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.member WHERE id = @Id", new { member.Id });
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        Task<HttpResponseMessage>? request = null;
        await database.WriteAsync(async session =>
        {
            switch (change)
            {
                case "roster":
                    Assert.Equal(teamVersion + 1, (await new SetTeamCoachesCommand(teamId, [], PlatformFactory.Start, teamVersion)
                        .ExecuteAsync(session, ct)).Value);
                    break;
                case "team":
                    Assert.True(await new ArchiveTeamCommand(teamId, PlatformFactory.Start, teamVersion).ExecuteAsync(session, ct));
                    break;
                case "member":
                    Assert.Equal(memberVersion + 1, await new RevokeMemberCommand(member.Id, Guid.NewGuid().ToString("N"), PlatformFactory.Start, memberVersion)
                        .ExecuteAsync(session, ct));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(change));
            }

            request = client.SendAsync(HttpMethod.Post, $"/matches/{matchId}/archive");
            await WaitForAuthorizationLockAsync(factory, request, change == "member" ? "member" : "team", ct);
        }, ct);

        using var denied = await request!;
        await AssertOutOfScopeAsync(factory, denied, member.Id);
        Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT archived_at IS NOT NULL FROM app.match WHERE id = @matchId", new { matchId }));
        Assert.Equal(change == "team" ? "withdrawn" : "waiting",
            await Seed.QueryAsync<string>(factory, "SELECT stage FROM app.analysis WHERE id = @analysisId", new { analysisId }));
        Assert.Equal(change == "team" ? "withdrawn" : "available",
            await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobId", new { jobId }));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Match_write_uses_the_roster_and_team_state_at_commit(bool update, bool archiveTeam)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var member = await Seed.MemberAsync(factory, "Coach", false);
        using var client = await ClientSession.SignInAsync(factory, member);
        var teamId = await MediaSeed.TeamAsync(factory, "Race team", member.Id);
        var matchId = await MediaSeed.MatchAsync(factory, teamId, member.Id);
        var version = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.match WHERE id = @matchId", new { matchId });
        var teamVersion = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.team WHERE id = @teamId", new { teamId });
        var path = update ? $"/matches/{matchId}" : $"/teams/{teamId}/matches";
        var method = update ? HttpMethod.Patch : HttpMethod.Post;
        const string title = "Should not be written";
        if (update)
        {
            using var stale = await client.SendAsync(method, path, new { title }, version + 1);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        }

        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        Task<HttpResponseMessage>? request = null;
        await database.WriteAsync(async session =>
        {
            if (archiveTeam)
            {
                Assert.True(await new ArchiveTeamCommand(teamId, PlatformFactory.Start, teamVersion).ExecuteAsync(session, ct));
            }
            else
            {
                Assert.Equal(teamVersion + 1, (await new SetTeamCoachesCommand(teamId, [], PlatformFactory.Start, teamVersion)
                    .ExecuteAsync(session, ct)).Value);
            }

            request = client.SendAsync(method, path, new { title }, update ? version : null);
            await WaitForAuthorizationLockAsync(factory, request, "team", ct);
        }, ct);

        using var denied = await request!;
        await AssertOutOfScopeAsync(factory, denied, member.Id);
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.match WHERE title = @title", new { title }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lost_coaching_access_denies_analysis_before_creating_detection_work(bool revokeMember)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var member = await Seed.MemberAsync(factory, "Coach", false);
        using var client = await ClientSession.SignInAsync(factory, member);
        var teamId = await MediaSeed.TeamAsync(factory, "Race team", member.Id);
        var matchId = await MediaSeed.MatchAsync(factory, teamId, member.Id);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, member.Id, [1, 2, 3]);
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        Task<HttpResponseMessage>? request = null;
        await database.WriteAsync(async session =>
        {
            if (revokeMember)
            {
                var version = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.member WHERE id = @Id", new { member.Id });
                Assert.Equal(version + 1, await new RevokeMemberCommand(member.Id, Guid.NewGuid().ToString("N"), PlatformFactory.Start, version)
                    .ExecuteAsync(session, ct));
            }
            else
            {
                var version = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.team WHERE id = @teamId", new { teamId });
                Assert.Equal(version + 1, (await new SetTeamCoachesCommand(teamId, [], PlatformFactory.Start, version)
                    .ExecuteAsync(session, ct)).Value);
            }

            request = client.SendAsync(HttpMethod.Post, $"/videos/{video.Id}/analyses");
            await WaitForAuthorizationLockAsync(factory, request, revokeMember ? "member" : "team", ct);
        }, ct);

        using var denied = await request!;
        await AssertOutOfScopeAsync(factory, denied, member.Id);
        Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT EXISTS (SELECT 1 FROM app.analysis)"));
        Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT EXISTS (SELECT 1 FROM app.job WHERE kind = 'detection')"));
    }

    private static async Task WaitForAuthorizationLockAsync(
        PlatformFactory factory, Task<HttpResponseMessage> request, string table, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!await Seed.QueryAsync<bool>(factory, """
            SELECT EXISTS (SELECT 1 FROM pg_stat_activity
                WHERE datname = current_database() AND wait_event_type = 'Lock'
                  AND query LIKE @query AND query LIKE '%FOR SHARE%')
            """, new { query = $"%FROM app.{table}%" }))
        {
            Assert.False(request.IsCompleted, "The write must wait for the authorization change.");
            await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
        }
    }

    private static async Task AssertOutOfScopeAsync(PlatformFactory factory, HttpResponseMessage denied, Guid memberId)
    {
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        await ResponseSchemaValidator.Client.AssertMatchesAsync(denied);
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, """
            SELECT count(*)::int FROM app.access_denial WHERE caller_id = @memberId AND reason = 'out-of-scope'
            """, new { memberId }));
    }
}
