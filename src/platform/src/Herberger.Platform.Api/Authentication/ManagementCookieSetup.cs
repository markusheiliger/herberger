using Herberger.Platform.Api.Authorization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;

namespace Herberger.Platform.Api.Authentication;

/// <summary>
/// The Management Web UI's cookie: HttpOnly, Secure, SameSite=Strict, plus the antiforgery header
/// <c>X-XSRF-TOKEN</c> on unsafe methods (research R2).
/// </summary>
public static class ManagementCookieSetup
{
    public const string CookieName = "__Host-herberger";
    public const string AntiforgeryHeader = "X-XSRF-TOKEN";
    public const string AntiforgeryCookie = "XSRF-TOKEN";

    internal sealed record AntiforgeryHeaderMetadata(string Name);

    internal static bool IssuesToken(string method) => HttpMethods.IsGet(method) || HttpMethods.IsHead(method);

    public static AuthenticationBuilder AddManagementCookie(this AuthenticationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddAntiforgery(o =>
        {
            o.HeaderName = AntiforgeryHeader;
            o.SuppressReadingTokenFromFormBody = true;
            o.Cookie.Name = "__Host-herberger-af";
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.Cookie.SameSite = SameSiteMode.Strict;
        });
        return builder.AddCookie(PlatformClaims.ManagementScheme, o =>
        {
            o.Cookie.Name = CookieName;
            o.Cookie.HttpOnly = true;
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.Path = "/";
            o.ExpireTimeSpan = TimeSpan.FromHours(8);
            o.SlidingExpiration = true;
            o.Events.OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
            o.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
        });
    }

    /// <summary>
    /// Issues the readable <c>XSRF-TOKEN</c> cookie on safe Management requests and validates the header on
    /// unsafe ones.
    /// </summary>
    public static RouteGroupBuilder RequireManagementAntiforgery(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.WithMetadata(new AntiforgeryHeaderMetadata(AntiforgeryHeader));
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var antiforgery = http.RequestServices.GetRequiredService<IAntiforgery>();
            if (IssuesToken(http.Request.Method))
            {
                var tokens = antiforgery.GetAndStoreTokens(http);
                http.Response.Cookies.Append(AntiforgeryCookie, tokens.RequestToken!, new CookieOptions
                {
                    HttpOnly = false,
                    Secure = true,
                    SameSite = SameSiteMode.Strict,
                    Path = "/",
                });
            }
            else if (!await antiforgery.IsRequestValidAsync(http).ConfigureAwait(false))
            {
                return await Denials.ForbiddenAsync(http, "The request could not be verified. Reload the page and try again.")
                    .ConfigureAwait(false);
            }

            return await next(context).ConfigureAwait(false);
        });
        return group;
    }
}
