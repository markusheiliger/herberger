using Herberger.Platform.Email.Templates;

namespace Herberger.Platform.Email.Dispatch;

/// <summary>Sends one rendered email through the operator's relay.</summary>
public interface ISmtpSender
{
    Task SendAsync(string recipient, RenderedEmail email, CancellationToken cancellationToken);
}
