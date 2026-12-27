using System.Diagnostics;
using Herberger.Platform.Domain.Common;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;

namespace Herberger.Platform.Api.Problems;

/// <summary>
/// Builds RFC 9457 problem documents. Every document has a stable type, a user-safe title and detail, and a
/// trace ID; none contains stack traces, SQL, object-store keys or other members' data (FR-017, research R13).
/// </summary>
public static class ProblemMapping
{
    private const string DetailIsAction = "detailIsAction";

    public static IResult Problem(ProblemType type, string? detail = null, IDictionary<string, object?>? extensions = null)
    {
        ArgumentNullException.ThrowIfNull(type);
        var problem = Create(type, detail);
        if (extensions is not null)
        {
            foreach (var (key, value) in extensions)
            {
                problem.Extensions[key] = value;
            }
        }

        return TypedResults.Problem(problem);
    }

    public static IResult Validation(IDictionary<string, string[]> errors, string? detail = null)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.Count == 0)
        {
            return Problem(ProblemTypes.ValidationFailed, detail);
        }

        return Problem(
            ProblemTypes.ValidationFailed,
            detail ?? "Correct the highlighted fields and try again.",
            new Dictionary<string, object?> { ["errors"] = errors });
    }

    public static IResult FromError(DomainError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Code switch
        {
            ErrorCodes.ValidationFailed => Problem(ProblemTypes.ValidationFailed, error.Message),
            ErrorCodes.LastAdministrator => Problem(ProblemTypes.LastAdministrator, error.Message),
            _ => Problem(ProblemTypes.Conflict, error.Message),
        };
    }

    public static ProblemDetails Create(ProblemType type, string? detail)
    {
        ArgumentNullException.ThrowIfNull(type);
        var message = string.IsNullOrWhiteSpace(detail) ? NextStep(type) : detail;
        var problem = new ProblemDetails
        {
            Type = type.Type,
            Title = type.Title,
            Status = type.Status,
            Detail = message,
        };
        if (string.IsNullOrWhiteSpace(detail))
        {
            problem.Extensions[DetailIsAction] = true;
        }

        if (type == ProblemTypes.ValidationFailed)
        {
            SetValidationError(problem, "request", message);
        }

        if (Activity.Current?.Id is { } traceId)
        {
            problem.Extensions["traceId"] = traceId;
        }

        return problem;
    }

    /// <summary>Gives framework-generated problems (unmatched routes, unhandled exceptions) the Platform's shape.</summary>
    public static void Customize(ProblemDetailsContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var problem = context.ProblemDetails;
        if (problem.Type is null || !problem.Type.StartsWith(ProblemType.BaseUri, StringComparison.Ordinal))
        {
            var type = problem.Status switch
            {
                400 => ProblemTypes.ValidationFailed,
                401 => ProblemTypes.Unauthenticated,
                403 => ProblemTypes.Forbidden,
                404 => ProblemTypes.NotFound,
                409 => ProblemTypes.Conflict,
                413 => ProblemTypes.TooLarge,
                415 => ProblemTypes.UnsupportedMediaType,
                428 => ProblemTypes.PreconditionRequired,
                503 => ProblemTypes.DependencyUnavailable,
                _ => ProblemTypes.Unexpected,
            };
            problem.Type = type.Type;
            problem.Title = type.Title;
            problem.Detail = NextStep(type);
            problem.Extensions[DetailIsAction] = true;
            if (type == ProblemTypes.ValidationFailed)
            {
                var accepts = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IAcceptsMetadata>();
                if (accepts?.RequestType is not null)
                {
                    SetValidationError(problem, "body", "Send a valid JSON body that matches the request format.");
                }
                else
                {
                    SetValidationError(problem, "parameters", "Check the request parameters and use the documented formats.");
                }
            }
        }

        problem.Instance = null;
        problem.Extensions.Remove("exception");
        problem.Extensions.Remove("requestId");
        problem.Extensions["traceId"] = Activity.Current?.Id ?? context.HttpContext.TraceIdentifier;
    }

    private static void SetValidationError(ProblemDetails problem, string field, string message) =>
        problem.Extensions["errors"] = new Dictionary<string, string[]> { [field] = [message] };

    private static string NextStep(ProblemType type) => type.Slug switch
    {
        "validation-failed" => "Check the request and try again.",
        "unsupported-version" => "Update the application to use a supported version.",
        "unauthenticated" => "Sign in again to continue.",
        "forbidden" => "Ask one of the club's administrators for access.",
        "not-found" => "Check the address or ask one of the club's administrators for access.",
        "conflict" => "Reload the current state before trying again.",
        "last-administrator" => "Grant administrator access to another active member before trying again.",
        "precondition-failed" => "Refresh the media metadata and retry with a current ETag or modification date.",
        "too-large" => "Choose a smaller file and try again.",
        "unsupported-media-type" => "Send a JSON request body with Content-Type: application/json and try again.",
        "range-not-satisfiable" => "Request a range within the media length or retry without a Range header.",
        "precondition-required" => "Reload the item to get its current version before trying again.",
        "not-ready" or "dependency-unavailable" => "Wait a moment and try again. If it persists, contact the club's administrators.",
        _ => "Try again. If it keeps happening, tell the club's administrators and include the trace ID.",
    };
}
