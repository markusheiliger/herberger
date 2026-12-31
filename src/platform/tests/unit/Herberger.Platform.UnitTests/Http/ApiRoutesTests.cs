using Herberger.Platform.Api.Problems;
using Herberger.Platform.Api.Routing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.UnitTests.Http;

public sealed class ApiRoutesTests
{
    [Theory]
    [InlineData("v2")]
    [InlineData("v0")]
    [InlineData("latest")]
    public void Unknown_version_is_unsupported_version_listing_supported_versions(string version)
    {
        var result = Assert.IsType<PlatformProblemResult>(ApiRoutes.Unmatched(version));

        Assert.Equal(400, result.StatusCode);
        Assert.Equal("https://herberger.app/problems/unsupported-version", result.ProblemDetails.Type);
        Assert.Equal(ApiRoutes.SupportedVersions, result.ProblemDetails.Extensions["supportedVersions"]);
    }

    [Fact]
    public void Unknown_path_in_a_supported_version_is_not_found()
    {
        Assert.Equal(404, Assert.IsAssignableFrom<IStatusCodeHttpResult>(ApiRoutes.Unmatched("v1")).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("text/plain")]
    public async Task Json_operation_without_json_is_rejected(string? contentType)
    {
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        using var body = new MemoryStream();
        context.Response.Body = body;
        context.Request.ContentType = contentType;
        context.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new AcceptsMetadata(["application/json"])), null));

        await ApiRoutes.RequireJsonContentTypeAsync(context, _ => throw new InvalidOperationException("The handler must not run."));

        Assert.Equal(415, context.Response.StatusCode);
        using var problem = System.Text.Json.JsonDocument.Parse(body.ToArray());
        Assert.Equal(ProblemTypes.UnsupportedMediaType.Type, problem.RootElement.GetProperty("type").GetString());
    }
}
