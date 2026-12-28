using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Email;
using Herberger.Platform.Persistence.Sql;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.IntegrationTests.Management;

/// <summary>Email delivery failures, the Access Denial audit and the notification setting (FR-005, FR-011, FR-038a, FR-038b).</summary>
[Collection(DependenciesCollection.Name)]
public sealed class EmailAndAuditEndpointsTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Management;

    [Fact]
    public async Task Failed_deliveries_are_listed_and_can_be_retried()
    {
        await using var factory = await CreateAsync();
        using var session = await AdministratorAsync(factory);
        var failedId = Guid.NewGuid();
        await Seed.ExecuteAsync(factory, """
            INSERT INTO app.email_delivery (id, template, recipient, model, status, attempt_count, last_error, created_at)
            VALUES (@failedId, 'job-failed', 'coach@example.org', '{}', 'failed', 4, 'Delivery uncertain', now()),
                   (gen_random_uuid(), 'invitation', 'other@example.org', '{}', 'sent', 1, NULL, now())
            """, new { failedId });

        var failed = await session.GetAsync("/email-deliveries?status=failed");
        await _contract.AssertMatchesAsync(failed);
        var items = (await ManagementSession.JsonAsync(failed)).GetProperty("items");
        Assert.Equal(failedId, Assert.Single(items.EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal("Delivery uncertain", items[0].GetProperty("lastError").GetString());

        var exact = await session.GetAsync($"/email-deliveries?deliveryId={failedId}");
        await _contract.AssertMatchesAsync(exact);
        Assert.Equal(failedId, Assert.Single((await ManagementSession.JsonAsync(exact)).GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());

        var operationId = Guid.NewGuid();
        var retryPath = $"/email-deliveries/{failedId}/retry?operationId={operationId}";
        var receiptPath = $"/email-deliveries/{failedId}/retries/{operationId}";
        var retried = await session.SendAsync(HttpMethod.Post, retryPath);
        await _contract.AssertMatchesAsync(retried);
        Assert.Equal(HttpStatusCode.Accepted, retried.StatusCode);
        Assert.Equal(ManagementSession.Prefix + receiptPath, retried.Headers.Location?.OriginalString);
        Assert.Equal(("queued", 0), await Seed.QueryAsync<(string, int)>(factory, "SELECT status, attempt_count FROM app.email_delivery WHERE id = @failedId", new { failedId }));

        await Seed.ExecuteAsync(factory, "UPDATE app.email_delivery SET attempt_count = 1 WHERE id = @failedId", new { failedId });
        var replay = await session.SendAsync(HttpMethod.Post, retryPath);
        await _contract.AssertMatchesAsync(replay);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.Equal(retried.Headers.Location, replay.Headers.Location);
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT attempt_count FROM app.email_delivery WHERE id = @failedId", new { failedId }));

        var receipt = await session.GetAsync(receiptPath);
        await _contract.AssertMatchesAsync(receipt);
        Assert.Equal("queued", (await ManagementSession.JsonAsync(receipt)).GetProperty("status").GetString());
        var unknown = await session.SendAsync(HttpMethod.Post, $"/email-deliveries/{Guid.NewGuid()}/retry?operationId={operationId}");
        await _contract.AssertMatchesAsync(unknown);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        var again = await session.SendAsync(HttpMethod.Post, $"/email-deliveries/{failedId}/retry");
        await _contract.AssertMatchesAsync(again);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("queued or already sent. Refresh Email deliveries",
            (await ManagementSession.JsonAsync(again)).GetProperty("detail").GetString(), StringComparison.Ordinal);

        var db = factory.Services.GetRequiredService<PlatformDatabase>();
        var ct = TestContext.Current.CancellationToken;
        var now = factory.Time.GetUtcNow();
        await db.WriteAsync(s => new MarkEmailSendingCommand(failedId, now.AddMinutes(1)).ExecuteAsync(s, ct), ct);
        await ExpectReceiptAsync(receiptPath, "queued");
        await db.WriteAsync(s => new MarkEmailAttemptFailedCommand(failedId, "Delivery uncertain", null).ExecuteAsync(s, ct), ct);
        await ExpectReceiptAsync(receiptPath, "failed");

        var next = await session.SendAsync(HttpMethod.Post, $"/email-deliveries/{failedId}/retry?operationId={Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.Accepted, next.StatusCode);
        await db.WriteAsync(s => new MarkEmailSendingCommand(failedId, now.AddMinutes(1)).ExecuteAsync(s, ct), ct);
        await db.WriteAsync(s => new MarkEmailSentCommand(failedId, now, []).ExecuteAsync(s, ct), ct);
        await ExpectReceiptAsync(next.Headers.Location!.OriginalString[ManagementSession.Prefix.Length..], "sent");
        await ExpectReceiptAsync(receiptPath, "failed");

        async Task ExpectReceiptAsync(string path, string status)
        {
            var read = await session.GetAsync(path);
            await _contract.AssertMatchesAsync(read);
            Assert.Equal(status, (await ManagementSession.JsonAsync(read)).GetProperty("status").GetString());
        }
    }

    [Fact]
    public async Task Access_denials_are_listed_for_administrators()
    {
        await using var factory = await CreateAsync();
        using var session = await AdministratorAsync(factory);
        using var anonymous = ManagementSession.Anonymous(factory);
        var rejected = await anonymous.GetAsync("/members");
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.Contains("Management session is missing or no longer valid. Sign in again",
            (await ManagementSession.JsonAsync(rejected)).GetProperty("detail").GetString(), StringComparison.Ordinal);

        var response = await session.GetAsync("/access-denials");

        await _contract.AssertMatchesAsync(response);
        var denial = Assert.Single((await ManagementSession.JsonAsync(response)).GetProperty("items").EnumerateArray());
        Assert.Equal(("anonymous", "GET /api/management/v1/members", "unauthenticated"),
            (denial.GetProperty("callerKind").GetString(), denial.GetProperty("operation").GetString(), denial.GetProperty("reason").GetString()));
    }

    [Fact]
    public async Task Administrator_can_turn_notification_emails_off_and_on_without_a_version()
    {
        await using var factory = await CreateAsync();
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        using var session = await ManagementSession.SignInAsync(factory, administrator);

        var response = await session.SendAsync(HttpMethod.Patch, "/me/notification-settings", new { enabled = false });

        await _contract.AssertMatchesAsync(response);
        Assert.False((await ManagementSession.JsonAsync(response)).GetProperty("notificationEmailsEnabled").GetBoolean());
        Assert.False(await Seed.QueryAsync<bool>(factory, "SELECT notification_emails_enabled FROM app.member WHERE id = @Id", new { administrator.Id }));
        var me = await session.GetAsync("/me");
        await _contract.AssertMatchesAsync(me);
        Assert.False((await ManagementSession.JsonAsync(me)).GetProperty("notificationEmailsEnabled").GetBoolean());
        var enabled = await session.SendAsync(HttpMethod.Patch, "/me/notification-settings", new { enabled = true });
        await _contract.AssertMatchesAsync(enabled);
        Assert.True((await ManagementSession.JsonAsync(enabled)).GetProperty("notificationEmailsEnabled").GetBoolean());
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());

    private static async Task<ManagementSession> AdministratorAsync(PlatformFactory factory) =>
        await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
}
