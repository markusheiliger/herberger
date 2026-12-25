using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Teams;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.IntegrationTests.Authorization;

[Collection(DependenciesCollection.Name)]
public sealed class CoachingWriteTests(PostgresFixture postgres, RustFsFixture objectStore)
{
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
                Assert.NotNull(await new ArchiveTeamCommand(teamId, PlatformFactory.Start, teamVersion).ExecuteAsync(session, ct));
            }
            else
            {
                Assert.Equal(teamVersion + 1, (await new SetTeamCoachesCommand(teamId, [], PlatformFactory.Start, teamVersion)
                    .ExecuteAsync(session, ct)).Value);
            }

            request = client.SendAsync(method, path, new { title }, update ? version : null);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            while (!await Seed.QueryAsync<bool>(factory, """
                SELECT EXISTS (SELECT 1 FROM pg_stat_activity
                    WHERE datname = current_database() AND wait_event_type = 'Lock'
                      AND query LIKE '%FROM app.team%' AND query LIKE '%FOR SHARE%')
                """))
            {
                Assert.False(request.IsCompleted, "The write must wait for the team change.");
                await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
            }
        }, ct);

        using var denied = await request!;
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        await ResponseSchemaValidator.Client.AssertMatchesAsync(denied);
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, """
            SELECT count(*)::int FROM app.access_denial WHERE caller_id = @id AND reason = 'out-of-scope'
            """, new { member.Id }));
        Assert.Equal(0, await Seed.QueryAsync<int>(factory, "SELECT count(*)::int FROM app.match WHERE title = @title", new { title }));
    }
}
