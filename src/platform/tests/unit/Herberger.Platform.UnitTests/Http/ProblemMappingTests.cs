using Herberger.Platform.Api.Problems;
using Herberger.Platform.Domain.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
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

    [Fact]
    public void Every_problem_type_has_a_user_safe_title()
    {
        Assert.All(ProblemTypes.All, t =>
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Title));
            Assert.False(string.IsNullOrWhiteSpace(ProblemMapping.Create(t, null).Detail));
            Assert.StartsWith("https://herberger.app/problems/", t.Type, StringComparison.Ordinal);
        });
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
    public void Contract_slug_maps_to_its_documented_status(string slug, int status)
    {
        var problem = ProblemMapping.Create(ProblemTypes.ForSlug(slug), null);
        Assert.Equal(status, problem.Status);
        Assert.Equal($"https://herberger.app/problems/{slug}", problem.Type);
    }

    [Fact]
    public void Validation_errors_preserve_the_field_map()
    {
        var errors = new Dictionary<string, string[]> { ["name"] = ["Enter a team name."] };
        var result = Assert.IsType<ProblemHttpResult>(ProblemMapping.Validation(errors));
        Assert.Same(errors, result.ProblemDetails.Extensions["errors"]);
    }
}
