using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Dapper;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Email;
using Herberger.Platform.Email.Dispatch;
using Herberger.Platform.Email.Outbox;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Sql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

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
    public async Task A_relay_disconnect_after_acceptance_does_not_resend_the_message()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var ct = TestContext.Current.CancellationToken;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var relay = AcceptAndDropOnQuitAsync(listener, deadline.Token);
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, ((IPEndPoint)listener.LocalEndpoint).Port);
        var services = factory.Services;
        var database = services.GetRequiredService<PlatformDatabase>();
        var dispatcher = services.GetRequiredService<EmailDispatcher>();
        var logs = new DisconnectLogProvider();
        services.GetRequiredService<ILoggerFactory>().AddProvider(logs);
        await database.WriteAsync(
            s => services.GetRequiredService<EmailOutbox>().EnqueueAsync(s, EmailTemplate.Invitation, "alex@example.org", _invitationModel, ct),
            ct);

        Assert.Equal(1, await dispatcher.DispatchDueAsync(ct));
        await relay;
        Assert.Single(logs.Warnings, m => m.Contains("SMTP disconnect failed", StringComparison.Ordinal));
        Assert.Equal(1, await CountAsync(database, "SELECT count(*) FROM app.email_delivery WHERE status = 'sent' AND attempt_count = 1"));
        factory.Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await dispatcher.DispatchDueAsync(ct));
    }

    private static async Task AcceptAndDropOnQuitAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        using var connection = await listener.AcceptTcpClientAsync(cancellationToken);
        await using var stream = connection.GetStream();
        using var reader = new StreamReader(stream, leaveOpen: true);
        await using var writer = new StreamWriter(stream, leaveOpen: true) { AutoFlush = true, NewLine = "\r\n" };
        await writer.WriteLineAsync("220 localhost SMTP ready");
        Assert.StartsWith("EHLO ", await reader.ReadLineAsync(cancellationToken));
        await writer.WriteLineAsync("250 localhost");
        Assert.StartsWith("MAIL FROM:", await reader.ReadLineAsync(cancellationToken));
        await writer.WriteLineAsync("250 OK");
        Assert.StartsWith("RCPT TO:", await reader.ReadLineAsync(cancellationToken));
        await writer.WriteLineAsync("250 OK");
        Assert.Equal("DATA", await reader.ReadLineAsync(cancellationToken));
        await writer.WriteLineAsync("354 Send message");
        string? line;
        do
        {
            line = await reader.ReadLineAsync(cancellationToken);
            Assert.NotNull(line);
        }
        while (line != ".");

        await writer.WriteLineAsync("250 Accepted");
        Assert.Equal("QUIT", await reader.ReadLineAsync(cancellationToken));
    }

    [Fact]
    public async Task Unreachable_relay_retries_after_1_5_and_15_minutes_then_fails()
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
        foreach (var delay in EmailDispatcher.RetryDelays)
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
        Assert.Equal(1 + EmailDispatcher.RetryDelays.Count, row.AttemptCount);
        Assert.Equal("The mail relay could not be reached.", row.LastError);

        factory.Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await dispatcher.DispatchDueAsync(ct));
    }

    private static async Task<long> CountAsync(PlatformDatabase database, string sql)
    {
        await using var connection = await database.DataSource.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<long>(sql);
    }

    private sealed class DisconnectLogProvider : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Warnings { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                Warnings.Enqueue(formatter(state, exception));
            }
        }

        public void Dispose()
        {
        }
    }
}
