using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Persistence.Members;
using Herberger.Platform.Persistence.Sql;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.ContractTests.Infrastructure;

/// <summary>A seeded member and the password they sign in with.</summary>
public sealed record SeededMember(Guid Id, string Email, string DisplayName, string Password);

/// <summary>
/// An HTTPS client with the Management cookie and the antiforgery header that the Web UI sends on unsafe
/// requests (contracts/http-conventions.md).
/// </summary>
public sealed class ManagementSession : IDisposable
{
    public const string Prefix = "/api/management/v1";
    public const string DefaultPassword = "correct horse battery staple";
    private static readonly Uri _baseAddress = new("https://localhost");

    private ManagementSession(HttpClient client, CookieContainer cookies)
    {
        Client = client;
        Cookies = cookies;
    }

    public HttpClient Client { get; }

    public CookieContainer Cookies { get; }

    public static ManagementSession Anonymous(PlatformFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var cookies = new CookieContainerHandler();
        var client = factory.CreateDefaultClient(_baseAddress, new AntiforgeryHeaderHandler(cookies.Container), cookies);
        return new ManagementSession(client, cookies.Container);
    }

    /// <summary>Signs in; for administrators, also fetches the antiforgery token with <c>GET /me</c>.</summary>
    public static async Task<ManagementSession> SignInAsync(PlatformFactory factory, SeededMember member)
    {
        ArgumentNullException.ThrowIfNull(member);
        var session = Anonymous(factory);
        using var response = await session.Client.PostAsJsonAsync(
            $"{Prefix}/auth/sign-in", new { email = member.Email, password = member.Password }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        if ((await JsonAsync(response)).GetProperty("isAdministrator").GetBoolean())
        {
            using var me = await session.GetAsync("/me");
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        }

        return session;
    }

    public Task<HttpResponseMessage> GetAsync(string path) => Client.GetAsync(Prefix + path, TestContext.Current.CancellationToken);

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, int? ifMatch = null)
    {
        var request = new HttpRequestMessage(method, Prefix + path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (ifMatch is { } version)
        {
            request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        }

        return Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.Clone();
    }

    public static async Task<string?> ProblemTypeAsync(HttpResponseMessage response) =>
        (await JsonAsync(response)).GetProperty("type").GetString();

    public void Dispose() => Client.Dispose();

    private sealed class AntiforgeryHeaderHandler(CookieContainer cookies) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get && request.Method != HttpMethod.Head
                && cookies.GetCookies(_baseAddress)["XSRF-TOKEN"] is { } token)
            {
                request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", token.Value);
            }

            return base.SendAsync(request, cancellationToken);
        }
    }
}

/// <summary>Creates members directly in the database for tests.</summary>
public static class Seed
{
    public static async Task<SeededMember> MemberAsync(
        PlatformFactory factory, string displayName, bool isAdministrator, MemberStatus status = MemberStatus.Active)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var time = factory.Services.GetRequiredService<TimeProvider>();
        var hasher = factory.Services.GetRequiredService<IPasswordHasher<Member>>();
        var email = $"{displayName.Replace(' ', '.').ToLowerInvariant()}.{Guid.NewGuid():N}@example.org";
        var member = Member.Invite(email, displayName, isAdministrator, null, time).Value!;
        await factory.Services.GetRequiredService<PlatformDatabase>().WriteAsync(
            async session =>
            {
                await new InviteMemberCommand(member).ExecuteAsync(session, TestContext.Current.CancellationToken);
                if (status != MemberStatus.Invited)
                {
                    member.Activate(hasher.HashPassword(member, ManagementSession.DefaultPassword), time.GetUtcNow());
                    await new ActivateMemberCommand(member).ExecuteAsync(session, TestContext.Current.CancellationToken);
                }

                if (status == MemberStatus.Revoked)
                {
                    await session.Connection.ExecuteAsync(
                        "UPDATE app.member SET status = 'revoked', revoked_at = now() WHERE id = @Id", new { member.Id }, session.Transaction);
                }
            },
            TestContext.Current.CancellationToken);
        return new SeededMember(member.Id, email, displayName, ManagementSession.DefaultPassword);
    }

    public static Task<T> QueryAsync<T>(PlatformFactory factory, string sql, object? parameters = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return factory.Services.GetRequiredService<PlatformDatabase>()
            .ReadAsync(s => s.Connection.QuerySingleAsync<T>(sql, parameters), TestContext.Current.CancellationToken);
    }

    public static Task ExecuteAsync(PlatformFactory factory, string sql, object? parameters = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return factory.Services.GetRequiredService<PlatformDatabase>()
            .WriteAsync(s => s.Connection.ExecuteAsync(sql, parameters, s.Transaction), TestContext.Current.CancellationToken);
    }
}
