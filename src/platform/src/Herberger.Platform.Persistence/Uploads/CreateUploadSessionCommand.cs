using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Stores a new open upload session.</summary>
public sealed record CreateUploadSessionCommand(UploadSessionRow Session)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<CreateUploadSessionCommand>(),
            new { Session.Id, Session.Purpose, Session.OwnerMemberId, Session.OwnerJobAttemptId, Session.MatchId, Session.FileName, Session.ContentType, Session.TargetKey, Session.S3UploadId, Session.DeclaredSize, Session.PartSize, Session.PartCount, Session.CreatedAt },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
