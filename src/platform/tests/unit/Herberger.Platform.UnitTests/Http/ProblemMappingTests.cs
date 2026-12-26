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
        Assert.Contains("include the trace ID", problem.Detail, StringComparison.Ordinal);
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
        var mapped = Assert.IsType<ProblemDetails>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
        Assert.Equal(problem.Type, mapped.Type);
        if (code == ErrorCodes.ValidationFailed)
        {
            var errors = Assert.IsAssignableFrom<IDictionary<string, string[]>>(mapped.Extensions["errors"]);
            Assert.Equal("detail", Assert.Single(errors["request"]));
        }
    }

    [Fact]
    public void Every_problem_type_has_a_user_safe_title()
    {
        Assert.All(ProblemTypes.All, t =>
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Title));
            Assert.StartsWith("https://herberger.app/problems/", t.Type, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Every_problem_type_provides_a_next_step_when_no_detail_is_supplied()
    {
        Assert.All(ProblemTypes.All, type =>
        {
            var problem = ProblemMapping.Create(type, null);
            Assert.False(string.IsNullOrWhiteSpace(problem.Detail), type.Slug);
            Assert.NotEqual(problem.Title, problem.Detail);
        });
    }

    [Fact]
    public void Framework_client_error_replaces_internal_detail_with_a_next_step()
    {
        var problem = new ProblemDetails { Status = 400, Detail = "Internal deserialization exception" };
        problem.Extensions["errors"] = new Dictionary<string, string[]> { ["untrusted"] = ["Internal parser exception"] };
        ProblemMapping.Customize(new ProblemDetailsContext { HttpContext = new DefaultHttpContext(), ProblemDetails = problem });

        Assert.Equal(ProblemTypes.ValidationFailed.Type, problem.Type);
        Assert.Equal("Check the request and try again.", problem.Detail);
        var errors = Assert.IsAssignableFrom<IDictionary<string, string[]>>(problem.Extensions["errors"]);
        Assert.Equal("parameters", Assert.Single(errors).Key);
    }
}
