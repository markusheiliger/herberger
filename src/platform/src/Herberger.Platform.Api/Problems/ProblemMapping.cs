using System.Diagnostics;
using Herberger.Platform.Domain.Common;
using Microsoft.AspNetCore.Mvc;

namespace Herberger.Platform.Api.Problems;

/// <summary>
/// Builds RFC 9457 problem documents. Every document has a stable type, a user-safe title and detail, and a
/// trace ID; none contains stack traces, SQL, object-store keys or other members' data (FR-017, research R13).
/// </summary>
public static class ProblemMapping
{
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
        var problem = new ProblemDetails
        {
            Type = type.Type,
            Title = type.Title,
            Status = type.Status,
            Detail = detail ?? DefaultDetail(type.Status),
        };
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
                428 => ProblemTypes.PreconditionRequired,
                503 => ProblemTypes.DependencyUnavailable,
                _ => ProblemTypes.Unexpected,
            };
            problem.Type = type.Type;
            problem.Title = type.Title;
            problem.Detail = DefaultDetail(problem.Status ?? type.Status);
        }

        problem.Instance = null;
        problem.Extensions.Remove("exception");
        problem.Extensions.Remove("requestId");
        problem.Extensions["traceId"] = Activity.Current?.Id ?? context.HttpContext.TraceIdentifier;
    }

    private static string DefaultDetail(int status) => status switch
    {
        400 => "Check the request fields and try again.",
        401 => "Sign in again or provide a valid credential.",
        403 => "Ask a club administrator if you need access.",
        404 => "Check the address and API version.",
        409 => "Reload the current state before trying again.",
        413 => "Choose a smaller file and try again.",
        428 => "Reload the item and include its current ETag in If-Match.",
        503 => "Wait a moment and try again.",
        _ => "Try again. If it keeps happening, tell the club's administrators and include the trace ID.",
    };
}
