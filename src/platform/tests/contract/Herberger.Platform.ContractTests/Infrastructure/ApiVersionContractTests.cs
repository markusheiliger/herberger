using System.Net;

namespace Herberger.Platform.ContractTests.Infrastructure;

[Collection(ContractDependenciesCollection.Name)]
public sealed class ApiVersionContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Fact]
    public async Task Supported_version_matches_mapped_routes_regardless_of_case()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var administrator = await Seed.MemberAsync(factory, "Administrator", true);
        using var management = await ManagementSession.SignInAsync(factory, administrator);
        using var client = await ClientSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Coach", false));
        var registration = await StaffSeed.ManagerAsync(factory, administrator.Id);
        using var staff = StaffSession.For(factory, registration.Secret);
        var cancellation = TestContext.Current.CancellationToken;

        foreach (var (http, area, endpoint) in new[]
        {
            (management.Client, "Management", "Me"),
            (client.Client, "Client", "Me"),
            (staff.Client, "Staff", "Manager/Me"),
        })
        {
            var prefix = $"/aPi/{area}";
            using var known = await http.GetAsync($"{prefix}/V1/{endpoint}", cancellation);
            Assert.Equal(HttpStatusCode.OK, known.StatusCode);

            foreach (var version in new[] { "v1", "V1" })
            {
                using var missing = await http.GetAsync($"{prefix}/{version}/missing", cancellation);
                Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
                var problem = await ManagementSession.JsonAsync(missing);
                Assert.Equal("https://herberger.app/problems/not-found", problem.GetProperty("type").GetString());
                Assert.False(problem.TryGetProperty("supportedVersions", out _));
            }

            using var unsupported = await http.GetAsync($"{prefix}/V2/{endpoint}", cancellation);
            Assert.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode);
            var unsupportedProblem = await ManagementSession.JsonAsync(unsupported);
            Assert.Equal("https://herberger.app/problems/unsupported-version", unsupportedProblem.GetProperty("type").GetString());
            Assert.Equal("v1", Assert.Single(unsupportedProblem.GetProperty("supportedVersions").EnumerateArray()).GetString());
        }
    }
}
