using Dapper;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Email;
using Herberger.Platform.Email.Dispatch;
using Herberger.Platform.Email.Outbox;
using Herberger.Platform.Email.Templates;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Processing;
using Herberger.Platform.Persistence.Email;
using Herberger.Platform.Persistence.Sql;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.IntegrationTests.Email;

/// <summary>The email outbox and dispatcher against real PostgreSQL and an SMTP sink (research R11).</summary>
[Collection(DependenciesCollection.Name)]
public sealed class EmailOutboxTests(PostgresFixture postgres, RustFsFixture objectStore)
{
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
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, smtp.Port);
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
        Assert.Contains("https://club.example.org/invitations/single-use-token-123", message.TextBody, StringComparison.Ordinal);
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
        Assert.Contains("&lt;script&gt;", message.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unreachable_relay_retries_at_minutes_one_and_five_then_fails()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var services = factory.Services;
        var ct = TestContext.Current.CancellationToken;
        var database = services.GetRequiredService<PlatformDatabase>();
        var dispatcher = services.GetRequiredService<EmailDispatcher>();

        await database.WriteAsync(
            s => services.GetRequiredService<EmailOutbox>().EnqueueAsync(s, EmailTemplate.Invitation, "alex@example.org", _invitationModel, ct),
            ct);

        Assert.Equal(1, await dispatcher.DispatchDueAsync(ct));
        foreach (var delay in new[] { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(4) })
        {
            factory.Time.Advance(delay - TimeSpan.FromSeconds(1));
            Assert.Equal(0, await dispatcher.DispatchDueAsync(ct));
            factory.Time.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(1, await dispatcher.DispatchDueAsync(ct));
        }

        await using var connection = await database.DataSource.OpenConnectionAsync(ct);
        var row = await connection.QuerySingleAsync<(string Status, int AttemptCount, string LastError)>(
            "SELECT status, attempt_count, last_error FROM app.email_delivery");
        Assert.Equal("failed", row.Status);
        Assert.Equal(3, row.AttemptCount);
        Assert.Equal("The mail relay could not be reached.", row.LastError);

        factory.Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await dispatcher.DispatchDueAsync(ct));
    }

    [Fact]
    public async Task Relay_refusal_does_not_fail_initialization_and_stops_after_three_attempts()
    {
        await using var smtp = new SmtpCaptureServer(SmtpCaptureMode.Refuse);
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, smtp.Port);
        Assert.Equal(0, (await factory.InitializeAsync()).ExitCode);
        var ct = TestContext.Current.CancellationToken;
        var dispatcher = factory.Services.GetRequiredService<EmailDispatcher>();

        Assert.Equal(1, await dispatcher.DispatchDueAsync(ct));
        Assert.Equal(("queued", 1), await StateAsync(factory));
        factory.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await dispatcher.DispatchDueAsync(ct));
        Assert.Equal(("queued", 2), await StateAsync(factory));
        factory.Time.Advance(TimeSpan.FromMinutes(4) - TimeSpan.FromSeconds(1));
        Assert.Equal(0, await dispatcher.DispatchDueAsync(ct));
        factory.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, await dispatcher.DispatchDueAsync(ct));
        Assert.Equal(("failed", 3), await StateAsync(factory));
        Assert.Empty(smtp.Messages);
    }

    [Fact]
    public async Task Post_handoff_disconnect_is_uncertain_and_never_automatically_retried()
    {
        await using var smtp = new SmtpCaptureServer(SmtpCaptureMode.DropBeforeAcknowledging);
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, smtp.Port);
        Assert.Equal(0, (await factory.InitializeAsync()).ExitCode);
        var ct = TestContext.Current.CancellationToken;
        var dispatcher = factory.Services.GetRequiredService<EmailDispatcher>();

        Assert.Equal(1, await dispatcher.DispatchDueAsync(ct));
        await AssertUncertainAsync(factory);
        factory.Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await dispatcher.DispatchDueAsync(ct));
        Assert.Single(smtp.Messages);
    }

    [Fact]
    public async Task Restart_does_not_resend_an_expired_in_flight_delivery()
    {
        await using var smtp = new SmtpCaptureServer();
        var ct = TestContext.Current.CancellationToken;
        PlatformDependencies dependencies;
        await using (var factory = await PlatformFactory.CreateAsync(postgres, objectStore, smtp.Port))
        {
            Assert.Equal(0, (await factory.InitializeAsync()).ExitCode);
            dependencies = factory.Dependencies;
            var now = factory.Time.GetUtcNow();
            var services = factory.Services;
            await services.GetRequiredService<PlatformDatabase>().WriteAsync(async session =>
            {
                var due = await new ClaimDueEmailsQuery(now).ExecuteAsync(session, ct);
                Assert.NotNull(due);
                await new MarkEmailSendingCommand(due.Value, now.AddMinutes(2)).ExecuteAsync(session, ct);
            }, ct);
            await services.GetRequiredService<ISmtpSender>().SendAsync(
                "first.admin@example.org", new RenderedEmail("Invitation", "<p>Invitation</p>", "Invitation"), ct);
            Assert.Equal(("sending", 1), await StateAsync(factory));
        }

        await using var restarted = new PlatformFactory(
            dependencies, new Dictionary<string, string?> { ["Herberger:Email:DispatcherEnabled"] = "true" });
        restarted.Time.Advance(TimeSpan.FromMinutes(2));
        using var client = restarted.CreateClient();
        await AnalysisDriver.WaitForAsync(async () => (await StateAsync(restarted)).Status == "failed");
        await AssertUncertainAsync(restarted);
        Assert.Single(smtp.Messages);
    }

    private static async Task<(string Status, int Attempts)> StateAsync(PlatformFactory factory)
    {
        await using var connection = await factory.Services.GetRequiredService<PlatformDatabase>().DataSource.OpenConnectionAsync();
        return await connection.QuerySingleAsync<(string, int)>("SELECT status, attempt_count FROM app.email_delivery");
    }

    private static async Task AssertUncertainAsync(PlatformFactory factory)
    {
        Assert.Equal(("failed", 1), await StateAsync(factory));
        await using var connection = await factory.Services.GetRequiredService<PlatformDatabase>().DataSource.OpenConnectionAsync();
        Assert.Equal("Delivery uncertain", await connection.QuerySingleAsync<string>("SELECT last_error FROM app.email_delivery"));
    }

    private static async Task<long> CountAsync(PlatformDatabase database, string sql)
    {
        await using var connection = await database.DataSource.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<long>(sql);
    }
}
