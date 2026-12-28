using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.ContractTests.Staff;

/// <summary>
/// The Staff Manager endpoints against staff.v1.openapi.yaml: discovery shows no club data, revoked or unknown
/// Managers get 401, and concurrent claims produce exactly one winner (contracts/staff-api.md; FR-041, SC-010).
/// </summary>
[Collection(StaffContractCollection.Name)]
public sealed class StaffManagerContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Staff;
    private static readonly ResponseSchemaValidator _management = ResponseSchemaValidator.Management;

    [Fact]
    public async Task Management_can_reconcile_a_registration_by_its_exact_id_without_revealing_the_secret()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var session = await ManagementSession.SignInAsync(factory, administrator);
        var registrationId = Guid.NewGuid();
        var created = await session.SendAsync(HttpMethod.Post, "/staff-managers",
            new { registrationId, displayName = "Original rig", contactEmail = "rig@example.net" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var registration = await ManagementSession.JsonAsync(created);
        Assert.Equal(registrationId, registration.GetProperty("id").GetGuid());
        var secret = registration.GetProperty("secret").GetString()!;

        var duplicate = await session.SendAsync(HttpMethod.Post, "/staff-managers",
            new { registrationId, displayName = "Replacement rig", contactEmail = "other@example.net" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        await _management.AssertMatchesAsync(duplicate);
        Assert.Contains("registration ID is already in use. Check the existing registration before registering",
            (await ManagementSession.JsonAsync(duplicate)).GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(secret, await duplicate.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);

        var found = await session.GetAsync($"/staff-managers/{registrationId}");
        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        await _management.AssertMatchesAsync(found);
        var status = await ManagementSession.JsonAsync(found);
        Assert.Equal("Original rig", status.GetProperty("displayName").GetString());
        Assert.False(status.TryGetProperty("secret", out _));
        using var manager = StaffSession.For(factory, secret);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync("/manager/me")).StatusCode);
    }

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
        var ownRegistration = await ManagementSession.JsonAsync(me);
        Assert.Equal(["displayName", "id", "status"], ownRegistration.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(managerId, ownRegistration.GetProperty("id").GetGuid());
        Assert.Equal("Garage rig", ownRegistration.GetProperty("displayName").GetString());
        Assert.Equal("active", ownRegistration.GetProperty("status").GetString());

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
        Assert.Contains("job doesn't exist. Refresh the available jobs",
            (await ManagementSession.JsonAsync(missing)).GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Empty((await ManagementSession.JsonAsync(await manager.GetAsync("/manager/jobs/available"))).GetProperty("items").EnumerateArray());

        var released = await manager.SendAsync(HttpMethod.Delete, $"/manager/claims/{claim.GetProperty("attemptId").GetGuid()}");
        await _contract.AssertMatchesAsync(released);
        Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);
        var releaseAgain = await manager.SendAsync(HttpMethod.Delete, $"/manager/claims/{claim.GetProperty("attemptId").GetGuid()}?test=not-audit-data");
        Assert.Equal(HttpStatusCode.NotFound, releaseAgain.StatusCode);
        await _contract.AssertMatchesAsync(releaseAgain);
        Assert.Contains("no open claim with this ID. Check the attempt ID from the claim response",
            (await ManagementSession.JsonAsync(releaseAgain)).GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(("manager", managerId, "DELETE /api/staff/v1/manager/claims/{attemptId:guid}", "out-of-scope"),
            await Seed.QueryAsync<(string, Guid, string, string)>(factory, "SELECT caller_kind, caller_id, operation, reason FROM app.access_denial"));
        var retry = Assert.Single((await ManagementSession.JsonAsync(await manager.GetAsync("/manager/jobs/available"))).GetProperty("items").EnumerateArray());
        Assert.Equal(2, retry.GetProperty("attemptNumber").GetInt32());

        var attempts = await administrator.GetAsync($"/staff-managers/{managerId}/attempts");
        await _management.AssertMatchesAsync(attempts);
        var attempt = Assert.Single((await ManagementSession.JsonAsync(attempts)).GetProperty("items").EnumerateArray());
        Assert.Equal("failed", attempt.GetProperty("result").GetString());
        Assert.Equal("released by Manager", attempt.GetProperty("failureReason").GetString());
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
        Assert.Contains("secret is missing or not accepted. Check the configured secret",
            (await ManagementSession.JsonAsync(unknownMe)).GetProperty("detail").GetString(), StringComparison.Ordinal);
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
                return (await s.SendAsync(HttpMethod.Post, $"/manager/jobs/{jobId}/claims")).StatusCode;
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
