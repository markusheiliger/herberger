using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Dapper;
using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Authorization;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Domain.Authorization;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Sql;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.IntegrationTests.Authorization;

/// <summary>Every authorization-caused 401, 403 and 404 is answered with a problem and audited (FR-005).</summary>
[Collection(DependenciesCollection.Name)]
public sealed class AccessDenialRecordingTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private const string Template = "api/client/v1/matches/{matchId}";

    [Fact]
    public async Task Anonymous_request_gets_401_and_is_recorded_without_values()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var context = NewContext(factory, new ClaimsPrincipal(new ClaimsIdentity()));

        await Handle(factory, context, PolicyAuthorizationResult.Challenge());

        Assert.Equal(401, context.Response.StatusCode);
        Assert.Equal("https://herberger.app/problems/unauthenticated", await ProblemTypeAsync(context));
        var denial = Assert.Single(await DenialsAsync(factory));
        Assert.Equal(("anonymous", (Guid?)null, $"GET /{Template}", "unauthenticated"), denial);
    }

    [Fact]
    public async Task Revoked_member_gets_401_recorded_as_revoked()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var memberId = Guid.NewGuid();
        var context = NewContext(factory, PlatformClaims.ForMember(memberId, "stamp", PlatformClaims.ClientScheme));
        var failure = AuthorizationFailure.Failed([new DenialFailureReason(null!, DenialReason.Revoked, "revoked")]);

        await Handle(factory, context, PolicyAuthorizationResult.Forbid(failure));

        Assert.Equal(401, context.Response.StatusCode);
        Assert.Equal(("member", (Guid?)memberId, $"GET /{Template}", "revoked"), Assert.Single(await DenialsAsync(factory)));
    }

    [Theory]
    [InlineData("/api/management/v1/auth/sign-in", false)]
    [InlineData("/api/management/v1/auth/sign-in", true)]
    [InlineData("/api/client/v1/auth/token", false)]
    [InlineData("/api/client/v1/auth/token", true)]
    [InlineData("/api/client/v1/auth/refresh", false)]
    [InlineData("/api/client/v1/auth/refresh", true)]
    public async Task Failed_authentication_records_one_denial_without_submitted_credentials(string path, bool alternate)
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        using var client = factory.CreateDefaultClient(new Uri("https://localhost"));
        var refresh = path.EndsWith("/refresh", StringComparison.Ordinal);
        object body;
        if (refresh)
        {
            body = new { refreshToken = alternate ? new string('x', 101) : "synthetic-invalid-refresh-token" };
        }
        else
        {
            var email = alternate ? (await Seed.MemberAsync(factory, "Existing member", true)).Email : "unknown@example.test";
            body = new { email, password = "synthetic-incorrect-password" };
        }

        using var response = await client.PostAsJsonAsync($"{path}?submitted=synthetic-query-value", body, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var problem = await ManagementSession.JsonAsync(response);
        Assert.Equal("https://herberger.app/problems/unauthenticated", problem.GetProperty("type").GetString());
        Assert.Equal(refresh
            ? "Your session has ended. Sign in again."
            : "The email address or password is incorrect. After several failed attempts, wait a few minutes before trying again.",
            problem.GetProperty("detail").GetString());
        Assert.Equal(("anonymous", (Guid?)null, $"POST {path}", "unauthenticated"), Assert.Single(await DenialsAsync(factory)));
    }

    [Theory]
    [InlineData(MemberTokenPurpose.Invitation, "/auth/invitations/{token}/activate", MemberStatus.Invited, MemberStatus.Active)]
    [InlineData(MemberTokenPurpose.Recovery, "/auth/recovery/{token}", MemberStatus.Active, MemberStatus.Revoked)]
    public async Task Rejected_account_links_are_audited_without_identifying_the_member_or_credential(
        MemberTokenPurpose purpose, string route, MemberStatus eligible, MemberStatus ineligible)
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var expiredMember = await Seed.MemberAsync(factory, "Expired Link Recipient", false, eligible);
        var expired = await IssueTokenAsync(factory, expiredMember.Id, purpose);
        factory.Time.Advance(TimeSpan.FromDays(8));
        var member = await Seed.MemberAsync(factory, "Link Recipient", false, eligible);
        var valid = await IssueTokenAsync(factory, member.Id, purpose);
        var other = await Seed.MemberAsync(factory, "Ineligible Recipient", false, ineligible);
        var ineligibleToken = await IssueTokenAsync(factory, other.Id, purpose);
        using var anonymous = ManagementSession.Anonymous(factory);

        var validPath = route.Replace("{token}", valid, StringComparison.Ordinal);
        using var invalidField = await anonymous.SendAsync(HttpMethod.Post, validPath, new { password = "short" });
        Assert.Equal(HttpStatusCode.BadRequest, invalidField.StatusCode);
        Assert.Equal("https://herberger.app/problems/validation-failed", await ManagementSession.ProblemTypeAsync(invalidField));
        Assert.Empty(await DenialsAsync(factory));

        var body = new { password = "synthetic new password for the member" };
        using var success = await anonymous.SendAsync(HttpMethod.Post, validPath, body);
        Assert.Equal(HttpStatusCode.NoContent, success.StatusCode);
        Assert.Empty(await DenialsAsync(factory));

        var operation = $"POST {ManagementSession.Prefix}{route}";
        var denials = 0;
        foreach (var token in new[] { "unknown-link-token", expired, valid, ineligibleToken })
        {
            var path = route.Replace("{token}", token, StringComparison.Ordinal);
            using var rejected = await anonymous.SendAsync(HttpMethod.Post, $"{path}?submitted=synthetic-query-value", body);
            Assert.Equal(HttpStatusCode.NotFound, rejected.StatusCode);
            var recorded = await DenialsAsync(factory);
            Assert.Equal(++denials, recorded.Count);
            Assert.All(recorded, denial => Assert.Equal(("anonymous", (Guid?)null, operation, "out-of-scope"), denial));
        }

        using var admin = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Audit Admin", true));
        using var response = await admin.GetAsync("/access-denials");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = (await ManagementSession.JsonAsync(response)).GetProperty("items");
        Assert.Equal(denials, items.GetArrayLength());
        Assert.All(items.EnumerateArray(), item =>
        {
            Assert.Equal(["callerKind", "id", "occurredAt", "operation", "reason"],
                item.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
            Assert.Equal("anonymous", item.GetProperty("callerKind").GetString());
            Assert.Equal(operation, item.GetProperty("operation").GetString());
            Assert.Equal("out-of-scope", item.GetProperty("reason").GetString());
        });
    }

    [Fact]
    public async Task Member_without_access_gets_403_recorded_as_forbidden()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var memberId = Guid.NewGuid();
        var context = NewContext(factory, PlatformClaims.ForMember(memberId, "stamp", PlatformClaims.ManagementScheme));
        var failure = AuthorizationFailure.Failed([new DenialFailureReason(null!, DenialReason.Forbidden, "not an administrator")]);

        await Handle(factory, context, PolicyAuthorizationResult.Forbid(failure));

        Assert.Equal(403, context.Response.StatusCode);
        Assert.Equal("https://herberger.app/problems/forbidden", await ProblemTypeAsync(context));
        Assert.Equal("forbidden", Assert.Single(await DenialsAsync(factory)).Reason);
    }

    [Fact]
    public async Task Out_of_scope_resource_gets_404_recorded_as_out_of_scope()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var context = NewContext(factory, PlatformClaims.ForMember(Guid.NewGuid(), "stamp", PlatformClaims.ClientScheme));

        var result = await Denials.NotFoundAsync(context);
        await result.ExecuteAsync(context);

        Assert.Equal(404, context.Response.StatusCode);
        Assert.Equal("out-of-scope", Assert.Single(await DenialsAsync(factory)).Reason);
    }

    [Fact]
    public async Task Entries_older_than_90_days_are_purged()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var recorder = factory.Services.GetRequiredService<AccessDenialRecorder>();
        await recorder.RecordAsync(NewContext(factory, new ClaimsPrincipal(new ClaimsIdentity())), DenialReason.Unauthenticated);
        factory.Time.Advance(TimeSpan.FromDays(89));
        await recorder.RecordAsync(NewContext(factory, new ClaimsPrincipal(new ClaimsIdentity())), DenialReason.Unauthenticated);
        factory.Time.Advance(TimeSpan.FromDays(2));

        // The daily background purge may already have run when time advanced; either way only the recent entry stays.
        await factory.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>()
            .OfType<AccessDenialPurgeService>().Single().PurgeAsync(TestContext.Current.CancellationToken);

        Assert.Single(await DenialsAsync(factory));
    }

    private static DefaultHttpContext NewContext(PlatformFactory factory, ClaimsPrincipal user)
    {
        var context = new DefaultHttpContext { RequestServices = factory.Services.CreateScope().ServiceProvider, User = user };
        context.Request.Method = "GET";
        context.Request.Path = "/api/client/v1/matches/0198f0b4-aaaa-7000-8000-000000000001";
        context.Response.Body = new MemoryStream();
        context.SetEndpoint(new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse(Template), 0, EndpointMetadataCollection.Empty, "test"));
        return context;
    }

    private static Task Handle(PlatformFactory factory, HttpContext context, PolicyAuthorizationResult result) =>
        factory.Services.GetRequiredService<IAuthorizationMiddlewareResultHandler>()
            .HandleAsync(_ => Task.CompletedTask, context, new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(), result);

    private static async Task<string?> ProblemTypeAsync(HttpContext context)
    {
        context.Response.Body.Position = 0;
        using var json = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.False(json.RootElement.TryGetProperty("exception", out _));
        return json.RootElement.GetProperty("type").GetString();
    }

    private static async Task<string> IssueTokenAsync(PlatformFactory factory, Guid memberId, MemberTokenPurpose purpose)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tokens = factory.Services.GetRequiredService<MemberTokenService>();
        var issued = await factory.Services.GetRequiredService<PlatformDatabase>()
            .WriteAsync(session => tokens.IssueAsync(session, memberId, purpose, cancellationToken), cancellationToken);
        return issued.Token;
    }

    private static async Task<IReadOnlyList<(string CallerKind, Guid? CallerId, string Operation, string Reason)>> DenialsAsync(PlatformFactory factory)
    {
        await using var connection = await factory.Services.GetRequiredService<PlatformDatabase>().DataSource.OpenConnectionAsync();
        return (await connection.QueryAsync<(string, Guid?, string, string)>(
            "SELECT caller_kind, caller_id, operation, reason FROM app.access_denial ORDER BY occurred_at")).AsList();
    }
}
