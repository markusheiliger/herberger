namespace Herberger.Platform.Api.Problems;

/// <summary>A problem type from contracts/http-conventions.md.</summary>
public sealed record ProblemType(string Slug, int Status, string Title, string Detail)
{
    public const string BaseUri = "https://herberger.app/problems/";

    public string Type => BaseUri + Slug;
}

/// <summary>The problem types every Platform interface uses (contracts/http-conventions.md § Errors).</summary>
public static class ProblemTypes
{
    public static readonly ProblemType ValidationFailed = new("validation-failed", 400, "The request is not valid.", "The request is invalid. Check the request fields and try again.");
    public static readonly ProblemType UnsupportedVersion = new("unsupported-version", 400, "This API version is not supported.", "This API version is unavailable. Update the application to use a supported version.");
    public static readonly ProblemType Unauthenticated = new("unauthenticated", 401, "You need to sign in.", "The request needs valid credentials. Sign in again to continue.");
    public static readonly ProblemType Forbidden = new("forbidden", 403, "You don't have access to this.", "Your account cannot perform this action. Ask a club administrator for access.");
    public static readonly ProblemType NotFound = new("not-found", 404, "Not found.", "Nothing is available at this address. Check the address and try again.");
    public static readonly ProblemType Conflict = new("conflict", 409, "This change conflicts with the current state.", "The requested change conflicts with the current state. Refresh before trying again.");
    public static readonly ProblemType LastAdministrator = new("last-administrator", 409, "The club needs at least one administrator.", "The change would remove the last active administrator. Give another member administrator access first.");
    public static readonly ProblemType PreconditionFailed = new("precondition-failed", 412, "The media has changed.", "The media did not match the requested conditions. Refresh the media metadata before retrying.");
    public static readonly ProblemType TooLarge = new("too-large", 413, "This is larger than the configured limits.", "The request exceeds the configured limits. Reduce its size and try again.");
    public static readonly ProblemType UnsupportedMediaType = new("unsupported-media-type", 415, "This request needs JSON.", "The request body is not JSON. Send it with Content-Type: application/json.");
    public static readonly ProblemType RangeNotSatisfiable = new("range-not-satisfiable", 416, "The media range cannot be served.", "The requested range is not available. Request a valid range or omit it.");
    public static readonly ProblemType PreconditionRequired = new("precondition-required", 428, "This update needs the current version.", "The request is missing the current version. Refresh and retry with If-Match.");
    public static readonly ProblemType NotReady = new("not-ready", 503, "The Platform isn't ready yet.", "Initialization has not completed. Try again shortly.");
    public static readonly ProblemType DependencyUnavailable = new("dependency-unavailable", 503, "A required service is unavailable.", "A required service is unavailable. Try again in a moment.");
    public static readonly ProblemType Unexpected = new("unexpected", 500, "Something went wrong.", "Try again. If it keeps happening, tell the club's administrators and include the trace ID.");

    public static IReadOnlyList<ProblemType> All { get; } =
    [
        ValidationFailed, UnsupportedVersion, Unauthenticated, Forbidden, NotFound, Conflict, LastAdministrator,
        PreconditionFailed, TooLarge, UnsupportedMediaType, RangeNotSatisfiable, PreconditionRequired, NotReady,
        DependencyUnavailable, Unexpected,
    ];

    public static ProblemType ForSlug(string slug) =>
        All.FirstOrDefault(t => t.Slug == slug) ?? throw new ArgumentOutOfRangeException(nameof(slug), slug, "Unknown problem type.");
}
