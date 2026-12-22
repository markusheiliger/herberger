namespace Herberger.Platform.Domain.Common;

/// <summary>
/// A rule violation with a stable code that maps to a problem type (contracts/http-conventions.md) and a
/// user-safe message that says what happened and what to do next.
/// </summary>
public sealed record DomainError(string Code, string Message)
{
    public static DomainError Validation(string message) => new(ErrorCodes.ValidationFailed, message);

    public static DomainError Conflict(string message) => new(ErrorCodes.Conflict, message);

    public static DomainError LastAdministrator() => new(
        ErrorCodes.LastAdministrator,
        "This change would leave the club without an active administrator. Give another member administrator access first.");
}

public static class ErrorCodes
{
    public const string ValidationFailed = "validation-failed";
    public const string Conflict = "conflict";
    public const string LastAdministrator = "last-administrator";
}
