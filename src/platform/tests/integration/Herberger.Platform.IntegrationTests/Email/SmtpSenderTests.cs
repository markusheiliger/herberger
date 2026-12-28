using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Email;
using Herberger.Platform.Email.Dispatch;
using Herberger.Platform.Email.Templates;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.IntegrationTests.Email;

public sealed class SmtpSenderTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public async Task Blank_username_delivers_without_a_password(string? username)
    {
        await using var relay = new SmtpCaptureServer();
        var sender = new MailKitSmtpSender(Options.Create(new SmtpOptions
        {
            Host = "127.0.0.1",
            Port = relay.Port,
            From = "platform@example.org",
            UserName = username,
            UseStartTls = false,
        }));

        await sender.SendAsync(
            "coach@example.org", new RenderedEmail("Test delivery", "<p>Message</p>", "Message"),
            TestContext.Current.CancellationToken);

        var message = Assert.Single(relay.Messages);
        Assert.Equal("coach@example.org", Assert.Single(message.To.Mailboxes).Address);
        Assert.Equal("Test delivery", message.Subject);
    }
}
