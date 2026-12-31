using System.Diagnostics;
using Herberger.Platform.Api.Staff;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Persistence.Staff;
using Microsoft.AspNetCore.Mvc;

namespace Herberger.Platform.Api.Problems;

/// <summary>
/// Builds RFC 9457 problem documents. Every document has a stable type, a user-safe title and detail, and a
/// trace ID; none contains stack traces, SQL, object-store keys or other members' data (FR-017, research R13).
/// </summary>
public static class ProblemMapping
{
    internal const string ResponseTypeKey = "herberger.response-problem-type";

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

        return new PlatformProblemResult(problem);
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
            Detail = detail ?? DefaultDetail(type),
        };
        if (type == ProblemTypes.ValidationFailed)
        {
            problem.Extensions["errors"] = new Dictionary<string, string[]> { ["request"] = [problem.Detail] };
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
            var type = ForStatus(problem.Status);
            problem.Type = type.Type;
            problem.Title = type.Title;
            problem.Detail = DefaultDetail(type);
        }

        problem.Instance = null;
        problem.Extensions.Remove("exception");
        problem.Extensions.Remove("requestId");
        problem.Extensions["traceId"] = (context.HttpContext.Items[StaffAttemptRequests.AssociatedAttemptKey] as JobAttemptRow)?.TraceId
            ?? Activity.Current?.TraceId.ToString() ?? context.HttpContext.TraceIdentifier;
        context.HttpContext.Items[ResponseTypeKey] = problem.Type;
        if (problem.Type == ProblemTypes.ValidationFailed.Type)
        {
            problem.Extensions.TryAdd("errors", new Dictionary<string, string[]> { ["request"] = [problem.Detail!] });
        }
    }

    internal static ProblemType ForStatus(int? status) => status switch
    {
        400 => ProblemTypes.ValidationFailed,
        401 => ProblemTypes.Unauthenticated,
        403 => ProblemTypes.Forbidden,
        404 => ProblemTypes.NotFound,
        409 => ProblemTypes.Conflict,
        412 => ProblemTypes.PreconditionFailed,
        413 => ProblemTypes.TooLarge,
        415 => ProblemTypes.UnsupportedMediaType,
        416 => ProblemTypes.RangeNotSatisfiable,
        428 => ProblemTypes.PreconditionRequired,
        503 => ProblemTypes.DependencyUnavailable,
        _ => ProblemTypes.Unexpected,
    };

    private static string DefaultDetail(ProblemType type) => type.Slug switch
    {
        "validation-failed" => "The request is invalid. Correct the fields and try again.",
        "unsupported-version" => "This API version is unsupported. Use a supported version.",
        "unauthenticated" => "Your credentials weren't accepted. Sign in again to continue.",
        "forbidden" => "Your account doesn't have access. Ask the club's administrators for access.",
        "not-found" => "Nothing was found at this address. Check it or ask the club's administrators for access.",
        "conflict" => "The current state doesn't allow this change. Reload the record and try again.",
        "last-administrator" => "This would remove the last active administrator. Give another member access first.",
        "precondition-failed" => "The media version doesn't match. Refresh the media metadata and try again.",
        "too-large" => "The input exceeds the size limit. Reduce its size and try again.",
        "unsupported-media-type" => "The body must be JSON. Send it with Content-Type: application/json.",
        "range-not-satisfiable" => "This range can't be served. Request a valid range or omit the Range header.",
        "precondition-required" => "This change needs the current version. Reload the record and send its ETag in If-Match.",
        "not-ready" => "The Platform isn't ready. Wait a moment and try again.",
        "dependency-unavailable" => "A required service is unavailable. Try again in a moment.",
        _ => "Something went wrong. Try again or tell the club's administrators and include the trace ID.",
    };
}

public sealed class PlatformProblemResult(ProblemDetails problem) : IResult, IStatusCodeHttpResult
{
    public ProblemDetails ProblemDetails => problem;

    public int? StatusCode => problem.Status;

    public Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        httpContext.Items[ProblemMapping.ResponseTypeKey] = problem.Type;
        if (HttpMethods.IsHead(httpContext.Request.Method))
        {
            httpContext.Response.StatusCode = problem.Status!.Value;
            httpContext.Response.ContentType = "application/problem+json";
            return Task.CompletedTask;
        }

        return TypedResults.Problem(problem).ExecuteAsync(httpContext);
    }
}
