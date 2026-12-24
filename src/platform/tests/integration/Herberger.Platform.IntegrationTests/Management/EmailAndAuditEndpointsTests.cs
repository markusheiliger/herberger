using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Email.Dispatch;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.IntegrationTests.Management;

/// <summary>Email delivery failures, the Access Denial audit and the notification setting (FR-005, FR-011, FR-038a, FR-038b).</summary>
[Collection(DependenciesCollection.Name)]
public sealed class EmailAndAuditEndpointsTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly ResponseSchemaValidator _contract = ResponseSchemaValidator.Management;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Retried_deliveries_report_queued_then_the_actual_relay_outcome(bool relayRecovers)
    {
        await using var smtp = new SmtpCaptureServer(rejectMessages: true);
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, smtp.Port);
        using var session = await AdministratorAsync(factory);
        var failedId = Guid.NewGuid();
        await Seed.ExecuteAsync(factory, """
            INSERT INTO app.email_delivery (id, template, recipient, model, status, attempt_count, last_error, created_at)
            VALUES (@failedId, 'invitation', 'coach@example.org', '{"displayName":"Alex Coach","token":"test-token"}', 'failed', 4, 'The mail relay could not be reached.', now()),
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
        Assert.Equal($"{ManagementSession.Prefix}/email-deliveries/{failedId}", retried.Headers.Location?.OriginalString);
        await AssertStateAsync("queued", 0);
        await AssertFailedCountAsync(0);

        var again = await session.SendAsync(HttpMethod.Post, $"/email-deliveries/{failedId}/retry");
        await _contract.AssertMatchesAsync(again);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        var dispatcher = factory.Services.GetRequiredService<EmailDispatcher>();
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(1, await dispatcher.DispatchDueAsync(ct));
        await AssertStateAsync("queued", 1);
        if (relayRecovers)
        {
            smtp.AllowMessages();
            factory.Time.Advance(TimeSpan.FromMinutes(1));
            Assert.Equal(1, await dispatcher.DispatchDueAsync(ct));
            await AssertStateAsync("sent", 2);
            await AssertFailedCountAsync(0);
            Assert.Single(smtp.Messages);
        }
        else
        {
            foreach (var minutes in new[] { 1, 5, 15 })
            {
                factory.Time.Advance(TimeSpan.FromMinutes(minutes));
                Assert.Equal(1, await dispatcher.DispatchDueAsync(ct));
            }

            await AssertStateAsync("failed", 4);
            await AssertFailedCountAsync(1);
            Assert.Empty(smtp.Messages);
        }

        async Task AssertStateAsync(string state, int attempts)
        {
            using var response = await session.GetAsync($"/email-deliveries/{failedId}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await _contract.AssertMatchesAsync(response);
            var delivery = await ManagementSession.JsonAsync(response);
            Assert.Equal(state, delivery.GetProperty("status").GetString());
            Assert.Equal(attempts, delivery.GetProperty("attemptCount").GetInt32());
        }

        async Task AssertFailedCountAsync(int count)
        {
            using var response = await session.GetAsync("/email-deliveries?status=failed");
            Assert.Equal(count, (await ManagementSession.JsonAsync(response)).GetProperty("items").GetArrayLength());
        }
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
    public async Task Administrator_can_turn_notification_emails_off_and_back_on()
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

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());

    private static async Task<ManagementSession> AdministratorAsync(PlatformFactory factory) =>
        await ManagementSession.SignInAsync(factory, await Seed.MemberAsync(factory, "Ada Admin", true));
}
