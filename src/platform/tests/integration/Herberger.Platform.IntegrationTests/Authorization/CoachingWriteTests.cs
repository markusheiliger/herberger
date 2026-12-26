using System.Net;
using Dapper;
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

    [Theory]
    [InlineData("match-create")]
    [InlineData("match-update")]
    [InlineData("match-archive")]
    [InlineData("analysis")]
    [InlineData("upload-part")]
    [InlineData("upload-cancel")]
    public async Task Password_recovery_invalidates_pending_coaching_writes(string operation)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" });
        var member = await Seed.MemberAsync(factory, "Coach", false);
        using var client = await ClientSession.SignInAsync(factory, member);
        using var anonymous = ManagementSession.Anonymous(factory);
        var teamId = await MediaSeed.TeamAsync(factory, "Recovery team", member.Id);
        var matchId = await MediaSeed.MatchAsync(factory, teamId, member.Id);
        var version = await Seed.QueryAsync<int>(factory, "SELECT version FROM app.match WHERE id = @matchId", new { matchId });
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, member.Id, [1, 2, 3]);
        var archive = operation == "match-archive";
        var jobId = archive ? (await StaffSeed.JobAsync(factory, video.Id, member.Id)).JobId : Guid.Empty;
        var uploadPath = $"/matches/{matchId}/videos/uploads";
        var uploadId = Guid.Empty;
        if (operation is "upload-part" or "upload-cancel")
        {
            using var created = await client.SendAsync(HttpMethod.Post, uploadPath,
                new { fileName = "test.mkv", sizeBytes = 2L, contentType = "video/x-matroska" });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            uploadId = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        }

        using var recovery = await anonymous.SendAsync(HttpMethod.Post, "/auth/recovery", new { member.Email });
        Assert.Equal(HttpStatusCode.Accepted, recovery.StatusCode);
        var recoveryToken = await Seed.QueryAsync<string>(factory, "SELECT model->>'token' FROM app.email_delivery WHERE template = 'recovery'");
        var (reset, pending) = await factory.Services.GetRequiredService<PlatformDatabase>().WriteAsync(async session =>
        {
            // Queue recovery first, while ordinary request reads still see the original authenticated member.
            await session.Connection.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT 1 FROM app.member WHERE id = @Id FOR UPDATE", new { member.Id }, session.Transaction, cancellationToken: ct));
            var resetRequest = anonymous.SendAsync(HttpMethod.Post, $"/auth/recovery/{recoveryToken}", new { password = "a brand new long password" });
            await WaitForLockAsync(factory, resetRequest, "%UPDATE app.member%security_stamp%", ct);

            var write = operation switch
            {
                "match-create" => client.SendAsync(HttpMethod.Post, $"/teams/{teamId}/matches", new { title = "Not committed" }),
                "match-update" => client.SendAsync(HttpMethod.Patch, $"/matches/{matchId}", new { title = "Not committed" }, version),
                "match-archive" => client.SendAsync(HttpMethod.Post, $"/matches/{matchId}/archive"),
                "analysis" => client.SendAsync(HttpMethod.Post, $"/videos/{video.Id}/analyses"),
                "upload-part" => client.PutPartAsync(matchId, uploadId, 1, "{}"u8.ToArray()),
                "upload-cancel" => client.SendAsync(HttpMethod.Delete, $"{uploadPath}/{uploadId}"),
                _ => throw new ArgumentOutOfRangeException(nameof(operation)),
            };
            await WaitForAuthorizationLockAsync(factory, write, "member", ct);
            return (resetRequest, write);
        }, ct);

        using var resetResponse = await reset;
        Assert.Equal(HttpStatusCode.NoContent, resetResponse.StatusCode);
        using var denied = await pending;
        await AssertOutOfScopeAsync(factory, denied, member.Id);
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.match WHERE team_id = @teamId", new { teamId }));
        Assert.True(await Seed.QueryAsync<bool>(factory, """
            SELECT version = @version AND archived_at IS NULL FROM app.match WHERE id = @matchId
            """, new { version, matchId }));
        Assert.Equal(archive ? 1 : 0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.analysis"));
        Assert.Equal(archive ? 1 : 0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.job"));
        Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT EXISTS (SELECT 1 FROM app.withdrawal_wakeup)"));
        if (archive)
        {
            Assert.Equal("available", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobId", new { jobId }));
        }

        if (uploadId != Guid.Empty)
        {
            Assert.Equal("open", await Seed.QueryAsync<string>(factory, "SELECT status FROM app.upload_session WHERE id = @uploadId", new { uploadId }));
            Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT EXISTS (SELECT 1 FROM app.upload_part)"));
        }
    }

    private static Task WaitForAuthorizationLockAsync(
        PlatformFactory factory, Task<HttpResponseMessage> request, string table, CancellationToken cancellationToken) =>
        WaitForLockAsync(factory, request, $"%FROM app.{table}%FOR SHARE%", cancellationToken);

    private static async Task WaitForLockAsync(
        PlatformFactory factory, Task<HttpResponseMessage> request, string query, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!await Seed.QueryAsync<bool>(factory, """
            SELECT EXISTS (SELECT 1 FROM pg_stat_activity
                WHERE datname = current_database() AND wait_event_type = 'Lock'
                  AND query LIKE @query)
            """, new { query }))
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
