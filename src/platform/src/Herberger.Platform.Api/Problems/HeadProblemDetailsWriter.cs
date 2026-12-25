using Microsoft.AspNetCore.Mvc;

namespace Herberger.Platform.Api.Problems;

internal sealed class HeadProblemDetailsWriter : IProblemDetailsWriter
{
    public bool CanWrite(ProblemDetailsContext context) => HttpMethods.IsHead(context.HttpContext.Request.Method);

    public ValueTask WriteAsync(ProblemDetailsContext context)
    {
        context.HttpContext.Response.ContentType = "application/problem+json";
        return ValueTask.CompletedTask;
    }
}
