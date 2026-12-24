using System.Net;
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
        Assert.Equal("invited", state.AdministratorStatus);
        Assert.True(state.TokenBelongsToAdministrator);
        await AssertBucketIsPrivateAsync(factory);
    }

    [Fact]
    public async Task Running_again_changes_nothing_and_succeeds()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), migrate: false);
        Assert.Equal(0, (await factory.InitializeAsync()).ExitCode);
        var before = await ReadStateAsync(factory);

        var again = await factory.InitializeAsync();

        Assert.Equal(InitializeResult.Success, again);
        Assert.Equal(before, await ReadStateAsync(factory));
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
    public async Task Missing_administrator_rolls_back_club_creation()
    {
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:Club:FirstAdministratorEmail"] = "" }, migrate: false);

        var result = await factory.InitializeAsync();

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(InitializeCommand.ClubStep, result.FailedStep);
        Assert.Contains("Herberger__Club__FirstAdministratorEmail", result.Message, StringComparison.Ordinal);
        Assert.Null((await ReadStateAsync(factory)).ClubName);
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
        var row = await connection.QuerySingleAsync<(string?, long, long, long, string?, string?, bool, string)>("""
            SELECT (SELECT name FROM app.club),
                   (SELECT count(*) FROM app.member WHERE is_administrator),
                   (SELECT count(*) FROM app.member_token WHERE purpose = 'invitation'),
                   (SELECT count(*) FROM app.email_delivery WHERE template = 'invitation' AND status = 'queued'),
                   (SELECT recipient::text FROM app.email_delivery WHERE template = 'invitation' LIMIT 1),
                   (SELECT status FROM app.member WHERE is_administrator LIMIT 1),
                   EXISTS (SELECT 1 FROM app.member_token t JOIN app.member m ON m.id = t.member_id
                           WHERE m.is_administrator AND t.purpose = 'invitation'),
                   json_build_array(
                       (SELECT json_agg(c ORDER BY c.id) FROM app.club c),
                       (SELECT json_agg(m ORDER BY m.id) FROM app.member m),
                       (SELECT json_agg(t ORDER BY t.id) FROM app.member_token t),
                       (SELECT json_agg(e ORDER BY e.id) FROM app.email_delivery e))::text
            """);
        return new StampState(version, row.Item1, row.Item2, row.Item3, row.Item4, row.Item5, row.Item6, row.Item7, row.Item8);
    }

    private sealed record StampState(
        long? Version, string? ClubName, long Administrators, long Tokens, long QueuedInvitations,
        string? InvitationRecipient, string? AdministratorStatus, bool TokenBelongsToAdministrator, string Rows);
}
