using Herberger.Platform.Domain.Common;

namespace Herberger.Platform.Domain.Teams;

/// <summary>A group within the club that members coach (data-model.md Team).</summary>
public sealed class Team
{
    public const int NameMaxLength = 120;

    public required Guid Id { get; init; }

    public required string Name { get; set; }

    public DateTimeOffset? ArchivedAt { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    public int Version { get; set; } = 1;

    public bool IsArchived => ArchivedAt is not null;

    public static Result<Team> Create(string name, TimeProvider time, Guid? creationId = null)
    {
        ArgumentNullException.ThrowIfNull(time);
        var error = ValidateName(name);
        return error is not null
            ? Result.Failure<Team>(error)
            : Result.Success<Team>(new Team { Id = creationId ?? Ids.New(time), Name = name.Trim(), CreatedAt = time.GetUtcNow() });
    }

    public Result Rename(string name)
    {
        if (IsArchived)
        {
            return Result.Failure(DomainError.Conflict("Archived teams can't be renamed. Create a new team if you need one."));
        }

        var error = ValidateName(name);
        if (error is not null)
        {
            return Result.Failure(error);
        }

        Name = name.Trim();
        return Result.Success();
    }

    public Result Archive(DateTimeOffset now)
    {
        if (IsArchived)
        {
            return Result.Failure(DomainError.Conflict("This team is already archived. Reload the list to see the current state."));
        }

        ArchivedAt = now;
        return Result.Success();
    }

    public static DomainError? ValidateName(string? name) => TextRules.RequireLength(name, 1, NameMaxLength, "The team name");
}
