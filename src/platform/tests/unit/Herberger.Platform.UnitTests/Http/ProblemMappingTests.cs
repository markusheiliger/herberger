using Herberger.Platform.Api.Problems;
using Herberger.Platform.Domain.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Herberger.Platform.UnitTests.Http;

public sealed class ProblemMappingTests
{
    [Fact]
    public void Unhandled_exception_problem_hides_internal_details()
    {
        var problem = new ProblemDetails
        {
            Status = 500,
            Title = "System.InvalidOperationException",
            Detail = "Npgsql: SELECT * FROM app.member failed at /data/media/abc.mp4",
            Instance = "/api/client/v1/teams",
        };
        problem.Extensions["exception"] = new { Details = "stack trace" };

        ProblemMapping.Customize(new ProblemDetailsContext { HttpContext = new DefaultHttpContext(), ProblemDetails = problem });

        Assert.Equal("https://herberger.app/problems/unexpected", problem.Type);
        Assert.Equal("Something went wrong.", problem.Title);
        Assert.DoesNotContain("SELECT", problem.Detail, StringComparison.Ordinal);
        Assert.Null(problem.Instance);
        Assert.False(problem.Extensions.ContainsKey("exception"));
        Assert.True(problem.Extensions.ContainsKey("traceId"));
    }

    [Theory]
    [InlineData(ErrorCodes.ValidationFailed, 400, "validation-failed")]
    [InlineData(ErrorCodes.Conflict, 409, "conflict")]
    [InlineData(ErrorCodes.LastAdministrator, 409, "last-administrator")]
    public void Domain_errors_map_to_documented_problem_types(string code, int status, string slug)
    {
        var problem = ProblemMapping.Create(ProblemTypes.ForSlug(slug), "detail");
        var result = ProblemMapping.FromError(new DomainError(code, "detail"));

        Assert.Equal(status, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal($"https://herberger.app/problems/{slug}", problem.Type);
    }

    [Theory]
    [InlineData("validation-failed", 400)]
    [InlineData("unsupported-version", 400)]
    [InlineData("unauthenticated", 401)]
    [InlineData("forbidden", 403)]
    [InlineData("not-found", 404)]
    [InlineData("conflict", 409)]
    [InlineData("last-administrator", 409)]
    [InlineData("precondition-failed", 412)]
    [InlineData("too-large", 413)]
    [InlineData("unsupported-media-type", 415)]
    [InlineData("range-not-satisfiable", 416)]
    [InlineData("precondition-required", 428)]
    [InlineData("not-ready", 503)]
    public void Documented_problems_have_a_user_safe_detail(string slug, int status)
    {
        var problem = ProblemMapping.Create(ProblemTypes.ForSlug(slug), detail: null);

        Assert.Equal($"https://herberger.app/problems/{slug}", problem.Type);
        Assert.Equal(status, problem.Status);
        Assert.False(string.IsNullOrWhiteSpace(problem.Title));
        Assert.Matches(@"\. [A-Z]", problem.Detail!);
    }

    [Fact]
    public void Validation_errors_identify_the_fields_to_correct()
    {
        var result = Assert.IsType<PlatformProblemResult>(
            ProblemMapping.Validation(new Dictionary<string, string[]> { ["email"] = ["Enter a valid email address."] }));

        var errors = Assert.IsAssignableFrom<IDictionary<string, string[]>>(result.ProblemDetails.Extensions["errors"]);
        Assert.Equal("Enter a valid email address.", Assert.Single(errors["email"]));
        Assert.False(errors.ContainsKey("request"));
    }

    [Fact]
    public async Task Head_problem_has_status_but_no_body()
    {
        var context = new DefaultHttpContext();
        using var body = new MemoryStream();
        context.Response.Body = body;
        context.Request.Method = HttpMethods.Head;

        await ProblemMapping.Problem(ProblemTypes.NotFound).ExecuteAsync(context);

        Assert.Equal(404, context.Response.StatusCode);
        Assert.Equal(0, body.Length);
    }
}
