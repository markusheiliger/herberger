using System.Net;
using Dapper;
using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Management;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Email;
using Herberger.Platform.Persistence.Members;
using Herberger.Platform.Persistence.Sql;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.IntegrationTests.Management;

/// <summary>Email delivery failures, the Access Denial audit and the notification setting (FR-005, FR-011, FR-038a, FR-038b).</summary>
[Collection(DependenciesCollection.Name)]
public sealed class EmailAndAuditEndpointsTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Management;

    [Theory]
    [InlineData(false, StatusCodes.Status403Forbidden, "forbidden")]
    [InlineData(true, StatusCodes.Status401Unauthorized, "revoked")]
    public async Task Administrator_write_guard_refuses_stale_access_before_retrying_email(
        bool rotateCredential, int expectedStatus, string expectedReason)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await CreateAsync();
        var actor = await Seed.MemberAsync(factory, "Former administrator", true);
        await Seed.MemberAsync(factory, "Current administrator", true);
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        var snapshot = (await database.ReadAsync(s => GetMemberForAuthQuery.ById(actor.Id).ExecuteAsync(s, ct), ct))!;
        var id = Guid.NewGuid();
        var operationId = Guid.NewGuid();
        await Seed.ExecuteAsync(factory, """
            UPDATE app.member SET is_administrator = false,
                security_stamp = CASE WHEN @rotateCredential THEN @stamp ELSE security_stamp END
            WHERE id = @Id;
            INSERT INTO app.email_delivery (id, template, recipient, model, status, attempt_count, created_at)
            VALUES (@delivery, 'job-failed', 'admin@example.org', '{}', 'failed', 4, now());
            """, new { actor.Id, rotateCredential, stamp = Guid.NewGuid().ToString("N"), delivery = id });

        const string route = ManagementSession.Prefix + "/email-deliveries/{id:guid}/retry";
        var http = new DefaultHttpContext
        {
            RequestServices = factory.Services,
            User = PlatformClaims.ForMember(actor.Id, snapshot.SecurityStamp, PlatformClaims.ManagementScheme),
            RequestAborted = ct,
        };
        http.Items[MemberValidationHandler.CurrentMemberKey] = snapshot;
        http.Request.Method = HttpMethods.Post;
        http.Request.Path = $"{ManagementSession.Prefix}/email-deliveries/{id}/retry";
        http.SetEndpoint(new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse(route), 0, null, null));

        var result = await AdministratorWrite.ExecuteAsync(http, database,
            s => new RetryEmailDeliveryCommand(id, DateTimeOffset.UnixEpoch, operationId).ExecuteAsync(s, ct),
            _ => TypedResults.Accepted((string?)null), ct);

        Assert.Equal(expectedStatus, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(("failed", 4), await Seed.QueryAsync<(string, int)>(factory,
            "SELECT status, attempt_count FROM app.email_delivery WHERE id = @id", new { id }));
        Assert.False(await Seed.QueryAsync<bool>(factory,
            "SELECT EXISTS (SELECT 1 FROM app.email_retry WHERE id = @operationId)", new { operationId }));
        Assert.Equal(expectedReason, await Seed.QueryAsync<string>(factory, """
            SELECT reason FROM app.access_denial WHERE caller_id = @Id AND operation = @operation
            """, new { actor.Id, operation = $"POST {route}" }));
    }

    [Fact]
    public async Task Failed_deliveries_are_listed_and_can_be_retried()
    {
        await using var factory = await CreateAsync();
        using var session = await AdministratorAsync(factory);
        var failedId = Guid.NewGuid();
        await Seed.ExecuteAsync(factory, """
            INSERT INTO app.email_delivery (id, template, recipient, model, status, attempt_count, last_error, created_at)
            VALUES (@failedId, 'job-failed', 'coach@example.org', '{}', 'failed', 4, 'The mail relay could not be reached.', now()),
                   (gen_random_uuid(), 'invitation', 'other@example.org', '{}', 'sent', 1, NULL, now())
            """, new { failedId });

        var failed = await session.GetAsync("/email-deliveries?status=failed");
        await _contract.AssertMatchesAsync(failed);
        var items = (await ManagementSession.JsonAsync(failed)).GetProperty("items");
        Assert.Equal(failedId, Assert.Single(items.EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal("The mail relay could not be reached.", items[0].GetProperty("lastError").GetString());

        var retried = await session.SendAsync(HttpMethod.Post, $"/email-deliveries/{failedId}/retry");
        await _contract.AssertMatchesAsync(retried);
        Assert.Equal(HttpStatusCode.Accepted, retried.StatusCode);
        Assert.Equal(("queued", 0), await Seed.QueryAsync<(string, int)>(factory, "SELECT status, attempt_count FROM app.email_delivery WHERE id = @failedId", new { failedId }));

        var again = await session.SendAsync(HttpMethod.Post, $"/email-deliveries/{failedId}/retry");
        await _contract.AssertMatchesAsync(again);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Concurrent_retries_accept_only_one_operation_and_replay_its_receipt(bool sameOperation)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await CreateAsync();
        using var session = await AdministratorAsync(factory);
        var deliveryId = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var otherOperation = sameOperation ? operation : Guid.NewGuid();
        await Seed.ExecuteAsync(factory, """
            INSERT INTO app.email_delivery (id, template, recipient, model, status, attempt_count, last_error, created_at)
            VALUES (@deliveryId, 'job-failed', 'coach@example.org', '{}', 'failed', 4, 'Relay offline.', now())
            """, new { deliveryId });

        Task<HttpResponseMessage> first, second;
        var dataSource = factory.Services.GetRequiredService<PlatformDatabase>().DataSource;
        await using (var connection = await dataSource.OpenConnectionAsync(ct))
        await using (var transaction = await connection.BeginTransactionAsync(ct))
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "SELECT 1 FROM app.email_delivery WHERE id = @deliveryId FOR UPDATE",
                new { deliveryId }, transaction, cancellationToken: ct));
            first = RetryAsync(operation);
            second = RetryAsync(otherOperation);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            while (await Seed.QueryAsync<long>(factory, """
                SELECT count(*) FROM pg_stat_activity
                WHERE datname = current_database() AND wait_event_type = 'Lock'
                  AND query LIKE '%app.email_delivery%'
                """) < 2)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
            }

            await transaction.CommitAsync(ct);
        }

        using var firstResponse = await first;
        using var secondResponse = await second;
        await _contract.AssertMatchesAsync(firstResponse);
        await _contract.AssertMatchesAsync(secondResponse);
        var accepted = firstResponse.StatusCode == HttpStatusCode.Accepted ? operation : otherOperation;
        var rejected = accepted == operation ? otherOperation : operation;
        if (sameOperation)
        {
            Assert.Equal(HttpStatusCode.Accepted, firstResponse.StatusCode);
            Assert.Equal(HttpStatusCode.Accepted, secondResponse.StatusCode);
            Assert.Equal(firstResponse.Headers.Location, secondResponse.Headers.Location);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Accepted, accepted == operation ? firstResponse.StatusCode : secondResponse.StatusCode);
            var conflict = accepted == operation ? secondResponse : firstResponse;
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Null(conflict.Headers.Location);
            using var missing = await session.GetAsync(ReceiptPath(rejected));
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        var location = $"{ManagementSession.Prefix}{ReceiptPath(accepted)}";
        Assert.Equal(location, (accepted == operation ? firstResponse : secondResponse).Headers.Location?.OriginalString);
        using var receipt = await session.GetAsync(ReceiptPath(accepted));
        await _contract.AssertMatchesAsync(receipt);
        Assert.Equal("queued", (await ManagementSession.JsonAsync(receipt)).GetProperty("status").GetString());
        Assert.Equal(("queued", 0), await DeliveryStateAsync());
        Assert.Equal(1L, await Seed.QueryAsync<long>(factory,
            "SELECT count(*) FROM app.email_retry WHERE delivery_id = @deliveryId AND NOT superseded", new { deliveryId }));

        await Seed.ExecuteAsync(factory,
            "UPDATE app.email_delivery SET attempt_count = 1 WHERE id = @deliveryId", new { deliveryId });
        using var replay = await RetryAsync(accepted);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.Equal(location, replay.Headers.Location?.OriginalString);
        using var another = await RetryAsync(Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Conflict, another.StatusCode);
        Assert.Equal(("queued", 1), await DeliveryStateAsync());

        Task<HttpResponseMessage> RetryAsync(Guid id) =>
            session.SendAsync(HttpMethod.Post, $"/email-deliveries/{deliveryId}/retry?operationId={id}");

        string ReceiptPath(Guid id) => $"/email-deliveries/{deliveryId}/retries/{id}";

        Task<(string, int)> DeliveryStateAsync() => Seed.QueryAsync<(string, int)>(factory,
            "SELECT status, attempt_count FROM app.email_delivery WHERE id = @deliveryId", new { deliveryId });
    }

    [Fact]
    public async Task Access_denials_are_listed_for_administrators()
    {
        await using var factory = await CreateAsync();
        using var session = await AdministratorAsync(factory);
        using var anonymous = ManagementSession.Anonymous(factory);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/members")).StatusCode);

        var response = await session.GetAsync("/access-denials");

        await _contract.AssertMatchesAsync(response);
        var denial = Assert.Single((await ManagementSession.JsonAsync(response)).GetProperty("items").EnumerateArray());
        Assert.Equal(("anonymous", "GET /api/management/v1/members", "unauthenticated"),
            (denial.GetProperty("callerKind").GetString(), denial.GetProperty("operation").GetString(), denial.GetProperty("reason").GetString()));
    }

    [Fact]
    public async Task Administrator_can_turn_notification_emails_off_and_on()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var session = await ManagementSession.SignInAsync(factory, administrator);

        foreach (var enabled in new[] { false, true })
        {
            var response = await session.SendAsync(HttpMethod.Patch, "/me/notification-settings", new { enabled });

            await _contract.AssertMatchesAsync(response);
            Assert.Equal(enabled, (await ManagementSession.JsonAsync(response)).GetProperty("notificationEmailsEnabled").GetBoolean());
            var me = await session.GetAsync("/me");
            await _contract.AssertMatchesAsync(me);
            Assert.Equal(enabled, (await ManagementSession.JsonAsync(me)).GetProperty("notificationEmailsEnabled").GetBoolean());
        }
    }

    [Fact]
    public async Task Active_non_administrator_can_update_notification_emails_through_client()
    {
        await using var factory = await CreateAsync();
        var coach = await Seed.MemberAsync(factory, "Casey Coach", false);
        using var client = await ClientSession.SignInAsync(factory, coach);
        using var response = await client.SendAsync(HttpMethod.Patch, "/me/notification-settings", new { notificationEmailsEnabled = false });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await ResponseSchemaValidator.Client.AssertMatchesAsync(response);
        Assert.False((await ManagementSession.JsonAsync(response)).GetProperty("notificationEmailsEnabled").GetBoolean());
        Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT notification_emails_enabled FROM app.member WHERE id = @Id", new { coach.Id }));
    }

    [Theory]
    [InlineData("revoked", false, HttpStatusCode.Unauthorized, "revoked")]
    [InlineData("rotated", false, HttpStatusCode.Unauthorized, "revoked")]
    [InlineData("demoted", true, HttpStatusCode.Forbidden, "forbidden")]
    [InlineData("demoted-and-rotated", true, HttpStatusCode.Unauthorized, "revoked")]
    public async Task Notification_write_denies_access_lost_after_request_authorization(
        string change, bool management, HttpStatusCode expectedStatus, string expectedReason)
    {
        const string path = "/me/notification-settings";
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await CreateAsync();
        var member = await Seed.MemberAsync(factory, "Member", management);
        using var administrator = management ? await ManagementSession.SignInAsync(factory, member) : null;
        using var client = management ? null : await ClientSession.SignInAsync(factory, member);
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        Task<HttpResponseMessage>? request = null;

        await database.WriteAsync(async session =>
        {
            var stamp = Guid.NewGuid().ToString("N");
            Assert.Equal(1, await session.Connection.ExecuteAsync(new CommandDefinition("""
                UPDATE app.member
                SET status = CASE WHEN @change = 'revoked' THEN 'revoked' ELSE status END,
                    revoked_at = CASE WHEN @change = 'revoked' THEN now() ELSE revoked_at END,
                    security_stamp = CASE WHEN @change IN ('rotated', 'demoted-and-rotated') THEN @stamp ELSE security_stamp END,
                    is_administrator = is_administrator AND @change NOT IN ('demoted', 'demoted-and-rotated')
                WHERE id = @Id
                """, new { member.Id, change, stamp }, session.Transaction, cancellationToken: ct)));
            request = management
                ? administrator!.SendAsync(HttpMethod.Patch, path, new { enabled = false })
                : client!.SendAsync(HttpMethod.Patch, path, new { notificationEmailsEnabled = false });

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            while (!await Seed.QueryAsync<bool>(factory, """
                SELECT EXISTS (SELECT 1 FROM pg_stat_activity
                    WHERE datname = current_database() AND wait_event_type = 'Lock'
                      AND query LIKE '%UPDATE app.member%' AND query LIKE '%notification_emails_enabled%')
                """))
            {
                Assert.False(request.IsCompleted, "The write must wait for the authorization change.");
                await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
            }
        }, ct);

        using var denied = await request!;
        Assert.Equal(expectedStatus, denied.StatusCode);
        await (management ? _contract : ResponseSchemaValidator.Client).AssertMatchesAsync(denied);
        Assert.True(await Seed.QueryAsync<bool>(factory, "SELECT notification_emails_enabled FROM app.member WHERE id = @Id", new { member.Id }));
        var operation = $"PATCH {(management ? ManagementSession.Prefix : ClientSession.Prefix)}{path}";
        Assert.Equal(expectedReason, await Seed.QueryAsync<string>(factory, """
            SELECT reason FROM app.access_denial WHERE caller_id = @Id AND operation = @operation
            """, new { member.Id, operation }));
    }

    [Fact]
    public async Task Missing_notification_setting_does_not_turn_emails_off()
    {
        await using var factory = await CreateAsync();
        using var session = await AdministratorAsync(factory);

        var response = await session.SendAsync(HttpMethod.Patch, "/me/notification-settings", new { });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await _contract.AssertMatchesAsync(response);
        Assert.True((await ManagementSession.JsonAsync(await session.GetAsync("/me"))).GetProperty("notificationEmailsEnabled").GetBoolean());
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());

    private static async Task<ManagementSession> AdministratorAsync(PlatformFactory factory) =>
        await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
}
