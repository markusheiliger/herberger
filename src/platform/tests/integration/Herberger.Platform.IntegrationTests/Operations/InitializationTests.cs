using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Dapper;
using Herberger.Platform.Api.Initialization;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Migrations;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.IntegrationTests.Operations;

/// <summary>The one-shot <c>initialize</c> command (FR-035, FR-036, User Story 1 scenarios 1 and 4).</summary>
[Collection(DependenciesCollection.Name)]
public sealed class InitializationTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Fact]
    public async Task Fresh_stamp_is_migrated_with_a_private_bucket_and_one_queued_invitation()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), migrate: false);

        var result = await factory.InitializeAsync();

        Assert.Equal(InitializeResult.Success, result);
        var state = await ReadStateAsync(factory);
        Assert.Equal(MigrationRunner.LatestVersion, state.Version);
        Assert.Equal(("Test Club", 1L, 1L, 1L), (state.ClubName, state.Administrators, state.Tokens, state.QueuedInvitations));
        Assert.Equal("first.admin@example.org", state.InvitationRecipient);
        await AssertBucketIsPrivateAsync(factory);
    }

    [Fact]
    public async Task Running_again_restores_public_access_protections_without_changing_club_data()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), migrate: false);
        Assert.Equal(0, (await factory.InitializeAsync()).ExitCode);
        var before = await ReadBootstrapRowsAsync(factory);
        var store = factory.Services.GetRequiredService<ObjectStore>();
        using var s3 = new AmazonS3Client(new BasicAWSCredentials(RustFsFixture.AccessKey, RustFsFixture.SecretKey),
            new AmazonS3Config { ServiceURL = objectStore.Endpoint.ToString(), ForcePathStyle = true, AuthenticationRegion = "us-east-1" });
        var bucket = store.Bucket;
        const string key = "probe/existing.bin";
        var bytes = "existing footage"u8.ToArray();
        await using var content = new MemoryStream(bytes);
        await store.PutAsync(key, content, "application/octet-stream", ct);
        await s3.DeletePublicAccessBlockAsync(new DeletePublicAccessBlockRequest { BucketName = bucket }, ct);
        await s3.PutBucketPolicyAsync(new PutBucketPolicyRequest
        {
            BucketName = bucket,
            Policy = $$"""
                {"Version":"2012-10-17","Statement":[
                    {"Effect":"Allow","Principal":"*","Action":"s3:ListBucket","Resource":"arn:aws:s3:::{{bucket}}"},
                    {"Effect":"Allow","Principal":"*","Action":"s3:GetObject","Resource":"arn:aws:s3:::{{bucket}}/*"}
                ]}
                """,
        }, ct);

        using var anonymous = new HttpClient();
        var bucketUrl = new Uri(objectStore.Endpoint, $"{bucket}/");
        using var publicListing = await anonymous.GetAsync(bucketUrl, ct);
        using var publicRead = await anonymous.GetAsync(new Uri(bucketUrl, key), ct);
        Assert.Equal(HttpStatusCode.OK, publicListing.StatusCode);
        Assert.Equal(HttpStatusCode.OK, publicRead.StatusCode);

        var again = await factory.InitializeAsync();

        Assert.Equal(InitializeResult.Success, again);
        var access = await s3.GetPublicAccessBlockAsync(new GetPublicAccessBlockRequest { BucketName = bucket }, ct);
        Assert.True(access.PublicAccessBlockConfiguration.BlockPublicAcls);
        Assert.True(access.PublicAccessBlockConfiguration.IgnorePublicAcls);
        Assert.True(access.PublicAccessBlockConfiguration.BlockPublicPolicy);
        Assert.True(access.PublicAccessBlockConfiguration.RestrictPublicBuckets);
        using var privateListing = await anonymous.GetAsync(bucketUrl, ct);
        using var privateRead = await anonymous.GetAsync(new Uri(bucketUrl, key), ct);
        Assert.Equal(HttpStatusCode.Forbidden, privateListing.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, privateRead.StatusCode);
        var stored = new byte[bytes.Length];
        Assert.Equal(bytes.Length, await store.ReadPrefixAsync(key, stored, ct));
        Assert.Equal(bytes, stored);
        Assert.Equal(InitializeResult.Success, await factory.InitializeAsync());
        Assert.Equal(before, await ReadBootstrapRowsAsync(factory));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stalled_bucket_privacy_check_keeps_requests_gated_until_retry(bool cancelByCaller)
    {
        var ct = TestContext.Current.CancellationToken;
        var pause = new StorageRequestPause(request =>
            request.Method == HttpMethod.Get &&
            request.RequestUri?.Query is "?publicAccessBlock" or "?publicAccessBlock=", afterResponse: true);
        var dependencies = new PlatformDependencies(
            await postgres.CreateDatabaseAsync(), objectStore.Endpoint, RustFsFixture.NewBucketName(), SmtpCaptureServer.UnreachablePort());
        await using var factory = new PlatformFactory(dependencies, configureServices: services => services.AddSingleton<HttpClientFactory>(pause));
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(ct);
        guard.CancelAfter(TimeSpan.FromMinutes(1));

        pause.Arm();
        var initialize = InitializeCommand.RunStepsAsync(factory.Services, guard.Token);
        await pause.Paused.WaitAsync(guard.Token);
        if (cancelByCaller)
        {
            await guard.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => initialize);
            await ReadinessTests.AssertNotReadyAsync(factory, "initializing", "bootstrap");
        }
        else
        {
            factory.Time.Advance(TimeSpan.FromSeconds(30));
            var result = await initialize;
            Assert.Equal(1, result.ExitCode);
            Assert.Equal(InitializeCommand.ObjectStoreStep, result.FailedStep);
            Assert.Contains("storage deadline", result.Message, StringComparison.Ordinal);
            await ReadinessTests.AssertNotReadyAsync(factory, "initialization-failed", "object-store");
        }

        Assert.Equal(InitializeResult.Success, await factory.InitializeAsync());
        using var client = factory.CreateClient();
        Assert.Equal((HttpStatusCode.OK, ("ready", (string?)null)), await ReadinessTests.GetReadyAsync(client));
        using var served = await client.GetAsync("/api/client/v1/no-such-endpoint", ct);
        Assert.Equal(HttpStatusCode.NotFound, served.StatusCode);
        await AssertBucketIsPrivateAsync(factory);
    }

    [Fact]
    public async Task Unexpected_bucket_failure_omits_private_path_and_keeps_requests_gated_until_retry()
    {
        const string privatePath = "/private/media-bucket/bootstrap.xml";
        var fault = new BucketFailureClientFactory(privatePath);
        using var logs = DiagnosticLogs.Create();
        var dependencies = new PlatformDependencies(
            await postgres.CreateDatabaseAsync(), objectStore.Endpoint, RustFsFixture.NewBucketName(), SmtpCaptureServer.UnreachablePort());
        await using var factory = new PlatformFactory(dependencies, configureServices: services =>
        {
            services.AddSingleton<HttpClientFactory>(fault);
            DiagnosticLogs.Capture(services, logs);
        });

        var result = await factory.InitializeAsync();

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(InitializeCommand.ObjectStoreStep, result.FailedStep);
        Assert.Contains("IOException", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(privatePath, result.Message, StringComparison.Ordinal);
        Assert.Contains(logs.Entries, entry => entry.Contains("Initialization step object-store failed:", StringComparison.Ordinal) &&
            entry.Contains("IOException", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Entries, entry => entry.Contains(privatePath, StringComparison.Ordinal));
        await ReadinessTests.AssertNotReadyAsync(factory, "initialization-failed", "object-store");

        fault.RestoreRequests();
        Assert.Equal(InitializeResult.Success, await factory.InitializeAsync());
        using var client = factory.CreateClient();
        Assert.Equal((HttpStatusCode.OK, ("ready", (string?)null)), await ReadinessTests.GetReadyAsync(client));
        await AssertBucketIsPrivateAsync(factory);
    }

    [Fact]
    public async Task Missing_club_name_on_first_initialization_fails_naming_the_step()
    {
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:Club:Name"] = "" }, migrate: false);

        var result = await factory.InitializeAsync();

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(InitializeCommand.ClubStep, result.FailedStep);
        Assert.Contains("Herberger__Club__Name", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Failing_migration_stops_initialization_naming_the_step()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), migrate: false);
        await BreakTeamsMigrationAsync(factory);

        var result = await factory.InitializeAsync();

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(InitializeCommand.MigrationsStep, result.FailedStep);
        Assert.Equal(202612210001, (await ReadStateAsync(factory)).Version);
    }

    /// <summary>Makes migration 2 fail by creating a table it is about to create.</summary>
    internal static async Task BreakTeamsMigrationAsync(PlatformFactory factory)
    {
        await using var connection = await factory.Services.GetRequiredService<PlatformDatabase>().DataSource.OpenConnectionAsync();
        await connection.ExecuteAsync("CREATE SCHEMA app; CREATE TABLE app.team (id int);");
    }

    private static async Task AssertBucketIsPrivateAsync(PlatformFactory factory)
    {
        var store = factory.Services.GetRequiredService<ObjectStore>();
        await using (var content = new MemoryStream("secret footage"u8.ToArray()))
        {
            await store.PutAsync("probe/object.bin", content, "application/octet-stream", TestContext.Current.CancellationToken);
        }

        using var anonymous = new HttpClient();
        var bucketUrl = new Uri(factory.Dependencies.ObjectStoreEndpoint, $"{store.Bucket}/");
        var listing = await anonymous.GetAsync(bucketUrl, TestContext.Current.CancellationToken);
        var read = await anonymous.GetAsync(new Uri(bucketUrl, "probe/object.bin"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, listing.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
    }

    private static async Task<StampState> ReadStateAsync(PlatformFactory factory)
    {
        var dataSource = factory.Services.GetRequiredService<PlatformDatabase>().DataSource;
        var version = await MigrationRunner.GetAppliedVersionAsync(dataSource, TestContext.Current.CancellationToken);
        await using var connection = await dataSource.OpenConnectionAsync();
        var row = await connection.QuerySingleAsync<(string?, long, long, long, string?)>("""
            SELECT (SELECT name FROM app.club),
                   (SELECT count(*) FROM app.member WHERE is_administrator),
                   (SELECT count(*) FROM app.member_token WHERE purpose = 'invitation'),
                   (SELECT count(*) FROM app.email_delivery WHERE template = 'invitation' AND status = 'queued'),
                   (SELECT recipient::text FROM app.email_delivery WHERE template = 'invitation' LIMIT 1)
            """);
        return new StampState(version, row.Item1, row.Item2, row.Item3, row.Item4, row.Item5);
    }

    private static async Task<string> ReadBootstrapRowsAsync(PlatformFactory factory)
    {
        await using var connection = await factory.Services.GetRequiredService<PlatformDatabase>().DataSource.OpenConnectionAsync();
        return await connection.QuerySingleAsync<string>("""
            SELECT jsonb_build_array(
                (SELECT jsonb_agg(to_jsonb(c) ORDER BY c.id) FROM app.club c),
                (SELECT jsonb_agg(to_jsonb(m) ORDER BY m.id) FROM app.member m),
                (SELECT jsonb_agg(to_jsonb(t) ORDER BY t.id) FROM app.member_token t),
                (SELECT jsonb_agg(to_jsonb(e) ORDER BY e.id) FROM app.email_delivery e))::text
            """);
    }

    private sealed record StampState(long? Version, string? ClubName, long Administrators, long Tokens, long QueuedInvitations, string? InvitationRecipient);

    private sealed class BucketFailureClientFactory(string privatePath) : HttpClientFactory
    {
        private int _fail = 1;

        public void RestoreRequests() => Volatile.Write(ref _fail, 0);

        public override HttpClient CreateHttpClient(IClientConfig clientConfig) => new(new Handler(this, privatePath));

        private sealed class Handler(BucketFailureClientFactory factory, string privatePath) : DelegatingHandler(new HttpClientHandler())
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Volatile.Read(ref factory._fail) == 1
                    ? Task.FromException<HttpResponseMessage>(new IOException($"Could not read {privatePath}"))
                    : base.SendAsync(request, cancellationToken);
        }
    }
}
