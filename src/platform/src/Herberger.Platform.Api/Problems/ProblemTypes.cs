namespace Herberger.Platform.Api.Problems;

/// <summary>A problem type from contracts/http-conventions.md.</summary>
public sealed record ProblemType(string Slug, int Status, string Title)
{
    public const string BaseUri = "https://herberger.app/problems/";

    public string Type => BaseUri + Slug;
}

/// <summary>The problem types every Platform interface uses (contracts/http-conventions.md § Errors).</summary>
public static class ProblemTypes
{
    public static readonly ProblemType ValidationFailed = new("validation-failed", 400, "The request is not valid.");
    public static readonly ProblemType UnsupportedVersion = new("unsupported-version", 400, "This API version is not supported.");
    public static readonly ProblemType Unauthenticated = new("unauthenticated", 401, "You need to sign in.");
    public static readonly ProblemType Forbidden = new("forbidden", 403, "You don't have access to this.");
    public static readonly ProblemType NotFound = new("not-found", 404, "Not found.");
    public static readonly ProblemType Conflict = new("conflict", 409, "This change conflicts with the current state.");
    public static readonly ProblemType LastAdministrator = new("last-administrator", 409, "The club needs at least one administrator.");
    public static readonly ProblemType PreconditionFailed = new("precondition-failed", 412, "The media no longer matches the requested version.");
    public static readonly ProblemType TooLarge = new("too-large", 413, "This is larger than the configured limits.");
    public static readonly ProblemType UnsupportedMediaType = new("unsupported-media-type", 415, "This operation requires JSON.");
    public static readonly ProblemType RangeNotSatisfiable = new("range-not-satisfiable", 416, "The requested media range isn't available.");
    public static readonly ProblemType PreconditionRequired = new("precondition-required", 428, "This update needs the current version.");
    public static readonly ProblemType NotReady = new("not-ready", 503, "The Platform isn't ready yet.");
    public static readonly ProblemType DependencyUnavailable = new("dependency-unavailable", 503, "A required service is unavailable.");
    public static readonly ProblemType Unexpected = new("unexpected", 500, "Something went wrong.");

    public static IReadOnlyList<ProblemType> All { get; } =
    [
        ValidationFailed, UnsupportedVersion, Unauthenticated, Forbidden, NotFound, Conflict, LastAdministrator,
        PreconditionFailed, TooLarge, UnsupportedMediaType, RangeNotSatisfiable, PreconditionRequired,
        NotReady, DependencyUnavailable, Unexpected,
    ];

    public static ProblemType ForSlug(string slug) =>
        All.FirstOrDefault(t => t.Slug == slug) ?? throw new ArgumentOutOfRangeException(nameof(slug), slug, "Unknown problem type.");
}
