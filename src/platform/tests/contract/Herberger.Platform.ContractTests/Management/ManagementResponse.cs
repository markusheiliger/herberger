using System.Net;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.ContractTests.Management;

internal static class ManagementResponse
{
    public static async Task AssertStatusAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        await ResponseSchemaValidator.Management.AssertMatchesAsync(response);
    }

    public static async Task<JsonElement> AssertJsonAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        await AssertStatusAsync(response, status);
        return await ManagementSession.JsonAsync(response);
    }

    public static async Task<JsonElement> AssertVersionedAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var body = await AssertJsonAsync(response, status);
        Assert.Equal($"\"{Version(body)}\"", response.Headers.ETag?.ToString());
        return body;
    }

    public static int Version(JsonElement body) => body.GetProperty("version").GetInt32();

    public static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string slug)
    {
        var problem = await AssertJsonAsync(response, status);
        Assert.Equal($"https://herberger.app/problems/{slug}", problem.GetProperty("type").GetString());
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
    }

    public static async Task AssertEmptyAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        await AssertStatusAsync(response, status);
        Assert.Empty(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Null(response.Content.Headers.ContentType);
    }
}
