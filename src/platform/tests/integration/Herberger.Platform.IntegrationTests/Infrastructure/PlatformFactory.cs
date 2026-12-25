using Herberger.Platform.Persistence.Club;
using Herberger.Platform.Persistence.Migrations;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Herberger.Platform.ContractTests.Infrastructure;

/// <summary>Where a test's Platform finds its dependencies.</summary>
public sealed record PlatformDependencies(string ConnectionString, Uri ObjectStoreEndpoint, string Bucket, int SmtpPort);

/// <summary>
/// The Platform against real PostgreSQL and RustFS, with a <see cref="FakeTimeProvider"/>, test secrets
/// and the email dispatcher switched off so tests dispatch explicitly (research R15).
/// </summary>
public sealed class PlatformFactory(
    PlatformDependencies dependencies, IReadOnlyDictionary<string, string?>? settings = null, Action<IServiceCollection>? configureServices = null)
    : WebApplicationFactory<Program>
{
    public static readonly DateTimeOffset Start = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    public FakeTimeProvider Time { get; } = new(Start);

    /// <summary>
    /// Creates a fresh database and a factory that uses it. By default the database is fully migrated; pass
    /// <paramref name="migrate"/> = false to start from an empty database.
    /// </summary>
    public static async Task<PlatformFactory> CreateAsync(
        PostgresFixture postgres,
        RustFsFixture objectStore,
        int smtpPort,
        IReadOnlyDictionary<string, string?>? settings = null,
        bool migrate = true)
    {
        ArgumentNullException.ThrowIfNull(postgres);
        ArgumentNullException.ThrowIfNull(objectStore);
        var connectionString = await postgres.CreateDatabaseAsync();
        var bucket = RustFsFixture.NewBucketName();
        if (migrate)
        {
            var ct = TestContext.Current.CancellationToken;
            new MigrationRunner(connectionString).MigrateUp();
            global::Herberger.Platform.Processing.WorkflowStore.EnsureCreated(connectionString);
            using var storage = new ObjectStore(Options.Create(new ObjectStoreOptions
            {
                Endpoint = objectStore.Endpoint,
                Bucket = bucket,
                AccessKey = RustFsFixture.AccessKey,
                SecretKey = RustFsFixture.SecretKey,
            }), TimeProvider.System);
            await storage.EnsurePrivateBucketAsync(ct);

            await using var dataSource = NpgsqlDataSource.Create(connectionString);
            await new PlatformDatabase(dataSource).WriteAsync(
                session => new CompleteInitializationCommand(MigrationRunner.LatestVersion).ExecuteAsync(session, ct), ct);
        }

        return new PlatformFactory(
            new PlatformDependencies(connectionString, objectStore.Endpoint, bucket, smtpPort),
            settings);
    }

    public PlatformDependencies Dependencies => dependencies;

    /// <summary>
    /// Every test uses its own database, so its pooled connections are never reused; dropping them keeps long
    /// runs below the server's connection limit.
    /// </summary>
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Npgsql.NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    /// <summary>Runs the <c>initialize</c> steps against this factory's dependencies.</summary>
    public Task<Api.Initialization.InitializeResult> InitializeAsync() =>
        Api.Initialization.InitializeCommand.RunStepsAsync(Services, TestContext.Current.CancellationToken);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:herberger", dependencies.ConnectionString);
        builder.UseSetting("s3_access_key", RustFsFixture.AccessKey);
        builder.UseSetting("s3_secret_key", RustFsFixture.SecretKey);
        builder.UseSetting("Herberger:ObjectStore:Endpoint", dependencies.ObjectStoreEndpoint.ToString());
        builder.UseSetting("Herberger:ObjectStore:Bucket", dependencies.Bucket);
        builder.UseSetting("Herberger:Smtp:Host", "127.0.0.1");
        builder.UseSetting("Herberger:Smtp:Port", dependencies.SmtpPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("Herberger:Smtp:UseStartTls", "false");
        builder.UseSetting("Herberger:Smtp:From", "platform@example.org");
        builder.UseSetting("Herberger:PublicBaseUrl", "https://club.example.org");
        builder.UseSetting("Herberger:Club:Name", "Test Club");
        builder.UseSetting("Herberger:Club:FirstAdministratorEmail", "first.admin@example.org");
        builder.UseSetting("Herberger:Email:DispatcherEnabled", "false");
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Time);
            configureServices?.Invoke(services);
        });
    }
}
