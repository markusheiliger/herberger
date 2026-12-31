using Herberger.Platform.Email.Templates;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Herberger.Platform.Email.Dispatch;

internal sealed class SmtpDeliveryUncertainException(Exception innerException) : IOException("Delivery uncertain", innerException);

/// <summary>Sends email through the configured external SMTP relay with MailKit.</summary>
public sealed class MailKitSmtpSender(IOptions<SmtpOptions> options) : ISmtpSender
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

        using var handoff = new DataHandoff();
        using var client = new SmtpClient(handoff) { Timeout = 30_000 };
        await client.ConnectAsync(
            smtp.Host,
            smtp.Port,
            smtp.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.None,
            cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(smtp.UserName))
        {
            await client.AuthenticateAsync(smtp.UserName, smtp.Password ?? string.Empty, cancellationToken).ConfigureAwait(false);
        }

        client.Capabilities.Disable(SmtpCapability.Chunking);
        client.Capabilities.Disable(SmtpCapability.BinaryMime);
        handoff.Observe = true;
        try
        {
            await client.SendAsync(new SendRequest(message), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (handoff.MessageHandedOver
            && ex is IOException or System.Net.Sockets.SocketException or SmtpProtocolException or TimeoutException)
        {
            throw new SmtpDeliveryUncertainException(ex);
        }
    }

    // Observe only the DATA terminator, without recording credentials, commands or message contents.
    private sealed class DataHandoff : IProtocolLogger
    {
        private ulong _tail;

        public bool Observe { get; set; }

        public bool MessageHandedOver { get; private set; }

        public IAuthenticationSecretDetector? AuthenticationSecretDetector { get; set; }

        public void LogClient(byte[] buffer, int offset, int count)
        {
            if (!Observe || MessageHandedOver)
            {
                return;
            }

            foreach (var value in buffer.AsSpan(offset, count))
            {
                _tail = ((_tail << 8) | value) & 0xffffffffffUL;
                if (_tail == 0x0d0a2e0d0aUL)
                {
                    MessageHandedOver = true;
                    break;
                }
            }
        }

        public void LogConnect(Uri uri) { }

        public void LogServer(byte[] buffer, int offset, int count) { }

        public void Dispose() { }
    }
}
