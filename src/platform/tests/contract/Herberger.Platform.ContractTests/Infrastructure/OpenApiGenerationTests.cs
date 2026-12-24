using System.Text.Json.Nodes;
using Herberger.Platform.Api.Hosting;
using Microsoft.AspNetCore.Mvc.ApiExplorer;

namespace Herberger.Platform.ContractTests.Infrastructure;

public sealed class OpenApiGenerationTests
{
    [Theory]
    [InlineData("api/client/v1/next", 200, "no contract for GET /api/client/v1/next")]
    [InlineData("api/client/v1/teams/{teamId:guid}", 202, "does not document status 202")]
    [InlineData(null, 200, "the endpoint is not mapped")]
    public void Generation_rejects_route_and_success_status_drift(string? route, int status, string message)
    {
        var contract = JsonNode.Parse("""
            {
              "servers": [{ "url": "/api/client/v1" }],
              "paths": { "/teams/{teamId}": { "get": { "responses": { "200": { "description": "OK" } } } } }
            }
            """)!.AsObject();
        ApiDescription[] endpoints = route is null
            ? []
            : [new() { HttpMethod = "GET", RelativePath = route, SupportedResponseTypes = { new() { StatusCode = status } } }];

        var error = Assert.Throws<InvalidOperationException>(() =>
            OpenApiSetup.GenerateDocument(contract, "/api/client/v1", endpoints));

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }
}
