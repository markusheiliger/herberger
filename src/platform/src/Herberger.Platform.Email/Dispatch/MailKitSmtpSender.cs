using Herberger.Platform.Email.Templates;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Herberger.Platform.Email.Dispatch;

/// <summary>Sends email through the configured external SMTP relay with MailKit.</summary>
public sealed partial class MailKitSmtpSender(IOptions<SmtpOptions> options, ILogger<MailKitSmtpSender> logger) : ISmtpSender
{
    public async Task SendAsync(string recipient, RenderedEmail email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(email);
        var smtp = options.Value;
        ArgumentException.ThrowIfNullOrEmpty(smtp.Host);
        ArgumentException.ThrowIfNullOrEmpty(smtp.From);
        using var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(smtp.From));
        message.To.Add(MailboxAddress.Parse(recipient));
        message.Subject = email.Subject;
        message.Body = new BodyBuilder { HtmlBody = email.HtmlBody, TextBody = email.TextBody }.ToMessageBody();

        using var client = new RelayClient { Timeout = 30_000 };
        await client.ConnectAsync(
            smtp.Host,
            smtp.Port,
            smtp.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.None,
            cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(smtp.UserName))
        {
            await client.AuthenticateAsync(smtp.UserName, smtp.Password ?? string.Empty, cancellationToken).ConfigureAwait(false);
        }

        await client.SendAsync(new SendRequest(message), cancellationToken).ConfigureAwait(false);
        using var quitDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var response = await client.QuitAsync(quitDeadline.Token).ConfigureAwait(false);
            if (response.StatusCode != SmtpStatusCode.ServiceClosingTransmissionChannel)
            {
                LogQuitRejected(logger, (int)response.StatusCode);
            }
        }
        catch (Exception ex) when (ex is IOException or SmtpProtocolException or SmtpCommandException or OperationCanceledException or System.Net.Sockets.SocketException or ServiceNotConnectedException)
        {
            LogQuitFailed(logger, ex.GetType().Name);
        }
    }

    // MailKit's graceful DisconnectAsync suppresses QUIT failures. Send QUIT explicitly and let disposal close the socket.
    private sealed class RelayClient : SmtpClient
    {
        public Task<SmtpResponse> QuitAsync(CancellationToken cancellationToken) => SendCommandAsync("QUIT", cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The mail relay accepted the message but rejected QUIT ({StatusCode})")]
    private static partial void LogQuitRejected(ILogger logger, int statusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The mail relay accepted the message but SMTP disconnect failed ({ErrorType})")]
    private static partial void LogQuitFailed(ILogger logger, string errorType);
}
