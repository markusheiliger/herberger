using System.Text.Json;
using Herberger.Platform.Domain.Common;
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

    /// <summary>Sends every email that is due now. Returns the number of emails attempted.</summary>
    public async Task<int> DispatchDueAsync(CancellationToken cancellationToken)
    {
        var due = await database.WriteAsync(
            session => new ClaimDueEmailsQuery(time.GetUtcNow(), BatchSize, _sendLease).ExecuteAsync(session, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        foreach (var email in due)
        {
            await SendOneAsync(email, cancellationToken).ConfigureAwait(false);
        }

        return due.Count;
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
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogDispatchFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private async Task SendOneAsync(EmailDeliveryRow email, CancellationToken cancellationToken)
    {
        string? teardownError;
        try
        {
            var model = JsonSerializer.Deserialize<Dictionary<string, string?>>(email.Model) ?? [];
            model["clubName"] = options.Value.ClubName;
            model["publicBaseUrl"] = options.Value.PublicBaseUrl?.ToString().TrimEnd('/');
            var rendered = renderer.Render(EnumText.Parse<EmailTemplate>(email.Template), model);
            teardownError = await sender.SendAsync(email.Recipient, rendered, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var next = email.AttemptCount < RetryDelays.Count ? time.GetUtcNow() + RetryDelays[email.AttemptCount] : (DateTimeOffset?)null;
            LogSendFailed(logger, email.Id, email.AttemptCount + 1, ex.GetType().Name);
            await database.WriteAsync(
                session => new MarkEmailAttemptFailedCommand(email.Id, DescribeFailure(ex), next).ExecuteAsync(session, cancellationToken),
                cancellationToken).ConfigureAwait(false);
            return;
        }

        if (teardownError is not null)
        {
            LogTeardownFailed(logger, email.Id, teardownError);
        }

        // The relay accepted the message. Finish recording it even if shutdown cancelled QUIT.
        using var recordDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await database.WriteAsync(
            session => new MarkEmailSentCommand(email.Id, time.GetUtcNow(), EmailOutbox.SecretModelKeys).ExecuteAsync(session, recordDeadline.Token),
            recordDeadline.Token).ConfigureAwait(false);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Email {EmailId} was accepted by the relay, but the SMTP teardown failed: {Diagnostic}")]
    private static partial void LogTeardownFailed(ILogger logger, Guid emailId, string diagnostic);
}
