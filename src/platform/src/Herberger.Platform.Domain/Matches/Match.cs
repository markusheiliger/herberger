using Herberger.Platform.Domain.Common;

namespace Herberger.Platform.Domain.Matches;

/// <summary>A fixture belonging to a team (data-model.md Match). Notes are plain text and never rendered as HTML.</summary>
public sealed class Match
{
    public const int TitleMaxLength = 200;
    public const int NotesMaxLength = 10_000;

    public required Guid Id { get; init; }

    public required Guid TeamId { get; init; }

    public required string Title { get; set; }

    public DateTimeOffset? KickoffAt { get; set; }

    public string? Notes { get; set; }

    public DateTimeOffset? ArchivedAt { get; set; }

    public required Guid CreatedBy { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public int Version { get; set; } = 1;

    public bool IsArchived => ArchivedAt is not null;

    public static Result<Match> Create(Guid teamId, string? title, DateTimeOffset? kickoffAt, string? notes, Guid createdBy, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        var error = ValidateTitle(title) ?? ValidateNotes(notes);
        return error is not null
            ? Result.Failure<Match>(error)
            : Result.Success(new Match
            {
                Id = Ids.New(time),
                TeamId = teamId,
                Title = title!.Trim(),
                KickoffAt = kickoffAt,
                Notes = NormalizeNotes(notes),
                CreatedBy = createdBy,
                CreatedAt = time.GetUtcNow(),
            });
    }

    public Result Archive(DateTimeOffset now)
    {
        if (IsArchived)
        {
            return Result.Failure(DomainError.Conflict("This match is already archived. Reload the list to see the current state."));
        }

        ArchivedAt = now;
        return Result.Success();
    }

    public static DomainError? ValidateTitle(string? title) => TextRules.RequireLength(title, 1, TitleMaxLength, "The match title");

    public static DomainError? ValidateNotes(string? notes) =>
        notes is { Length: > NotesMaxLength }
            ? DomainError.Validation($"The notes must be at most {NotesMaxLength:N0} characters long. Shorten them and try again.")
            : null;

    /// <summary>Blank notes are stored as none.</summary>
    public static string? NormalizeNotes(string? notes) => string.IsNullOrWhiteSpace(notes) ? null : notes;
}
