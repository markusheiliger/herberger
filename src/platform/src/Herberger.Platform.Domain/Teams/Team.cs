using Herberger.Platform.Domain.Common;

namespace Herberger.Platform.Domain.Teams;

/// <summary>A group within the club that members coach (data-model.md Team).</summary>
public sealed class Team
{
    public const int NameMaxLength = 120;

    public required Guid Id { get; init; }

    public required string Name { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public static Result<Team> Create(string name, TimeProvider time, Guid? id = null)
    {
        ArgumentNullException.ThrowIfNull(time);
        var error = ValidateName(name);
        return error is not null
            ? Result.Failure<Team>(error)
            : Result.Success<Team>(new Team { Id = id ?? Ids.New(time), Name = name.Trim(), CreatedAt = time.GetUtcNow() });
    }

    public static DomainError? ValidateName(string? name) => TextRules.RequireLength(name, 1, NameMaxLength, "The team name");
}
