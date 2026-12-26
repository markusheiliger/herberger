using System.Text.Json;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.Email.Outbox;
using Herberger.Platform.Email.Templates;
using Herberger.Platform.Persistence.Email;
using Herberger.Platform.Persistence.Hosting;
using Herberger.Platform.Persistence.Sql;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.Email.Dispatch;

/// <summary>
/// Sends queued email. A failed send is retried automatically after 1, 5 and 15 minutes; after that the email
/// is <c>failed</c> and shown to administrators, who can retry it. No email is sent about a failed delivery
/// (research R11, FR-038a).
/// </summary>
public sealed partial class EmailDispatcher(
    PlatformDatabase database,
    PlatformReadiness readiness,
    TemplateRenderer renderer,
    ISmtpSender sender,
    IOptions<EmailOptions> options,
    TimeProvider time,
    ILogger<EmailDispatcher> logger) : BackgroundService
{
    /// <summary>Delays before each automatic retry; the email fails after the last one.</summary>
    public static readonly IReadOnlyList<TimeSpan> RetryDelays =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    private const int BatchSize = 20;
    private static readonly TimeSpan _sendLease = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan _sendBudget = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan _recordBudget = TimeSpan.FromSeconds(30);

    /// <summary>Sends a bounded batch of due emails. Returns the number of emails attempted.</summary>
    public async Task<int> DispatchDueAsync(CancellationToken cancellationToken)
    {
        var attempted = 0;
        for (; attempted < BatchSize; attempted++)
        {
            var email = await database.WriteAsync(
                session => new ClaimDueEmailsQuery(time.GetUtcNow(), _sendLease).ExecuteAsync(session, cancellationToken),
                cancellationToken).ConfigureAwait(false);
            if (email is null)
            {
                break;
            }

            await SendOneAsync(email, cancellationToken).ConfigureAwait(false);
        }

        return attempted;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.DispatcherEnabled)
        {
            return;
        }

        // Queued email is stored, so after a restart the first pass sends whatever became due meanwhile.
        await readiness.WhenReadyAsync(stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(options.Value.PollInterval, time);
        do
        {
            try
            {
                while (await DispatchDueAsync(stoppingToken).ConfigureAwait(false) == BatchSize)
                {
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                LogDispatchFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private async Task SendOneAsync(EmailDeliveryRow email, CancellationToken cancellationToken)
    {
        var leaseUntil = email.NextAttemptAt ?? throw new InvalidOperationException("The claimed email has no lease.");
        var remaining = leaseUntil - time.GetUtcNow() - _recordBudget;
        if (remaining <= TimeSpan.Zero)
        {
            LogLeaseLost(logger, email.Id);
            return;
        }

        using var sendDeadline = new CancellationTokenSource(remaining < _sendBudget ? remaining : _sendBudget, time);
        using var send = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sendDeadline.Token);
        string? failure = null;
        try
        {
            var model = JsonSerializer.Deserialize<Dictionary<string, string?>>(email.Model) ?? [];
            model["clubName"] = options.Value.ClubName;
            model["publicBaseUrl"] = options.Value.PublicBaseUrl?.ToString().TrimEnd('/');
            var template = EnumText.Parse<EmailTemplate>(email.Template);
            if (template == EmailTemplate.JobFailed)
            {
                model["failureReason"] = JobAttempt.PublicFailureReason(model.GetValueOrDefault("failureReason")) ?? JobAttempt.DefaultFailureReason;
            }

            var rendered = renderer.Render(template, model);
            send.Token.ThrowIfCancellationRequested();
            var teardownError = await sender.SendAsync(email.Recipient, rendered, send.Token).ConfigureAwait(false);
            if (teardownError is not null)
            {
                LogTeardownFailed(logger, email.Id, teardownError);
            }
        }
        catch (OperationCanceledException) when (sendDeadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            failure = "The mail relay did not respond before the send deadline.";
            LogSendFailed(logger, email.Id, email.AttemptCount + 1, nameof(TimeoutException));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failure = DescribeFailure(ex);
            LogSendFailed(logger, email.Id, email.AttemptCount + 1, ex.GetType().Name);
        }

        // Record relay acceptance even if shutdown cancelled QUIT, but never write past our lease.
        var now = time.GetUtcNow();
        remaining = leaseUntil - now;
        if (remaining <= TimeSpan.Zero)
        {
            LogLeaseLost(logger, email.Id);
            return;
        }

        var next = email.AttemptCount < RetryDelays.Count ? now + RetryDelays[email.AttemptCount] : (DateTimeOffset?)null;
        using var recordDeadline = new CancellationTokenSource(remaining < _recordBudget ? remaining : _recordBudget, time);
        var recorded = await database.WriteAsync(
            session => failure is null
                ? new MarkEmailSentCommand(email.Id, leaseUntil, now, EmailOutbox.SecretModelKeys).ExecuteAsync(session, recordDeadline.Token)
                : new MarkEmailAttemptFailedCommand(email.Id, leaseUntil, now, failure, next).ExecuteAsync(session, recordDeadline.Token),
            recordDeadline.Token).ConfigureAwait(false);
        if (!recorded)
        {
            LogLeaseLost(logger, email.Id);
        }
    }

    /// <summary>A short description for administrators; it never contains credentials.</summary>
    private static string DescribeFailure(Exception ex) => ex switch
    {
        System.Net.Sockets.SocketException => "The mail relay could not be reached.",
        MailKit.Security.AuthenticationException => "The mail relay rejected the configured credentials.",
        MailKit.Net.Smtp.SmtpCommandException smtp => $"The mail relay rejected the message ({(int)smtp.StatusCode}).",
        MailKit.Net.Smtp.SmtpProtocolException => "The mail relay closed the connection unexpectedly.",
        _ => "The email could not be sent.",
    };

    [LoggerMessage(Level = LogLevel.Error, Message = "Email dispatch cycle failed")]
    private static partial void LogDispatchFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Email {EmailId} attempt {Attempt} failed with {ErrorType}")]
    private static partial void LogSendFailed(ILogger logger, Guid emailId, int attempt, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Email {EmailId} no longer has a valid send lease")]
    private static partial void LogLeaseLost(ILogger logger, Guid emailId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Email {EmailId} was accepted by the relay, but the SMTP teardown failed: {Diagnostic}")]
    private static partial void LogTeardownFailed(ILogger logger, Guid emailId, string diagnostic);
}
