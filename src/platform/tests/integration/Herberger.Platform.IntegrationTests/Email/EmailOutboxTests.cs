using System.Net;
using Dapper;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Email.Dispatch;
using Herberger.Platform.Email.Outbox;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Email;
using Herberger.Platform.Persistence.Sql;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.IntegrationTests.Email;

/// <summary>The email outbox and dispatcher against real PostgreSQL and an SMTP sink (research R11).</summary>
[Collection(DependenciesCollection.Name)]
public sealed class EmailOutboxTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly int[] _retryMinutes = [1, 5, 15];
    private static readonly Dictionary<string, string?> _invitationModel = new()
    {
        ["displayName"] = "Alex Coach",
        ["token"] = "single-use-token-123",
    };

    [Fact]
    public async Task Rolled_back_transaction_sends_nothing()
    {
        await using var smtp = new SmtpCaptureServer();
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, smtp.Port);
        var services = factory.Services;
        var ct = TestContext.Current.CancellationToken;

        var database = services.GetRequiredService<PlatformDatabase>();
        await using (var connection = await database.DataSource.OpenConnectionAsync(ct))
        await using (var transaction = await connection.BeginTransactionAsync(ct))
        {
            await services.GetRequiredService<EmailOutbox>().EnqueueAsync(
                new DbSession(connection, transaction), EmailTemplate.Invitation, "alex@example.org", _invitationModel, ct);
            await transaction.RollbackAsync(ct);
        }

        Assert.Equal(0, await services.GetRequiredService<EmailDispatcher>().DispatchDueAsync(ct));
        Assert.Empty(smtp.Messages);
        Assert.Equal(0, await CountAsync(database, "SELECT count(*) FROM app.email_delivery"));
    }

    [Fact]
    public async Task Sent_email_renders_template_and_removes_single_use_token()
    {
        await using var smtp = new SmtpCaptureServer();
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, smtp.Port,
            new Dictionary<string, string?> { ["Herberger:PublicBaseUrl"] = "https://club.example.org/stamp/" });
        var services = factory.Services;
        var ct = TestContext.Current.CancellationToken;
        var database = services.GetRequiredService<PlatformDatabase>();

        await database.WriteAsync(
            s => services.GetRequiredService<EmailOutbox>().EnqueueAsync(s, EmailTemplate.Invitation, "alex@example.org", _invitationModel, ct),
            ct);
        Assert.Equal(1, await services.GetRequiredService<EmailDispatcher>().DispatchDueAsync(ct));

        var message = Assert.Single(smtp.Messages);
        Assert.Equal("alex@example.org", message.To.Mailboxes.Single().Address);
        Assert.Contains("Test Club", message.Subject, StringComparison.Ordinal);
        const string invitationUrl = "https://club.example.org/stamp/invitations/single-use-token-123";
        Assert.Contains(invitationUrl, message.TextBody, StringComparison.Ordinal);
        Assert.Contains($"href=\"{invitationUrl}\"", message.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("Alex Coach", message.HtmlBody, StringComparison.Ordinal);

        await using var connection = await database.DataSource.OpenConnectionAsync(ct);
        var row = await connection.QuerySingleAsync<(string Status, string Model)>(
            "SELECT status, model::text FROM app.email_delivery");
        Assert.Equal("sent", row.Status);
        Assert.DoesNotContain("single-use-token-123", row.Model, StringComparison.Ordinal);
        Assert.Contains("Alex Coach", row.Model, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Template_values_are_html_encoded()
    {
        await using var smtp = new SmtpCaptureServer();
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, smtp.Port);
        var services = factory.Services;
        var ct = TestContext.Current.CancellationToken;
        var model = new Dictionary<string, string?> { ["displayName"] = "<script>alert(1)</script>", ["token"] = "t" };

        await services.GetRequiredService<PlatformDatabase>().WriteAsync(
            s => services.GetRequiredService<EmailOutbox>().EnqueueAsync(s, EmailTemplate.Invitation, "alex@example.org", model, ct),
            ct);
        await services.GetRequiredService<EmailDispatcher>().DispatchDueAsync(ct);

        var message = Assert.Single(smtp.Messages);
        Assert.DoesNotContain("<script>", message.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Recovery_email_is_sent_in_both_formats_when_notifications_are_off()
    {
        await using var relay = new SmtpCaptureServer();
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, relay.Port);
        var member = await Seed.MemberAsync(factory, "Alex Coach", false);
        await Seed.ExecuteAsync(factory, "UPDATE app.member SET notification_emails_enabled = false WHERE id = @Id", new { member.Id });
        using var client = ManagementSession.Anonymous(factory);

        var response = await client.SendAsync(HttpMethod.Post, "/auth/recovery", new { email = member.Email });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var token = await Seed.QueryAsync<string>(factory, "SELECT model->>'token' FROM app.email_delivery WHERE template = 'recovery'");
        Assert.False(string.IsNullOrEmpty(token));
        Assert.Equal(1, await factory.Services.GetRequiredService<EmailDispatcher>().DispatchDueAsync(TestContext.Current.CancellationToken));

        var message = Assert.Single(relay.Messages);
        Assert.Equal(member.Email, message.To.Mailboxes.Single().Address);
        var link = $"https://club.example.org/recovery/{token}";
        Assert.Contains(link, message.TextBody, StringComparison.Ordinal);
        Assert.Contains($"href=\"{link}\"", message.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", message.HtmlBody, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, "The mail relay could not be reached.")]
    [InlineData(true, "The mail relay rejected the message (554).")]
    public async Task Recovery_succeeds_when_relay_fails_and_delivery_retries_then_stops(bool rejectMessages, string expectedError)
    {
        await using var smtp = rejectMessages ? new SmtpCaptureServer(rejectMessages: true) : null;
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, smtp?.Port ?? SmtpCaptureServer.UnreachablePort());
        var services = factory.Services;
        var ct = TestContext.Current.CancellationToken;
        var database = services.GetRequiredService<PlatformDatabase>();
        var dispatcher = services.GetRequiredService<EmailDispatcher>();

        var member = await Seed.MemberAsync(factory, "Alex Coach", false);
        using var anonymous = ManagementSession.Anonymous(factory);
        using var response = await anonymous.SendAsync(HttpMethod.Post, "/auth/recovery", new { email = member.Email });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        Assert.Equal(1, await dispatcher.DispatchDueAsync(ct));
        foreach (var minutes in _retryMinutes)
        {
            factory.Time.Advance(TimeSpan.FromMinutes(minutes) - TimeSpan.FromSeconds(1));
            Assert.Equal(0, await dispatcher.DispatchDueAsync(ct));
            factory.Time.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(1, await dispatcher.DispatchDueAsync(ct));
        }

        await using var connection = await database.DataSource.OpenConnectionAsync(ct);
        var row = await connection.QuerySingleAsync<(string Status, int AttemptCount, string LastError)>(
            "SELECT status, attempt_count, last_error FROM app.email_delivery");
        Assert.Equal("failed", row.Status);
        Assert.Equal(4, row.AttemptCount);
        Assert.Equal(expectedError, row.LastError);

        factory.Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await dispatcher.DispatchDueAsync(ct));
        Assert.Equal(1, await CountAsync(database, "SELECT count(*) FROM app.email_delivery"));
        if (smtp is not null)
        {
            Assert.Empty(smtp.Messages);
        }
    }

    private static async Task<long> CountAsync(PlatformDatabase database, string sql)
    {
        await using var connection = await database.DataSource.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<long>(sql);
    }
}
