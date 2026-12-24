using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;

namespace Herberger.Platform.IntegrationTests.Management;

[Collection(DependenciesCollection.Name)]
public sealed class StaffManagersEndpointsTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Fact]
    public async Task Registration_listing_attempt_history_and_revocation_match_the_management_contract()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        using var session = await ManagementSession.SignInAsync(factory, club.Administrator);
        var contract = ResponseSchemaValidator.Management;

        using var registered = await session.SendAsync(HttpMethod.Post, "/staff-managers", new { displayName = "Garage rig", contactEmail = "rig@example.org" });
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        await contract.AssertMatchesAsync(registered);
        var registration = await ManagementSession.JsonAsync(registered);
        var id = registration.GetProperty("id").GetGuid();
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        using var manager = StaffSession.For(factory, registration.GetProperty("secret").GetString()!);
        await manager.ClaimAsync(jobId);

        using var listed = await session.GetAsync("/staff-managers");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        await contract.AssertMatchesAsync(listed);
        using var attempts = await session.GetAsync($"/staff-managers/{id}/attempts");
        Assert.Equal(HttpStatusCode.OK, attempts.StatusCode);
        await contract.AssertMatchesAsync(attempts);
        Assert.Single((await ManagementSession.JsonAsync(attempts)).GetProperty("items").EnumerateArray());
        using var revoked = await session.SendAsync(HttpMethod.Post, $"/staff-managers/{id}/revoke");
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        await contract.AssertMatchesAsync(revoked);
    }
}
