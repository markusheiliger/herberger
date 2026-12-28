using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Dapper;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Email;
using Herberger.Platform.Email.Dispatch;
using Herberger.Platform.Email.Outbox;
using Herberger.Platform.IntegrationTests.Infrastructure;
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
    public async Task Refusing_relay_fails_after_three_attempts_at_zero_one_and_five_minutes()
    {
        await using var smtp = new SmtpCaptureServer(SmtpCaptureServer.Delivery.Refuse);
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, smtp.Port);
        var services = factory.Services;
        var ct = TestContext.Current.CancellationToken;
        var database = services.GetRequiredService<PlatformDatabase>();
        var dispatcher = services.GetRequiredService<EmailDispatcher>();

        Assert.Equal(0, (await factory.InitializeAsync()).ExitCode);

        Assert.Equal(1, await dispatcher.DispatchDueAsync(ct));
        foreach (var delay in new[] { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(4) })
        {
            factory.Time.Advance(delay - TimeSpan.FromSeconds(1));
            Assert.Equal(0, await dispatcher.DispatchDueAsync(ct));
            factory.Time.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(1, await dispatcher.DispatchDueAsync(ct));
        }

        var row = await GetDeliveryAsync(database, ct);
        Assert.Equal("failed", row.Status);
        Assert.Equal(3, row.AttemptCount);
        Assert.Contains("rejected", row.LastError, StringComparison.Ordinal);
        Assert.Empty(smtp.Messages);

        factory.Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await dispatcher.DispatchDueAsync(ct));
    }

    [Fact]
    public async Task Relay_disconnect_after_receiving_message_is_uncertain_and_never_resent()
    {
        await using var smtp = new SmtpCaptureServer(SmtpCaptureServer.Delivery.DropAfterData);
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, smtp.Port);
        var ct = TestContext.Current.CancellationToken;
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        var dispatcher = factory.Services.GetRequiredService<EmailDispatcher>();
        Assert.Equal(0, (await factory.InitializeAsync()).ExitCode);

        Assert.Equal(1, await dispatcher.DispatchDueAsync(ct));
        Assert.Equal(("failed", 1, "Delivery uncertain"), await GetDeliveryAsync(database, ct));
        factory.Time.Advance(TimeSpan.FromMinutes(20));
        Assert.Equal(0, await dispatcher.DispatchDueAsync(ct));
        Assert.Single(smtp.Messages);
    }

    [Fact]
    public async Task Expired_sending_lease_after_restart_is_uncertain_and_never_resent()
    {
        await using var smtp = new SmtpCaptureServer(SmtpCaptureServer.Delivery.HoldAfterData);
        var ct = TestContext.Current.CancellationToken;
        PlatformDependencies dependencies;
        await using (var first = await PlatformFactory.CreateAsync(postgres, objectStore, smtp.Port))
        {
            dependencies = first.Dependencies;
            Assert.Equal(0, (await first.InitializeAsync()).ExitCode);
            using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var dispatch = first.Services.GetRequiredService<EmailDispatcher>().DispatchDueAsync(stopping.Token);
            await smtp.WaitForMessageAsync(ct).WaitAsync(TimeSpan.FromSeconds(30), ct);
            Assert.Equal("sending", (await GetDeliveryAsync(first.Services.GetRequiredService<PlatformDatabase>(), ct)).Status);
            await stopping.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dispatch);
        }

        var bootstrap = Directory.CreateTempSubdirectory("herberger-email-restart-");
        try
        {
            await using var restarted = new PlatformFactory(dependencies, new Dictionary<string, string?>
            {
                ["Herberger:Bootstrap:Directory"] = bootstrap.FullName,
                ["Herberger:Bootstrap:StartupId"] = "restart",
                ["Herberger:Email:DispatcherEnabled"] = "true",
            });
            restarted.Time.Advance(TimeSpan.FromMinutes(20));
            using var client = restarted.CreateClient();
            using var notReady = await client.GetAsync("/health/ready", ct);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, notReady.StatusCode);
            var database = restarted.Services.GetRequiredService<PlatformDatabase>();
            Assert.Equal("sending", (await GetDeliveryAsync(database, ct)).Status);

            await File.WriteAllTextAsync(Path.Combine(bootstrap.FullName, "result.json"), JsonSerializer.Serialize(new
            {
                startup_id = "restart",
                state = "succeeded",
                written_at = restarted.Time.GetUtcNow(),
            }), ct);

            var timer = Stopwatch.StartNew();
            var delivery = await GetDeliveryAsync(database, ct);
            while (delivery.Status == "sending" && timer.Elapsed < TimeSpan.FromSeconds(15))
            {
                await Task.Delay(100, ct);
                delivery = await GetDeliveryAsync(database, ct);
            }

            Assert.Equal(("failed", 1, "Delivery uncertain"), delivery);
            Assert.Single(smtp.Messages);
        }
        finally
        {
            bootstrap.Delete(recursive: true);
        }
    }

    private static async Task<(string Status, int AttemptCount, string LastError)> GetDeliveryAsync(
        PlatformDatabase database, CancellationToken cancellationToken)
    {
        await using var connection = await database.DataSource.OpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleAsync<(string Status, int AttemptCount, string LastError)>(
            "SELECT status, attempt_count, last_error FROM app.email_delivery");
    }

    private static async Task<long> CountAsync(PlatformDatabase database, string sql)
    {
        await using var connection = await database.DataSource.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<long>(sql);
    }
}
