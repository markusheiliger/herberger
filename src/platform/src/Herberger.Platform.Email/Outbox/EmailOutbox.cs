using System.Text.Json;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Persistence.Email;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Email.Outbox;

/// <summary>
/// Queues email in the caller's transaction: a rolled-back change sends nothing, and the action never waits
/// for the relay (research R11).
/// </summary>
public sealed class EmailOutbox(TimeProvider time)
{
    /// <summary>Model keys holding single-use secrets; they are removed once the email is sent.</summary>
    public static readonly IReadOnlyCollection<string> SecretModelKeys = ["token"];

    public Task EnqueueAdministratorEmailsAsync(
        DbSession session, EmailTemplate template, IReadOnlyDictionary<string, string?> model, CancellationToken cancellationToken) =>
        new EnqueueAdministratorEmailsCommand(EnumText.ToText(template), JsonSerializer.Serialize(model), time.GetUtcNow())
            .ExecuteAsync(session, cancellationToken);

    public Task EnqueueAsync(
        DbSession session,
        EmailTemplate template,
        string recipient,
        IReadOnlyDictionary<string, string?> model,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrEmpty(recipient);
        return new EnqueueEmailCommand(
            Ids.New(time),
            EnumText.ToText(template),
            recipient,
            JsonSerializer.Serialize(model),
            time.GetUtcNow()).ExecuteAsync(session, cancellationToken);
    }
}
