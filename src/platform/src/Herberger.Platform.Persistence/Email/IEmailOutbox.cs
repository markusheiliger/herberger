using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Email;

/// <summary>Queues a notification in the caller's database transaction.</summary>
public interface IEmailOutbox
{
    Task EnqueueAsync(
        DbSession session,
        EmailTemplate template,
        string recipient,
        IReadOnlyDictionary<string, string?> model,
        CancellationToken cancellationToken);
}
