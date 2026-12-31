using Microsoft.Net.Http.Headers;

namespace Herberger.Platform.Api.Hosting;

/// <summary>
/// Serves the built Management Web UI from <c>wwwroot</c>. Hashed assets are cached for a year; the HTML entry
/// point is never cached, so a new release takes effect immediately (FR-014).
/// </summary>
public static class ManagementUiHosting
{
    internal sealed class Fallback;

    public static WebApplication UseManagementUi(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = context =>
            {
                var headers = context.Context.Response.Headers;
                headers[HeaderNames.CacheControl] = context.Context.Request.Path.StartsWithSegments("/assets")
                    ? "public, max-age=31536000, immutable"
                    : "no-cache";
            },
        });
        return app;
    }

    /// <summary>Client-side routes fall back to <c>index.html</c>; API and health paths never do.</summary>
    public static WebApplication MapManagementUiFallback(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapFallbackToFile("{*path:nonfile}", "index.html", new StaticFileOptions
        {
            OnPrepareResponse = context => context.Context.Response.Headers[HeaderNames.CacheControl] = "no-cache",
        }).WithMetadata(new Fallback());
        return app;
    }
}
