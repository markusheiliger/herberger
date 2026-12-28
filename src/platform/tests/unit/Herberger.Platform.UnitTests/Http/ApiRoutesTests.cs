using Herberger.Platform.Api.Routing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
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

    [Theory]
    [InlineData(null)]
    [InlineData("text/plain")]
    [InlineData("application/custom+json")]
    public async Task Required_json_body_rejects_other_content_types(string? contentType)
    {
        await using var services = new ServiceCollection().AddLogging().AddProblemDetails().BuildServiceProvider();
        await using var body = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.ContentType = contentType;
        context.Response.Body = body;
        context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(new JsonBody()), "test"));

        await ApiRoutes.RequireJsonContentType(context, _ => throw new InvalidOperationException("The endpoint should not run."));

        Assert.Equal(415, context.Response.StatusCode);
        body.Position = 0;
        using var problem = await System.Text.Json.JsonDocument.ParseAsync(body, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("https://herberger.app/problems/unsupported-media-type", problem.RootElement.GetProperty("type").GetString());
    }

    private sealed class JsonBody : IAcceptsMetadata
    {
        public IReadOnlyList<string> ContentTypes { get; } = ["application/json"];

        public Type RequestType => typeof(object);

        public bool IsOptional => false;
    }
}
