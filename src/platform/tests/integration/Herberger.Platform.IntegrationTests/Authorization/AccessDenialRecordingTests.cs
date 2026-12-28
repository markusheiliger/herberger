using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Dapper;
using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Authorization;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Domain.Authorization;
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

    [Theory]
    [InlineData("client", "token", "unknown")]
    [InlineData("client", "token", "known")]
    [InlineData("client", "refresh", "unknown")]
    [InlineData("client", "refresh", "too-long")]
    [InlineData("management", "sign-in", "unknown")]
    [InlineData("management", "sign-in", "known")]
    public async Task Rejected_authentication_is_audited_once_without_request_values(string area, string operation, string credential)
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var member = await Seed.MemberAsync(factory, "Ada Admin", true);
        var path = $"/auth/{operation}?test=not-audit-data";
        object body = operation == "refresh"
            ? new { refreshToken = credential == "too-long" ? new string('x', 101) : "invalid-refresh-secret" }
            : new { email = credential == "known" ? member.Email : "missing@example.org", password = "invalid-password" };
        using var management = ManagementSession.Anonymous(factory);
        using var client = ClientSession.Anonymous(factory);

        using var response = area == "management"
            ? await management.SendAsync(HttpMethod.Post, path, body)
            : await client.SendAsync(HttpMethod.Post, path, body);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("https://herberger.app/problems/unauthenticated",
            (await ManagementSession.JsonAsync(response)).GetProperty("type").GetString());
        Assert.Equal(("anonymous", (Guid?)null, $"POST /api/{area}/v1/auth/{operation}", "unauthenticated"),
            Assert.Single(await DenialsAsync(factory)));
    }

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

    [Fact]
    public async Task A_transient_audit_write_is_retried_and_the_entry_survives_restart()
    {
        PlatformDependencies dependencies;
        await using (var first = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort()))
        {
            dependencies = first.Dependencies;
            await using var connection = await first.Services.GetRequiredService<PlatformDatabase>().DataSource.OpenConnectionAsync(
                TestContext.Current.CancellationToken);
            await connection.ExecuteAsync("""
                CREATE SEQUENCE app.audit_write_attempt;
                CREATE FUNCTION app.fail_first_audit_write() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF nextval('app.audit_write_attempt') = 1 THEN
                        RAISE EXCEPTION 'transient test failure' USING ERRCODE = '40001';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER fail_first_audit_write BEFORE INSERT ON app.access_denial
                    FOR EACH ROW EXECUTE FUNCTION app.fail_first_audit_write();
                """);
            await Handle(first, NewContext(first, new ClaimsPrincipal(new ClaimsIdentity())), PolicyAuthorizationResult.Challenge());
        }

        await using var restarted = new PlatformFactory(dependencies);
        Assert.Equal(("anonymous", (Guid?)null, $"GET /{Template}", "unauthenticated"), Assert.Single(await DenialsAsync(restarted)));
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

    private static async Task<IReadOnlyList<(string CallerKind, Guid? CallerId, string Operation, string Reason)>> DenialsAsync(PlatformFactory factory)
    {
        await using var connection = await factory.Services.GetRequiredService<PlatformDatabase>().DataSource.OpenConnectionAsync();
        return (await connection.QueryAsync<(string, Guid?, string, string)>(
            "SELECT caller_kind, caller_id, operation, reason FROM app.access_denial ORDER BY occurred_at")).AsList();
    }
}
