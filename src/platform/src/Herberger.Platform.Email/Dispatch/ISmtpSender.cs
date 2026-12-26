using Herberger.Platform.Email.Templates;

namespace Herberger.Platform.Email.Dispatch;

/// <summary>Sends one rendered email through the operator's relay.</summary>
public interface ISmtpSender
{
    /// <summary>Returns a diagnostic for teardown failures after relay acceptance; throws if sending fails.</summary>
    Task<string?> SendAsync(string recipient, RenderedEmail email, CancellationToken cancellationToken);
}
