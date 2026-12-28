using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Herberger.Platform.Api.Authentication;
using Herberger.Platform.ContractTests.Client;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Persistence.Recovery;
using Herberger.Platform.Persistence.Sql;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.ContractTests.Management;

[Collection(ContractDependenciesCollection.Name)]
public sealed class AdministrationContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Fact]
    public async Task Recovery_request_and_reset_match_the_contract()
    {
        await using var factory = await CreateAsync();
        var member = await Seed.MemberAsync(factory, "Recovery Member", false);
        using var client = ManagementSession.Anonymous(factory);
        await SendAsync(client, HttpMethod.Post, "/auth/recovery", HttpStatusCode.Accepted, new { member.Email });
        await SendAsync(client, HttpMethod.Post, "/auth/recovery", HttpStatusCode.Accepted, new { email = "unknown@example.test" });
        var token = await Seed.QueryAsync<string>(factory,
            "SELECT model->>'token' FROM app.email_delivery WHERE template = 'recovery' AND recipient = @Email", new { member.Email });
        var path = $"/auth/recovery/{token}";
        await SendAsync(client, HttpMethod.Post, path, HttpStatusCode.BadRequest, new { password = "short" });
        var password = new { password = "a different strong passphrase" };
        await SendAsync(client, HttpMethod.Post, path, HttpStatusCode.NoContent, password);
        await SendAsync(client, HttpMethod.Post, path, HttpStatusCode.NotFound, password);
    }

    [Fact]
    public async Task Member_and_team_administration_match_the_contract()
    {
        await using var factory = await CreateAsync();
        using var admin = await AdministratorAsync(factory);
        var invitation = new { email = "coach@example.test", displayName = "New Coach", isAdministrator = false, creationId = Guid.NewGuid() };
        var member = await SendAsync(admin, HttpMethod.Post, "/members/invitations", HttpStatusCode.Created, invitation, etag: true);
        var memberId = member.GetProperty("id").GetGuid();
        Assert.Equal(invitation.creationId, memberId);
        var path = $"/members/{memberId}";
        await SendAsync(admin, HttpMethod.Post, "/members/invitations", HttpStatusCode.Conflict,
            new { email = "different@example.test", invitation.displayName, invitation.creationId });
        var eligible = await SendAsync(admin, HttpMethod.Get, "/members?eligibleForCoaching=true", HttpStatusCode.OK);
        Assert.Contains(eligible.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == memberId);
        await SendAsync(admin, HttpMethod.Patch, path, HttpStatusCode.PreconditionRequired, new { isAdministrator = true });
        member = await SendAsync(admin, HttpMethod.Patch, path, HttpStatusCode.OK, new { isAdministrator = true },
            Version(member), etag: true);

        var creationId = Guid.NewGuid();
        var team = await SendAsync(admin, HttpMethod.Post, "/teams", HttpStatusCode.Created, new { name = "Under 12", creationId }, etag: true);
        var teamId = team.GetProperty("id").GetGuid();
        Assert.Equal(creationId, teamId);
        await SendAsync(admin, HttpMethod.Post, "/teams", HttpStatusCode.Conflict, new { name = "Different team", creationId });
        var teamPath = $"/teams/{teamId}";
        await SendAsync(admin, HttpMethod.Patch, teamPath, HttpStatusCode.Conflict, new { name = "Under 13" }, Version(team) + 1);
        await AssertAntiforgeryDenialsAsync(factory, admin, HttpMethod.Patch, teamPath, new { name = "Under 13" }, Version(team));
        team = await SendAsync(admin, HttpMethod.Patch, teamPath, HttpStatusCode.OK, new { name = "Under 13" }, Version(team), etag: true);
        team = await SendAsync(admin, HttpMethod.Put, teamPath + "/coaches", HttpStatusCode.OK,
            new { memberIds = new[] { memberId } }, Version(team), etag: true);
        var coaches = await SendAsync(admin, HttpMethod.Get, teamPath + "/coaches", HttpStatusCode.OK);
        Assert.Equal(memberId, Assert.Single(coaches.GetProperty("items").EnumerateArray()).GetProperty("memberId").GetGuid());
        var teams = await SendAsync(admin, HttpMethod.Get, "/teams", HttpStatusCode.OK);
        Assert.Equal(teamId, Assert.Single(teams.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        await AssertAntiforgeryDenialsAsync(factory, admin, HttpMethod.Post, teamPath + "/archive", version: Version(team));
        await SendAsync(admin, HttpMethod.Post, teamPath + "/archive", HttpStatusCode.OK, version: Version(team), etag: true);

        await AssertAntiforgeryDenialsAsync(factory, admin, HttpMethod.Post, path + "/revoke", version: Version(member));
        member = await SendAsync(admin, HttpMethod.Post, path + "/revoke", HttpStatusCode.OK, version: Version(member), etag: true);
        await SendAsync(admin, HttpMethod.Post, path + "/reinvite", HttpStatusCode.OK, version: Version(member), etag: true);
        using var anonymous = ManagementSession.Anonymous(factory);
        await SendAsync(anonymous, HttpMethod.Get, "/teams", HttpStatusCode.Unauthorized);
        await SendAsync(admin, HttpMethod.Get, "/access-denials", HttpStatusCode.OK);
    }

    [Fact]
    public async Task Management_denials_keep_contact_guidance_and_audit_each_request_regardless_of_route_casing()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        var member = await Seed.MemberAsync(factory, "Existing Coach", false);
        using var coach = await ManagementSession.SignInAsync(factory, member);
        var ct = TestContext.Current.CancellationToken;
        const string canonical = ManagementSession.Prefix + "/teams";
        var denialCount = await Seed.QueryAsync<int>(factory, "SELECT count(*) FROM app.access_denial");
        var matchingCount = 0;

        foreach (var path in new[] { canonical, "/API/Management/v1/Teams" })
        {
            using var response = await coach.Client.GetAsync(path, ct);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Empty(ResponseSchemaValidator.Management.Check(HttpMethod.Get, canonical, (int)response.StatusCode,
                response.Content.Headers.ContentType?.ToString(), await response.Content.ReadAsStringAsync(ct)));
            var problem = await ManagementSession.JsonAsync(response);
            Assert.Equal("https://herberger.app/problems/forbidden", problem.GetProperty("type").GetString());
            Assert.Equal(administrator.DisplayName, problem.GetProperty("contact").GetString());
            Assert.Equal($"Your account doesn't have administrator access. Ask {administrator.DisplayName}, one of the club's administrators, if you need it.",
                problem.GetProperty("detail").GetString());
            Assert.Equal(++denialCount, await Seed.QueryAsync<int>(factory, "SELECT count(*) FROM app.access_denial"));
            Assert.Equal(++matchingCount, await Seed.QueryAsync<int>(factory, """
                SELECT count(*) FROM app.access_denial
                WHERE caller_kind = 'member' AND caller_id = @Id AND reason = 'forbidden' AND operation = @operation
                """, new { member.Id, operation = $"GET {canonical}" }));
        }
    }

    [Fact]
    public async Task Created_member_and_team_locations_resolve_for_administrators_even_on_later_pages()
    {
        await using var factory = await CreateAsync();
        using var admin = await AdministratorAsync(factory);
        using var coach = await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Existing Coach", false));
        using var anonymous = ManagementSession.Anonymous(factory);
        await SendAsync(admin, HttpMethod.Post, "/teams", HttpStatusCode.Created, new { name = "First team" });
        factory.Time.Advance(TimeSpan.FromSeconds(1));

        var memberId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        foreach (var (collection, createPath, id, body) in new (string, string, Guid, object)[]
        {
            ("/members", "/members/invitations", memberId, new { email = "later@example.test", displayName = "Later Member", creationId = memberId }),
            ("/teams", "/teams", teamId, new { name = "Later team", creationId = teamId }),
        })
        {
            using var created = await admin.SendAsync(HttpMethod.Post, createPath, body);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            await ResponseSchemaValidator.Management.AssertMatchesAsync(created);
            var location = Assert.IsType<Uri>(created.Headers.Location);
            var path = $"{collection}/{id}";
            Assert.Equal(ManagementSession.Prefix + path, location.OriginalString);
            var first = await SendAsync(admin, HttpMethod.Get, $"{collection}?limit=1", HttpStatusCode.OK);
            Assert.NotEqual(id, Assert.Single(first.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
            Assert.Equal(JsonValueKind.String, first.GetProperty("nextCursor").ValueKind);

            using var lookup = await admin.Client.GetAsync(location, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
            await ResponseSchemaValidator.Management.AssertMatchesAsync(lookup);
            Assert.Equal(id, (await ManagementSession.JsonAsync(lookup)).GetProperty("id").GetGuid());
            Assert.NotNull(lookup.Headers.ETag);
            Assert.Equal(created.Headers.ETag, lookup.Headers.ETag);
            await SendAsync(anonymous, HttpMethod.Get, path, HttpStatusCode.Unauthorized);
            await SendAsync(coach, HttpMethod.Get, path, HttpStatusCode.Forbidden);
            await SendAsync(admin, HttpMethod.Get, $"{collection}/{Guid.Empty}", HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task Reinviting_an_active_member_explains_how_they_can_access_the_club()
    {
        await using var factory = await CreateAsync();
        using var admin = await AdministratorAsync(factory);
        var active = await Seed.MemberAsync(factory, "Active Coach", false);
        var path = $"/members/{active.Id}";
        var member = await SendAsync(admin, HttpMethod.Get, path, HttpStatusCode.OK, etag: true);
        var problem = await SendAsync(admin, HttpMethod.Post, path + "/reinvite", HttpStatusCode.Conflict, version: Version(member));
        Assert.Equal("https://herberger.app/problems/conflict", problem.GetProperty("type").GetString());
        Assert.Equal("This member's access has not been revoked. Ask them to sign in or use their existing invitation instead.",
            problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Email_retry_and_notification_settings_match_the_contract()
    {
        await using var factory = await CreateAsync();
        using var admin = await AdministratorAsync(factory);
        var failedId = Guid.NewGuid();
        await Seed.ExecuteAsync(factory, """
            INSERT INTO app.email_delivery (id, template, recipient, model, status, attempt_count, last_error, created_at)
            VALUES (@failedId, 'job-failed', 'admin@example.test', '{}', 'failed', 3, 'Relay unavailable', @now)
            """, new { failedId, now = PlatformFactory.Start });
        var deliveries = await SendAsync(admin, HttpMethod.Get, "/email-deliveries?status=failed", HttpStatusCode.OK);
        Assert.Equal(failedId, Assert.Single(deliveries.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var retry = $"/email-deliveries/{failedId}/retry";
        var operationId = Guid.NewGuid();
        var receipt = $"/email-deliveries/{failedId}/retries/{operationId}";
        await SendAsync(admin, HttpMethod.Get, receipt, HttpStatusCode.NotFound);
        await AssertAntiforgeryDenialsAsync(factory, admin, HttpMethod.Post, $"{retry}?operationId={operationId}");
        await SendAsync(admin, HttpMethod.Get, receipt, HttpStatusCode.NotFound);
        var firstLocation = await AcceptRetryAsync(operationId);
        await AssertRetryStatusAsync(firstLocation, "queued");
        var tracked = await SendAsync(admin, HttpMethod.Get, $"/email-deliveries?deliveryId={failedId}&limit=1", HttpStatusCode.OK);
        Assert.Equal("queued", Assert.Single(tracked.GetProperty("items").EnumerateArray()).GetProperty("status").GetString());
        var unknown = await SendAsync(admin, HttpMethod.Get, $"/email-deliveries?deliveryId={Guid.NewGuid()}&limit=1", HttpStatusCode.OK);
        Assert.Empty(unknown.GetProperty("items").EnumerateArray());
        var conflict = await SendAsync(admin, HttpMethod.Post, retry, HttpStatusCode.Conflict);
        Assert.Equal("https://herberger.app/problems/conflict", conflict.GetProperty("type").GetString());
        Assert.Equal("This delivery is not marked as failed. Refresh the email delivery list and retry only if it shows a failure.",
            conflict.GetProperty("detail").GetString());
        await Seed.ExecuteAsync(factory, "UPDATE app.email_delivery SET status = 'failed' WHERE id = @failedId", new { failedId });
        Assert.Equal(firstLocation, await AcceptRetryAsync(operationId));
        await AssertRetryStatusAsync(firstLocation, "failed");
        var secondLocation = await AcceptRetryAsync(Guid.NewGuid());
        await AssertRetryStatusAsync(secondLocation, "queued");
        await AssertRetryStatusAsync(firstLocation, "failed");

        await Seed.ExecuteAsync(factory, "UPDATE app.email_delivery SET status = 'failed' WHERE id = @failedId", new { failedId });
        Assert.Null(await AcceptRetryAsync(null));
        var legacy = await SendAsync(admin, HttpMethod.Get, $"/email-deliveries?deliveryId={failedId}&limit=1", HttpStatusCode.OK);
        Assert.Equal("queued", Assert.Single(legacy.GetProperty("items").EnumerateArray()).GetProperty("status").GetString());
        await SendAsync(admin, HttpMethod.Patch, "/me/notification-settings", HttpStatusCode.BadRequest, new { });
        var settings = await SendAsync(admin, HttpMethod.Patch, "/me/notification-settings", HttpStatusCode.OK, new { enabled = false });
        Assert.False(settings.GetProperty("notificationEmailsEnabled").GetBoolean());

        async Task<Uri?> AcceptRetryAsync(Guid? id)
        {
            using var response = await admin.SendAsync(HttpMethod.Post, id is { } operation ? $"{retry}?operationId={operation}" : retry);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            await ResponseSchemaValidator.Management.AssertMatchesAsync(response);
            Assert.Empty(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
            var location = response.Headers.Location;
            if (id is { } receiptId)
            {
                Assert.Equal($"{ManagementSession.Prefix}/email-deliveries/{failedId}/retries/{receiptId}", location?.OriginalString);
            }

            return location;
        }

        async Task AssertRetryStatusAsync(Uri? location, string status)
        {
            using var response = await admin.Client.GetAsync(Assert.IsType<Uri>(location), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await ResponseSchemaValidator.Management.AssertMatchesAsync(response);
            Assert.Equal(status, (await ManagementSession.JsonAsync(response)).GetProperty("status").GetString());
        }
    }

    [Fact]
    public async Task Staff_manager_administration_matches_the_contract()
    {
        await using var factory = await CreateAsync();
        using var admin = await AdministratorAsync(factory);
        await SendAsync(admin, HttpMethod.Post, "/staff-managers", HttpStatusCode.BadRequest, new { displayName = "" });
        var registered = await SendAsync(admin, HttpMethod.Post, "/staff-managers", HttpStatusCode.Created,
            new { displayName = "Compute Host", contactEmail = "compute@example.test" });
        Assert.StartsWith("hm_", registered.GetProperty("secret").GetString(), StringComparison.Ordinal);
        var id = registered.GetProperty("id").GetGuid();
        var managers = await SendAsync(admin, HttpMethod.Get, "/staff-managers", HttpStatusCode.OK);
        var manager = Assert.Single(managers.GetProperty("items").EnumerateArray());
        Assert.Equal(id, manager.GetProperty("id").GetGuid());
        Assert.False(manager.TryGetProperty("secret", out _));
        await SendAsync(admin, HttpMethod.Get, $"/staff-managers/{id}/attempts", HttpStatusCode.OK);
        await SendAsync(admin, HttpMethod.Get, $"/staff-managers/{Guid.Empty}/attempts", HttpStatusCode.NotFound);
        await AssertAntiforgeryDenialsAsync(factory, admin, HttpMethod.Post, $"/staff-managers/{id}/revoke");
        var revoked = await SendAsync(admin, HttpMethod.Post, $"/staff-managers/{id}/revoke", HttpStatusCode.OK);
        Assert.Equal("completed", revoked.GetProperty("settlementStatus").GetString());
        var status = await SendAsync(admin, HttpMethod.Get, $"/staff-managers/{id}", HttpStatusCode.OK);
        Assert.Equal("completed", status.GetProperty("settlementStatus").GetString());
        await SendAsync(admin, HttpMethod.Get, $"/staff-managers/{Guid.Empty}", HttpStatusCode.NotFound);
        await SendAsync(admin, HttpMethod.Post, $"/staff-managers/{id}/revoke", HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Lost_registration_response_can_be_checked_without_receiving_the_secret_again()
    {
        await using var factory = await CreateAsync();
        using var admin = await AdministratorAsync(factory);
        var registrationId = Guid.NewGuid();
        var path = $"/staff-managers/{registrationId}";
        var request = new { registrationId, displayName = "Compute Host", contactEmail = "compute@example.test" };
        await SendAsync(admin, HttpMethod.Get, path, HttpStatusCode.NotFound);
        using (var response = await admin.SendAsync(HttpMethod.Post, "/staff-managers", request))
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Equal(ManagementSession.Prefix + path, response.Headers.Location?.OriginalString);
        }

        var manager = await SendAsync(admin, HttpMethod.Get, path, HttpStatusCode.OK);
        Assert.Equal(registrationId, manager.GetProperty("id").GetGuid());
        Assert.Equal(request.displayName, manager.GetProperty("displayName").GetString());
        Assert.Equal("active", manager.GetProperty("status").GetString());
        Assert.False(manager.TryGetProperty("secret", out _));
        var conflict = await SendAsync(admin, HttpMethod.Post, "/staff-managers", HttpStatusCode.Conflict, request);
        Assert.False(conflict.TryGetProperty("secret", out _));
        await SendAsync(admin, HttpMethod.Post, path + "/revoke", HttpStatusCode.OK);
    }

    [Fact]
    public async Task Analysis_listing_and_media_deletion_match_the_contract()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:Media:CleanupEnabled"] = "false" });
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (analysisId, artifactId, _) = await ClientAnalysesContractTests.CompletedAnalysisAsync(
            factory, club.VideoId, club.Coach.Id, club.Administrator.Id);
        using var admin = await ManagementSession.SignInAsync(factory, club.Administrator);
        var analyses = await SendAsync(admin, HttpMethod.Get, "/analyses?stage=completed", HttpStatusCode.OK);
        Assert.Equal(analysisId, Assert.Single(analyses.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        await SendAsync(admin, HttpMethod.Get, $"/analyses/{Guid.Empty}", HttpStatusCode.NotFound);
        var analysis = await SendAsync(admin, HttpMethod.Get, $"/analyses/{analysisId}", HttpStatusCode.OK);
        var artifact = Assert.Single(analysis.GetProperty("artifacts").EnumerateArray(), item => item.GetProperty("id").GetGuid() == artifactId);
        var videos = await SendAsync(admin, HttpMethod.Get, $"/videos?matchId={club.MatchId}", HttpStatusCode.OK);
        var video = Assert.Single(videos.GetProperty("items").EnumerateArray());

        foreach (var (path, version) in new[] { ($"/artifacts/{artifactId}", Version(artifact)), ($"/videos/{club.VideoId}", Version(video)) })
        {
            await SendAsync(admin, HttpMethod.Delete, path, HttpStatusCode.PreconditionRequired);
            await SendAsync(admin, HttpMethod.Delete, path, HttpStatusCode.Conflict, version: version + 1);
            var requestedOperation = Guid.NewGuid();
            await SendAsync(admin, HttpMethod.Get, $"/media-deletions/{requestedOperation}", HttpStatusCode.NotFound);
            await AssertAntiforgeryDenialsAsync(factory, admin, HttpMethod.Delete,
                $"{path}?operationId={requestedOperation}", version: version);
            await SendAsync(admin, HttpMethod.Get, $"/media-deletions/{requestedOperation}", HttpStatusCode.NotFound);
            using var deleted = await admin.SendAsync(HttpMethod.Delete, $"{path}?operationId={requestedOperation}", ifMatch: version);
            Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
            await ResponseSchemaValidator.Management.AssertMatchesAsync(deleted);
            var operation = await ManagementSession.JsonAsync(deleted);
            var operationId = operation.GetProperty("id").GetGuid();
            Assert.Equal(requestedOperation, operationId);
            var discovering = path.StartsWith("/videos/", StringComparison.Ordinal);
            Assert.Equal(discovering, operation.GetProperty("discovering").GetBoolean());
            var progressPath = $"/media-deletions/{operationId}";
            Assert.Equal(ManagementSession.Prefix + progressPath, deleted.Headers.Location?.OriginalString);
            var progress = await SendAsync(admin, HttpMethod.Get, progressPath, HttpStatusCode.OK);
            Assert.Equal(operationId, progress.GetProperty("id").GetGuid());
            Assert.Equal(discovering, progress.GetProperty("discovering").GetBoolean());
            await SendAsync(admin, HttpMethod.Delete, path, HttpStatusCode.NotFound, version: version);

            var database = factory.Services.GetRequiredService<PlatformDatabase>();
            await CompleteKnownFilesAsync(database, factory.Time.GetUtcNow(), ct);
            if (discovering)
            {
                var betweenBatches = await SendAsync(admin, HttpMethod.Get, progressPath, HttpStatusCode.OK);
                Assert.True(betweenBatches.GetProperty("discovering").GetBoolean());
                Assert.Equal(0, betweenBatches.GetProperty("remainingObjects").GetInt32());
                Assert.Equal("pending", betweenBatches.GetProperty("status").GetString());

                await database.WriteAsync(s => MediaCleanupQueue.DiscoverAsync(s, factory.Time.GetUtcNow(), ct), ct);
                var discovered = await SendAsync(admin, HttpMethod.Get, progressPath, HttpStatusCode.OK);
                Assert.False(discovered.GetProperty("discovering").GetBoolean());
                Assert.True(discovered.GetProperty("remainingObjects").GetInt32() > 0);
                Assert.Equal("pending", discovered.GetProperty("status").GetString());
                await CompleteKnownFilesAsync(database, factory.Time.GetUtcNow(), ct);
            }

            var completed = await SendAsync(admin, HttpMethod.Get, progressPath, HttpStatusCode.OK);
            Assert.False(completed.GetProperty("discovering").GetBoolean());
            Assert.Equal("completed", completed.GetProperty("status").GetString());
        }

        await SendAsync(admin, HttpMethod.Get, $"/media-deletions/{Guid.Empty}", HttpStatusCode.NotFound);
    }

    private static async Task AssertAntiforgeryDenialsAsync(
        PlatformFactory factory, ManagementSession admin, HttpMethod method, string path, object? json = null, int? version = null)
    {
        var ct = TestContext.Current.CancellationToken;
        var address = new Uri("https://localhost");
        using var client = factory.CreateDefaultClient(address);
        var cookieHeader = admin.Cookies.GetCookieHeader(address);
        var token = Assert.IsType<Cookie>(admin.Cookies.GetCookies(address)[ManagementCookieSetup.AntiforgeryCookie]);
        const string countDenials = "SELECT count(*) FROM app.access_denial";
        var denials = await Seed.QueryAsync<int>(factory, countDenials);

        foreach (var (header, form) in new[] { (false, false), (true, false), (false, true) })
        {
            if (form && json is not null)
            {
                continue;
            }

            using var request = new HttpRequestMessage(method, ManagementSession.Prefix + path);
            request.Headers.Add("Cookie", cookieHeader);
            if (header)
            {
                request.Headers.Add(ManagementCookieSetup.AntiforgeryHeader, "invalid");
            }

            if (version is { } value)
            {
                request.Headers.Add("If-Match", $"\"{value.ToString(CultureInfo.InvariantCulture)}\"");
            }

            request.Content = form
                ? new FormUrlEncodedContent([new("__RequestVerificationToken", token.Value)])
                : json is null ? null : JsonContent.Create(json);
            using var response = await client.SendAsync(request, ct);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            await ResponseSchemaValidator.Management.AssertMatchesAsync(response);
            var problem = await ManagementSession.JsonAsync(response);
            Assert.Equal("https://herberger.app/problems/forbidden", problem.GetProperty("type").GetString());
            Assert.Equal("The request could not be verified. Reload the page and try again.", problem.GetProperty("detail").GetString());
            Assert.Equal(++denials, await Seed.QueryAsync<int>(factory, countDenials));
        }
    }

    private static Task CompleteKnownFilesAsync(PlatformDatabase database, DateTimeOffset now, CancellationToken ct) =>
        database.WriteAsync(async session =>
        {
            foreach (var key in await MediaCleanupQueue.TakeAsync(session, now, ct))
            {
                await MediaCleanupQueue.CompleteAsync(session, key, ct);
            }
        }, ct);

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());

    private static async Task<ManagementSession> AdministratorAsync(PlatformFactory factory) =>
        await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));

    private static int Version(JsonElement body) => body.GetProperty("version").GetInt32();

    private static async Task<JsonElement> SendAsync(ManagementSession session, HttpMethod method, string path,
        HttpStatusCode expected, object? body = null, int? version = null, bool etag = false)
    {
        using var response = await session.SendAsync(method, path, body, version);
        Assert.True(response.StatusCode == expected, $"{method} {path}: expected {expected}, got {response.StatusCode}.");
        await ResponseSchemaValidator.Management.AssertMatchesAsync(response);
        if (expected is HttpStatusCode.NoContent or HttpStatusCode.Accepted)
        {
            Assert.Empty(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
            return default;
        }

        var json = await ManagementSession.JsonAsync(response);
        if (etag)
        {
            Assert.Equal($"\"{Version(json).ToString(CultureInfo.InvariantCulture)}\"", response.Headers.ETag?.ToString());
        }

        return json;
    }
}
