using Herberger.Platform.Email.Templates;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Herberger.Platform.Email.Dispatch;

/// <summary>Sends email through the configured external SMTP relay with MailKit.</summary>
public sealed class MailKitSmtpSender(IOptions<SmtpOptions> options, TimeProvider time) : ISmtpSender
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

        using var client = new SmtpClient { Timeout = 30_000 };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90), time);
        using var send = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            await client.ConnectAsync(smtp.Host, smtp.Port,
                smtp.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.None, send.Token).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(smtp.UserName))
            {
                await client.AuthenticateAsync(smtp.UserName, smtp.Password ?? string.Empty, send.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Timed out connecting to the mail relay.", ex);
        }

        try
        {
            await client.SendAsync(new SendRequest(message), send.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested
            && ex is SmtpProtocolException or IOException or TimeoutException or System.Net.Sockets.SocketException or OperationCanceledException)
        {
            // Without the final response the relay may already have accepted the message.
            throw new UncertainDeliveryException(ex);
        }
    }
}

internal sealed class UncertainDeliveryException(Exception innerException)
    : Exception("The relay did not confirm delivery.", innerException);
