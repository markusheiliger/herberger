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
/// Sends queued email, with attempts at minutes 0, 1 and 5. If the relay may already have accepted the
/// message, only an administrator can retry it (research R17, FR-038a).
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
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(4)];

    private const int BatchSize = 20;
    private static readonly TimeSpan _sendLease = TimeSpan.FromMinutes(2);

    /// <summary>Sends every email that is due now. Returns the number of emails attempted.</summary>
    public async Task<int> DispatchDueAsync(CancellationToken cancellationToken)
    {
        await database.WriteAsync(
            session => new FailUncertainEmailsCommand(time.GetUtcNow()).ExecuteAsync(session, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        var attempted = 0;
        while (attempted < BatchSize)
        {
            var now = time.GetUtcNow();
            var email = await database.WriteAsync(async session =>
            {
                var id = await new ClaimDueEmailsQuery(now).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                return id is { } due
                    ? await new MarkEmailSendingCommand(due, now + _sendLease).ExecuteAsync(session, cancellationToken).ConfigureAwait(false)
                    : null;
            }, cancellationToken).ConfigureAwait(false);
            if (email is null)
            {
                break;
            }

            await SendOneAsync(email, cancellationToken).ConfigureAwait(false);
            attempted++;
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
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogDispatchFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private async Task SendOneAsync(EmailDeliveryRow email, CancellationToken cancellationToken)
    {
        try
        {
            var model = JsonSerializer.Deserialize<Dictionary<string, string?>>(email.Model) ?? [];
            model["clubName"] = options.Value.ClubName;
            model["publicBaseUrl"] = options.Value.PublicBaseUrl?.ToString().TrimEnd('/');
            var rendered = renderer.Render(EnumText.Parse<EmailTemplate>(email.Template), model);
            await sender.SendAsync(email.Recipient, rendered, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException
            or MailKit.Security.AuthenticationException or MailKit.Security.SslHandshakeException or MailKit.ProtocolException
            or MailKit.CommandException or TimeoutException)
        {
            var uncertain = ex is SmtpDeliveryUncertainException;
            var next = !uncertain && email.AttemptCount <= RetryDelays.Count
                ? time.GetUtcNow() + RetryDelays[email.AttemptCount - 1]
                : (DateTimeOffset?)null;
            LogSendFailed(logger, email.Id, email.AttemptCount, ex.GetType().Name);
            await database.WriteAsync(
                session => new MarkEmailAttemptFailedCommand(email.Id, email.SendingUntil,
                    uncertain ? FailUncertainEmailsCommand.Error : DescribeFailure(ex), next).ExecuteAsync(session, cancellationToken),
                cancellationToken).ConfigureAwait(false);
            return;
        }

        await database.WriteAsync(
            session => new MarkEmailSentCommand(email.Id, email.SendingUntil, time.GetUtcNow(), EmailOutbox.SecretModelKeys)
                .ExecuteAsync(session, cancellationToken),
            cancellationToken).ConfigureAwait(false);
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
}
