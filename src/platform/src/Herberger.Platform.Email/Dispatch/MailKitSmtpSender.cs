using Herberger.Platform.Email.Templates;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Herberger.Platform.Email.Dispatch;

/// <summary>Sends email through the configured external SMTP relay with MailKit.</summary>
public sealed class MailKitSmtpSender(IOptions<SmtpOptions> options) : ISmtpSender
{
    public async Task<string?> SendAsync(string recipient, RenderedEmail email, CancellationToken cancellationToken)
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
        if (!string.IsNullOrWhiteSpace(smtp.UserName))
        {
            await client.AuthenticateAsync(smtp.UserName, smtp.Password ?? string.Empty, cancellationToken).ConfigureAwait(false);
        }

        await client.SendAsync(new SendRequest(message), cancellationToken).ConfigureAwait(false);
        using var quitDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        quitDeadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            return await client.QuitAsync(quitDeadline.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SmtpProtocolException or SmtpCommandException or IOException
            or System.Net.Sockets.SocketException or ServiceNotConnectedException or OperationCanceledException)
        {
            return ex.GetType().Name;
        }
    }

    private sealed class RelayClient : SmtpClient
    {
        public async Task<string?> QuitAsync(CancellationToken cancellationToken)
        {
            // MailKit's graceful DisconnectAsync suppresses QUIT failures. Observe the response
            // directly, then let disposal close the connection without sending another QUIT.
            var response = await SendCommandAsync("QUIT", cancellationToken).ConfigureAwait(false);
            return (int)response.StatusCode == 221 ? null : $"SMTP status {(int)response.StatusCode}";
        }
    }
}
