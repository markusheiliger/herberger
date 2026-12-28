using System.Net;
using System.Net.Http.Json;
using Dapper;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Herberger.Platform.IntegrationTests.Authorization;

[Collection(DependenciesCollection.Name)]
public sealed class MemberSignInTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private const string ClientSignIn = "/api/client/v1/auth/token";
    private const string ManagementSignIn = "/api/management/v1/auth/sign-in";
    private const string WrongPassword = "synthetic incorrect password";

    [Theory]
    [InlineData(ClientSignIn)]
    [InlineData(ManagementSignIn)]
    public async Task Sign_in_retries_conflicting_increments_and_resets_and_honors_lockout(string path)
    {
        await using var provisioned = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        await using var connection = new NpgsqlConnection(provisioned.Dependencies.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var hasher = new CompetingPasswordHasher();
        await using var factory = WithHasher(provisioned, hasher);
        var member = await Seed.MemberAsync(factory, "Club member", false);
        using var client = factory.CreateDefaultClient(new Uri("https://localhost"));
        var threshold = factory.Services.GetRequiredService<IOptions<IdentityOptions>>().Value.Lockout.MaxFailedAccessAttempts;

        hasher.BeforeVerification = () => ChangeAccess(connection, member.Id, true);
        await AssertDeniedAsync(client, path, member.Email, WrongPassword);
        var state = await ReadStateAsync(connection, member.Id);
        Assert.Equal(1, state.AccessFailedCount);
        Assert.True(state.IsAdministrator);

        var stampAfterRemoval = Member.NewSecurityStamp();
        hasher.BeforeVerification = () => ChangeAccess(connection, member.Id, false, stampAfterRemoval);
        using var success = await SignInAsync(client, path, member.Email, member.Password);
        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        if (path == ClientSignIn)
        {
            Assert.False(string.IsNullOrEmpty((await ManagementSession.JsonAsync(success)).GetProperty("refreshToken").GetString()));
        }
        else
        {
            Assert.True(success.Headers.Contains("Set-Cookie"));
            Assert.False((await ManagementSession.JsonAsync(success)).GetProperty("isAdministrator").GetBoolean());
        }

        state = await ReadStateAsync(connection, member.Id);
        Assert.Equal(0, state.AccessFailedCount);
        Assert.False(state.IsAdministrator);
        Assert.Equal(stampAfterRemoval, state.SecurityStamp);

        for (var attempt = 1; attempt < threshold; attempt++)
        {
            await AssertDeniedAsync(client, path, member.Email, WrongPassword);
            Assert.Equal(attempt, (await ReadStateAsync(connection, member.Id)).AccessFailedCount);
        }

        hasher.BeforeVerification = () => ChangeAccess(connection, member.Id, true);
        await AssertDeniedAsync(client, path, member.Email, WrongPassword);
        state = await ReadStateAsync(connection, member.Id);
        Assert.NotNull(state.LockoutEnd);
        Assert.Equal(0, state.AccessFailedCount);
        Assert.True(state.IsAdministrator);
        await AssertDeniedAsync(client, path, member.Email, member.Password);
    }

    [Theory]
    [InlineData(ClientSignIn)]
    [InlineData(ManagementSignIn)]
    public async Task Sign_in_with_unresolved_reset_conflicts_issues_no_session_and_is_audited(string path)
    {
        await using var provisioned = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        await using var connection = new NpgsqlConnection(provisioned.Dependencies.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var hasher = new CompetingPasswordHasher();
        await using var factory = WithHasher(provisioned, hasher);
        var member = await Seed.MemberAsync(factory, "Club member", false);
        using var client = factory.CreateDefaultClient(new Uri("https://localhost"));
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE app.member SET access_failed_count = 1, version = version + 1 WHERE id = @Id",
            new { member.Id }, cancellationToken: TestContext.Current.CancellationToken));
        hasher.BeforeVerification = () => connection.Execute(
            "UPDATE app.member SET version = version + 1 WHERE id = @Id", new { member.Id });
        hasher.RepeatUpdate = true;

        await AssertDeniedAsync(client, path, member.Email, member.Password);

        Assert.Equal(1, (await ReadStateAsync(connection, member.Id)).AccessFailedCount);
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM app.member_refresh_token"));
        Assert.Equal(("anonymous", (Guid?)null, $"POST {path}", "unauthenticated"),
            await connection.QuerySingleAsync<(string, Guid?, string, string)>(
                "SELECT caller_kind, caller_id, operation, reason FROM app.access_denial"));
    }

    [Theory]
    [InlineData(ClientSignIn)]
    [InlineData(ManagementSignIn)]
    public async Task Sign_in_rechecks_password_after_a_competing_password_change(string path)
    {
        await using var provisioned = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        await using var connection = new NpgsqlConnection(provisioned.Dependencies.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var hasher = new CompetingPasswordHasher();
        await using var factory = WithHasher(provisioned, hasher);
        var member = await Seed.MemberAsync(factory, "Club member", false);
        using var client = factory.CreateDefaultClient(new Uri("https://localhost"));
        const string newPassword = "synthetic replacement password";
        var newStamp = Member.NewSecurityStamp();
        var hash = hasher.HashPassword(new Member
        {
            Id = member.Id,
            DisplayName = member.DisplayName,
            Email = member.Email,
            SecurityStamp = newStamp,
        }, newPassword);
        hasher.BeforeVerification = () => connection.Execute(
            """
            UPDATE app.member SET password_hash = @hash, security_stamp = @newStamp, version = version + 1
            WHERE id = @Id
            """,
            new { member.Id, hash, newStamp });

        await AssertDeniedAsync(client, path, member.Email, member.Password);
        var state = await ReadStateAsync(connection, member.Id);
        Assert.Equal(1, state.AccessFailedCount);
        Assert.Equal(newStamp, state.SecurityStamp);
        using var success = await SignInAsync(client, path, member.Email, newPassword);
        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        Assert.Equal(0, (await ReadStateAsync(connection, member.Id)).AccessFailedCount);
    }

    private static PlatformFactory WithHasher(PlatformFactory provisioned, CompetingPasswordHasher hasher) =>
        new(provisioned.Dependencies, configureServices: services => services.AddSingleton<IPasswordHasher<Member>>(hasher));

    private static Task<HttpResponseMessage> SignInAsync(HttpClient client, string path, string email, string password) =>
        client.PostAsJsonAsync(path, new { email, password }, TestContext.Current.CancellationToken);

    private static async Task AssertDeniedAsync(HttpClient client, string path, string email, string password)
    {
        using var response = await SignInAsync(client, path, email, password);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        var problem = await ManagementSession.JsonAsync(response);
        Assert.Equal("https://herberger.app/problems/unauthenticated", problem.GetProperty("type").GetString());
        Assert.Equal("The email address or password is incorrect. After several failed attempts, wait a few minutes before trying again.",
            problem.GetProperty("detail").GetString());
        Assert.False(problem.TryGetProperty("accessToken", out _));
    }

    private static void ChangeAccess(NpgsqlConnection connection, Guid id, bool isAdministrator, string? stamp = null) =>
        connection.Execute(
            """
            UPDATE app.member SET is_administrator = @isAdministrator, security_stamp = @stamp, version = version + 1
            WHERE id = @id
            """,
            new { id, isAdministrator, stamp = stamp ?? Member.NewSecurityStamp() });

    private static Task<(int AccessFailedCount, DateTimeOffset? LockoutEnd, bool IsAdministrator, string SecurityStamp)> ReadStateAsync(
        NpgsqlConnection connection, Guid id) =>
        connection.QuerySingleAsync<(int, DateTimeOffset?, bool, string)>(new CommandDefinition(
            "SELECT access_failed_count, lockout_end, is_administrator, security_stamp FROM app.member WHERE id = @id",
            new { id }, cancellationToken: TestContext.Current.CancellationToken));

    private sealed class CompetingPasswordHasher : PasswordHasher<Member>
    {
        public Action? BeforeVerification { get; set; }

        public bool RepeatUpdate { get; set; }

        public override PasswordVerificationResult VerifyHashedPassword(Member user, string hashedPassword, string providedPassword)
        {
            // Commit the competing write after the endpoint loaded the member but before it persists the result.
            var update = BeforeVerification;
            if (!RepeatUpdate)
            {
                BeforeVerification = null;
            }

            update?.Invoke();
            return base.VerifyHashedPassword(user, hashedPassword, providedPassword);
        }
    }
}
