using Herberger.Platform.Api.Routing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Herberger.Platform.UnitTests.Http;

public sealed class ApiRoutesTests
{
    [Theory]
    [InlineData("v2")]
    [InlineData("v0")]
    [InlineData("latest")]
    public void Unknown_version_is_unsupported_version_listing_supported_versions(string version)
    {
        var result = Assert.IsType<ProblemHttpResult>(ApiRoutes.Unmatched(version));

        Assert.Equal(400, result.StatusCode);
        Assert.Equal("https://herberger.app/problems/unsupported-version", result.ProblemDetails.Type);
        Assert.Equal(ApiRoutes.SupportedVersions, result.ProblemDetails.Extensions["supportedVersions"]);
    }

    [Fact]
    public void Unknown_path_in_a_supported_version_is_not_found()
    {
        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(ApiRoutes.Unmatched("v1")).StatusCode);
    }
}
