using Microsoft.AspNetCore.Authentication;

namespace Herberger.Platform.Api.Authentication;

/// <summary>The desktop Client's one-hour bearer access tokens (research R2). Refresh tokens are the Platform's own.</summary>
public static class ClientBearerSetup
{
    public static readonly TimeSpan AccessTokenLifetime = TimeSpan.FromHours(1);

    public static AuthenticationBuilder AddClientBearer(this AuthenticationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddBearerToken(PlatformClaims.ClientScheme, o =>
        {
            o.BearerTokenExpiration = AccessTokenLifetime;
            o.Events.OnMessageReceived = context =>
            {
                var header = context.Request.Headers.Authorization.ToString();
                if (header.StartsWith("Bearer hm_", StringComparison.Ordinal) || header.StartsWith("Bearer hj_", StringComparison.Ordinal))
                {
                    context.NoResult();
                }

                return Task.CompletedTask;
            };
        });
    }
}
