using Herberger.Platform.Domain.Common;

namespace Herberger.Platform.Domain.Media;

/// <summary>
/// Uploaded match footage (data-model.md Video). The only transitions are <c>pending → accepted</c> and
/// <c>pending → rejected</c>; a rejected video always has a user-safe reason, and only an accepted video can be
/// analysed (FR-025).
/// </summary>
public sealed class Video
{
    public required Guid Id { get; init; }

    public required Guid MatchId { get; init; }

    public required Guid UploadedBy { get; init; }

    public required string OriginalFileName { get; init; }

    public required string SourceKey { get; init; }

    public string? PlaybackKey { get; private set; }

    public InspectionState InspectionState { get; private set; } = InspectionState.Pending;

    public string? RejectionReason { get; private set; }

    public MediaProperties? Properties { get; private set; }

    public long SizeBytes { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? DeletedAt { get; private set; }

    public bool MayBeAnalysed => InspectionState == InspectionState.Accepted && DeletedAt is null;

    public Result Accept(string playbackKey, MediaProperties properties)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playbackKey);
        ArgumentNullException.ThrowIfNull(properties);
        if (InspectionState != InspectionState.Pending)
        {
            return Result.Failure(DomainError.Conflict("This video was already inspected."));
        }

        InspectionState = InspectionState.Accepted;
        PlaybackKey = playbackKey;
        Properties = properties;
        return Result.Success();
    }

    public Result Reject(string reason, MediaProperties? properties)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return Result.Failure(DomainError.Validation("A rejected video needs a reason."));
        }

        if (InspectionState != InspectionState.Pending)
        {
            return Result.Failure(DomainError.Conflict("This video was already inspected."));
        }

        InspectionState = InspectionState.Rejected;
        RejectionReason = reason;
        Properties = properties;
        return Result.Success();
    }

    public Result Delete(DateTimeOffset now)
    {
        if (DeletedAt is not null)
        {
            return Result.Failure(DomainError.Conflict("This video is already deleted. Reload the list to see the current state."));
        }

        DeletedAt = now;
        return Result.Success();
    }
}
