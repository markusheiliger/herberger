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
    [InlineData(400, "Check the request")]
    [InlineData(401, "Sign in")]
    [InlineData(403, "Ask a club administrator")]
    [InlineData(404, "Check the address")]
    [InlineData(409, "Reload the current state")]
    [InlineData(413, "Choose a smaller file")]
    [InlineData(428, "include its current ETag")]
    [InlineData(503, "Wait a moment")]
    public void Framework_errors_explain_what_to_do_next(int status, string nextStep)
    {
        var problem = new ProblemDetails { Status = status };

        ProblemMapping.Customize(new ProblemDetailsContext { HttpContext = new DefaultHttpContext(), ProblemDetails = problem });

        Assert.Equal(status, problem.Status);
        Assert.False(string.IsNullOrWhiteSpace(problem.Title));
        Assert.StartsWith("https://herberger.app/problems/", problem.Type, StringComparison.Ordinal);
        Assert.Contains(nextStep, problem.Detail, StringComparison.Ordinal);
    }
}
