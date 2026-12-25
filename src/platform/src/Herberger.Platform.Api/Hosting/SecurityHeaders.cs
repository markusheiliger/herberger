using Microsoft.Net.Http.Headers;

namespace Herberger.Platform.Api.Hosting;

/// <summary>
/// Browser hardening (FR-002): HSTS outside development, a content-security policy that allows
/// only the Platform's own origin (the built Management Web UI has no inline script or style and loads no third-party
/// resources), no MIME sniffing, no framing and no referrer.
/// </summary>
public static class SecurityHeaders
{
    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; media-src 'self'; " +
        "connect-src 'self'; font-src 'self'; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";

    public static IServiceCollection AddPlatformSecurityHeaders(this IServiceCollection services) =>
        services.AddHsts(o => o.MaxAge = TimeSpan.FromDays(365));

    /// <summary>Place after transport handling so HSTS sees the effective HTTPS scheme.</summary>
    public static WebApplication UsePlatformSecurityHeaders(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (!app.Environment.IsDevelopment())
        {
            // Only sent over HTTPS: directly in TLS mode, or as forwarded by a trusted reverse proxy.
            app.UseHsts();
        }

        app.Use((context, next) =>
        {
            context.Response.OnStarting(static state =>
            {
                var headers = ((HttpResponse)state).Headers;
                headers[HeaderNames.ContentSecurityPolicy] = ContentSecurityPolicy;
                headers[HeaderNames.XContentTypeOptions] = "nosniff";
                headers[HeaderNames.XFrameOptions] = "DENY";
                headers["Referrer-Policy"] = "no-referrer";
                return Task.CompletedTask;
            }, context.Response);
            return next(context);
        });
        return app;
    }
}
