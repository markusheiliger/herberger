using Herberger.Platform.Api.Readiness;
using Herberger.Platform.Persistence.Migrations;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.ContractTests.Infrastructure;

/// <summary>Hosts the Platform without dependencies, for checks that need only its endpoint metadata.</summary>
public sealed class ContractTestFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:herberger", "Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=1");
        builder.UseSetting("s3_access_key", "contract-access");
        builder.UseSetting("s3_secret_key", "contract-secret");
        builder.UseSetting("Herberger:ObjectStore:Endpoint", "http://127.0.0.1:1");
        builder.UseSetting("Herberger:Smtp:Host", "127.0.0.1");
        builder.UseSetting("Herberger:Smtp:From", "platform@example.org");
        builder.UseSetting("Herberger:PublicBaseUrl", "https://club.example.org");
        builder.UseSetting("Herberger:Email:DispatcherEnabled", "false");
        builder.UseSetting("Herberger:Workflows:Enabled", "false");
        builder.ConfigureTestServices(services => services.AddSingleton<IReadinessProbe, AlwaysReady>());
    }

    private sealed class AlwaysReady : IReadinessProbe
    {
        public Task<long?> GetAppliedVersionAsync(CancellationToken cancellationToken) => Task.FromResult<long?>(MigrationRunner.LatestVersion);

        public Task<Herberger.Platform.Persistence.Club.BootstrapState?> GetBootstrapStateAsync(CancellationToken cancellationToken) =>
            Task.FromResult<Herberger.Platform.Persistence.Club.BootstrapState?>(new(MigrationRunner.LatestVersion, null));

        public Task<bool> IsObjectStoreAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }
}
