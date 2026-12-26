using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.ContractTests.Staff;

/// <summary>
/// The Staff Manager endpoints against staff.v1.openapi.yaml: discovery shows no club data, revoked or unknown
/// Managers get 401, and concurrent claims produce exactly one winner (contracts/staff-api.md; FR-041, SC-010).
/// </summary>
[Collection(ContractDependenciesCollection.Name)]
public sealed class StaffManagerContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Staff;
    private static readonly ResponseSchemaValidator _management = ResponseSchemaValidator.Management;

    [Fact]
    public async Task Manager_discovers_claims_and_releases_jobs_without_seeing_club_data()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (analysisId, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id, cpuCores: 2.5m, memoryMib: 2048);
        using var administrator = await ManagementSession.SignInAsync(factory, club.Administrator);

        var registered = await administrator.SendAsync(HttpMethod.Post, "/staff-managers", new { displayName = "Garage rig", contactEmail = "rig@example.net" });
        await _management.AssertMatchesAsync(registered);
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var registration = await ManagementSession.JsonAsync(registered);
        var managerId = registration.GetProperty("id").GetGuid();
        var secret = registration.GetProperty("secret").GetString()!;
        Assert.StartsWith("hm_", secret, StringComparison.Ordinal);
        var listed = await administrator.GetAsync("/staff-managers");
        await _management.AssertMatchesAsync(listed);
        Assert.DoesNotContain(secret, await listed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);

        using var manager = StaffSession.For(factory, secret);
        var me = await manager.GetAsync("/manager/me");
        await _contract.AssertMatchesAsync(me);
        Assert.Equal("Garage rig", (await ManagementSession.JsonAsync(me)).GetProperty("displayName").GetString());

        var available = await manager.GetAsync("/manager/jobs/available");
        await _contract.AssertMatchesAsync(available);
        var body = await available.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        foreach (var clubData in new[] { "Under 12", "Derby day", "Carl", club.VideoId.ToString(), analysisId.ToString(), club.Coach.Email })
        {
            Assert.DoesNotContain(clubData, body, StringComparison.OrdinalIgnoreCase);
        }

        var item = Assert.Single((await ManagementSession.JsonAsync(available)).GetProperty("items").EnumerateArray());
        Assert.Equal(
            ["attemptNumber", "jobId", "kind", "requiredCpuCores", "requiredMemoryMib", "requiresGpu"],
            item.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(1, item.GetProperty("attemptNumber").GetInt32());
        Assert.Equal(2.5m, item.GetProperty("requiredCpuCores").GetDecimal());

        var claimed = await manager.SendAsync(HttpMethod.Post, $"/manager/jobs/{jobId}/claims");
        await _contract.AssertMatchesAsync(claimed);
        Assert.Equal(HttpStatusCode.Created, claimed.StatusCode);
        var claim = await ManagementSession.JsonAsync(claimed);
        Assert.StartsWith("hj_", claim.GetProperty("jobCredential").GetString(), StringComparison.Ordinal);
        Assert.Equal("https://club.example.org", claim.GetProperty("platformBaseUrl").GetString());
        Assert.Equal(PlatformFactory.Start.AddMinutes(5), claim.GetProperty("claimExpiresAt").GetDateTimeOffset());

        var again = await manager.SendAsync(HttpMethod.Post, $"/manager/jobs/{jobId}/claims");
        await _contract.AssertMatchesAsync(again);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var missing = await manager.SendAsync(HttpMethod.Post, $"/manager/jobs/{Guid.NewGuid()}/claims");
        await _contract.AssertMatchesAsync(missing);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Empty((await ManagementSession.JsonAsync(await manager.GetAsync("/manager/jobs/available"))).GetProperty("items").EnumerateArray());

        var released = await manager.SendAsync(HttpMethod.Delete, $"/manager/claims/{claim.GetProperty("attemptId").GetGuid()}");
        await _contract.AssertMatchesAsync(released);
        Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);
        var retry = Assert.Single((await ManagementSession.JsonAsync(await manager.GetAsync("/manager/jobs/available"))).GetProperty("items").EnumerateArray());
        Assert.Equal(2, retry.GetProperty("attemptNumber").GetInt32());

        var attempts = await administrator.GetAsync($"/staff-managers/{managerId}/attempts");
        await _management.AssertMatchesAsync(attempts);
        var attempt = Assert.Single((await ManagementSession.JsonAsync(attempts)).GetProperty("items").EnumerateArray());
        Assert.Equal("failed", attempt.GetProperty("result").GetString());
        Assert.Equal("released by Manager", attempt.GetProperty("failureReason").GetString());
    }

    [Fact]
    public async Task Releasing_a_foreign_or_unknown_claim_returns_the_same_denial_and_audits_both()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var other = await StaffSeed.ManagerAsync(factory, club.Administrator.Id, "Claim owner");
        var caller = await StaffSeed.ManagerAsync(factory, club.Administrator.Id, "Other manager");
        using var owner = StaffSession.For(factory, other.Secret);
        using var manager = StaffSession.For(factory, caller.Secret);
        var (attemptId, credential) = await owner.ClaimAsync(jobId);

        foreach (var id in new[] { attemptId, Guid.NewGuid() })
        {
            using var denied = await manager.SendAsync(HttpMethod.Delete, $"/manager/claims/{id}");
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
            await _contract.AssertMatchesAsync(denied);
            var problem = await ManagementSession.JsonAsync(denied);
            Assert.Equal("https://herberger.app/problems/not-found", problem.GetProperty("type").GetString());
            Assert.Equal("No open claim could be released. Check the claim reference saved by this Staff Manager before retrying.",
                problem.GetProperty("detail").GetString());
        }

        using var job = StaffSession.For(factory, credential);
        using var stillClaimed = await job.GetAsync("/job");
        Assert.Equal(HttpStatusCode.OK, stillClaimed.StatusCode);
        using var administrator = await ManagementSession.SignInAsync(factory, club.Administrator);
        using var audit = await administrator.GetAsync("/access-denials");
        Assert.Equal(HttpStatusCode.OK, audit.StatusCode);
        await _management.AssertMatchesAsync(audit);
        var denials = (await ManagementSession.JsonAsync(audit)).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(2, denials.Length);
        Assert.All(denials, denial =>
        {
            Assert.Equal("manager", denial.GetProperty("callerKind").GetString());
            Assert.Equal(caller.Id, denial.GetProperty("callerId").GetGuid());
            Assert.Equal("DELETE /api/staff/v1/manager/claims/{attemptId:guid}", denial.GetProperty("operation").GetString());
            Assert.Equal("out-of-scope", denial.GetProperty("reason").GetString());
        });
    }

    [Fact]
    public async Task Discovery_filters_by_kind_and_declared_resources()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1]);
        var manager = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        var (_, small) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id, cpuCores: 1, memoryMib: 1024);
        var other = await MediaSeed.AcceptedVideoAsync(factory, club.MatchId, club.Coach.Id, [2]);
        var (_, gpu) = await StaffSeed.JobAsync(factory, other.Id, club.Coach.Id, cpuCores: 8, memoryMib: 16384, requiresGpu: true, createdAfterStart: TimeSpan.FromSeconds(1));
        using var session = StaffSession.For(factory, manager.Secret);

        async Task<Guid[]> JobsAsync(string query) =>
            (await ManagementSession.JsonAsync(await session.GetAsync("/manager/jobs/available" + query)))
                .GetProperty("items").EnumerateArray().Select(i => i.GetProperty("jobId").GetGuid()).ToArray();

        Assert.Equal([small, gpu], await JobsAsync(string.Empty));
        Assert.Equal([small], await JobsAsync("?gpuAvailable=false"));
        Assert.Equal([small], await JobsAsync("?maxCpuCores=4"));
        Assert.Equal([small], await JobsAsync("?maxMemoryMib=2048"));
        Assert.Empty(await JobsAsync("?kind=render"));
        Assert.Equal([small], await JobsAsync("?limit=1"));
        var invalid = await session.GetAsync("/manager/jobs/available?kind=painting");
        await _contract.AssertMatchesAsync(invalid);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task Claiming_a_missing_job_tells_the_manager_to_refresh_available_jobs()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1]);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registration.Secret);
        using var missing = await manager.SendAsync(HttpMethod.Post, $"/manager/jobs/{Guid.NewGuid()}/claims");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        await _contract.AssertMatchesAsync(missing);
        var problem = await ManagementSession.JsonAsync(missing);
        Assert.Equal("https://herberger.app/problems/not-found", problem.GetProperty("type").GetString());
        Assert.Equal("This job could not be found. Refresh the list of available jobs and choose a job from that list.",
            problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Unknown_and_revoked_Managers_get_401()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registered = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var administrator = await ManagementSession.SignInAsync(factory, club.Administrator);

        using var unknown = StaffSession.For(factory, "hm_unknown");
        var unknownMe = await unknown.GetAsync("/manager/me");
        await _contract.AssertMatchesAsync(unknownMe);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownMe.StatusCode);
        const string detail = "The Platform could not authenticate the Staff Manager. Check the configured Staff Manager credential or ask a club administrator for help.";
        Assert.Equal(detail, (await ManagementSession.JsonAsync(unknownMe)).GetProperty("detail").GetString());
        using var anonymous = StaffSession.For(factory, "not-a-secret");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/manager/jobs/available")).StatusCode);
        using var coach = await ClientSession.SignInAsync(factory, club.Coach);
        Assert.Equal(HttpStatusCode.Unauthorized, (await coach.Client.GetAsync(StaffSession.Prefix + "/manager/me", TestContext.Current.CancellationToken)).StatusCode);

        using var manager = StaffSession.For(factory, registered.Secret);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync("/manager/me")).StatusCode);
        var revoked = await administrator.SendAsync(HttpMethod.Post, $"/staff-managers/{registered.Id}/revoke");
        await _management.AssertMatchesAsync(revoked);
        Assert.Equal("revoked", (await ManagementSession.JsonAsync(revoked)).GetProperty("status").GetString());
        var revokedAgain = await administrator.SendAsync(HttpMethod.Post, $"/staff-managers/{registered.Id}/revoke");
        await _management.AssertMatchesAsync(revokedAgain);
        Assert.Equal(HttpStatusCode.Conflict, revokedAgain.StatusCode);

        var claim = await manager.SendAsync(HttpMethod.Post, $"/manager/jobs/{jobId}/claims");
        await _contract.AssertMatchesAsync(claim);
        Assert.Equal(HttpStatusCode.Unauthorized, claim.StatusCode);
        Assert.Equal(detail, (await ManagementSession.JsonAsync(claim)).GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await manager.GetAsync("/manager/me")).StatusCode);
    }

    [Fact]
    public async Task Twenty_concurrent_claims_on_one_job_produce_exactly_one_201()
    {
        await using var factory = await CreateAsync();
        var club = await StaffSeed.ClubAsync(factory, [1]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var sessions = new List<StaffSession>();
        for (var i = 0; i < 20; i++)
        {
            sessions.Add(StaffSession.For(factory, (await StaffSeed.ManagerAsync(factory, club.Administrator.Id, $"Rig {i}")).Secret));
        }

        try
        {
            using var start = new SemaphoreSlim(0);
            var claims = sessions.Select(async s =>
            {
                await start.WaitAsync(TestContext.Current.CancellationToken);
                using var response = await s.SendAsync(HttpMethod.Post, $"/manager/jobs/{jobId}/claims");
                await _contract.AssertMatchesAsync(response);
                if (response.StatusCode == HttpStatusCode.Conflict)
                {
                    var problem = await ManagementSession.JsonAsync(response);
                    Assert.Equal("https://herberger.app/problems/conflict", problem.GetProperty("type").GetString());
                }

                return response.StatusCode;
            }).ToArray();
            start.Release(claims.Length);
            var statuses = await Task.WhenAll(claims);

            Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.Created));
            Assert.Equal(19, statuses.Count(s => s == HttpStatusCode.Conflict));
            Assert.Equal(1L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.job_attempt WHERE job_id = @jobId", new { jobId }));
        }
        finally
        {
            sessions.ForEach(s => s.Dispose());
        }
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
}
