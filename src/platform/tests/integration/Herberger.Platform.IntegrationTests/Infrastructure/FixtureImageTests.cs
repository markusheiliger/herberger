using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.IntegrationTests.Infrastructure;

public sealed class FixtureImageTests
{
    [Fact]
    public async Task Fixtures_resolve_immutable_service_images()
    {
        await using var postgres = new PostgresFixture();
        await using var rustFs = new RustFsFixture();

        AssertPinned(postgres.ImageName);
        AssertPinned(rustFs.ImageName);
    }

    internal static void AssertPinned(string imageName) =>
        Assert.Matches(@"^[^@\s]+@sha256:[0-9a-f]{64}$", imageName);
}
