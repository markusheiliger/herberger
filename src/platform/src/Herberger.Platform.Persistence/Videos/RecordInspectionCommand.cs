using Dapper;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Media;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Videos;

/// <summary>
/// Records the outcome of inspection on a <c>pending</c> video (FR-024, FR-025). Returns false when the video was
/// already inspected or deleted, so a repeated workflow step changes nothing.
/// </summary>
public sealed record RecordInspectionCommand(Guid Id, InspectionState State, string? RejectionReason, string? PlaybackKey, MediaProperties? Properties)
{
    public async Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<RecordInspectionCommand>(),
            new
            {
                Id,
                State = EnumText.ToText(State),
                RejectionReason,
                PlaybackKey,
                Properties?.Container,
                Properties?.VideoCodec,
                Properties?.AudioCodec,
                Properties?.DurationMs,
                Properties?.Width,
                Properties?.Height,
                Properties?.FrameRate,
                Properties?.SizeBytes,
            },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows == 1;
    }
}
