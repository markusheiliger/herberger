using System.Security.Cryptography.X509Certificates;
using Herberger.Platform.Api.Configuration;
using Herberger.Platform.Api.Problems;
using Microsoft.AspNetCore.HttpOverrides;

namespace Herberger.Platform.Api.Hosting;

/// <summary>
/// Transport security (FR-002, research R9): Kestrel serves HTTPS with the operator's certificate secret, or,
/// in trusted reverse-proxy mode, accepts forwarded headers from the operator's proxy. Plain HTTP to the outside
/// is only served in development.
/// </summary>
public static class TlsAndForwardedHeaders
{
    public const int DefaultHttpsPort = 8443;
    public const int ReverseProxyHttpPort = 8080;

    public static WebApplicationBuilder ConfigurePlatformTransport(this WebApplicationBuilder builder, HerbergerOptions options)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(options);
        if (builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing"))
        {
            return builder;
        }

        if (options.ReverseProxy.Trusted)
        {
            builder.Services.Configure<ForwardedHeadersOptions>(o =>
            {
                o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
                o.KnownIPNetworks.Clear();
                o.KnownProxies.Clear();
            });
            builder.WebHost.ConfigureKestrel(k => k.ListenAnyIP(ReverseProxyHttpPort));
            return builder;
        }

        var password = builder.Configuration[SecretsConfiguration.TlsCertificatePassword]
            ?? throw new PlatformStartupException($"The secret '{SecretsConfiguration.TlsCertificatePassword}' is missing.");
        var certificate = LoadCertificate(password);
        var port = builder.Configuration.GetValue("Herberger:Https:Port", DefaultHttpsPort);
        builder.WebHost.ConfigureKestrel(k => k.ListenAnyIP(port, listen => listen.UseHttps(certificate)));
        return builder;
    }

    public static WebApplication UsePlatformTransport(this WebApplication app, HerbergerOptions options)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(options);
        if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
        {
            return app;
        }

        if (options.ReverseProxy.Trusted)
        {
            app.UseForwardedHeaders();
            app.Use(async (context, next) =>
            {
                if (context.Request.IsHttps || context.Request.Path.Equals("/health/ready") || context.Request.Path.Equals("/health/live"))
                {
                    await next(context).ConfigureAwait(false);
                    return;
                }

                await ProblemMapping.Problem(ProblemTypes.ValidationFailed, "Use the club's public HTTPS address to reach the Platform.")
                    .ExecuteAsync(context).ConfigureAwait(false);
            });
        }

        return app;
    }

    /// <summary>Reads the PKCS#12 certificate from the <c>tls_certificate</c> secret file.</summary>
    private static X509Certificate2 LoadCertificate(string password)
    {
        var directory = Environment.GetEnvironmentVariable("HERBERGER_SECRETS_DIR") ?? SecretsConfiguration.DefaultDirectory;
        var path = Path.Combine(directory, SecretsConfiguration.TlsCertificate);
        if (!File.Exists(path))
        {
            throw new PlatformStartupException(
                $"The secret '{SecretsConfiguration.TlsCertificate}' is missing. Mount the PKCS#12 certificate under {directory}, or set Herberger__ReverseProxy__Trusted=true behind your own TLS proxy.");
        }

        try
        {
            return X509CertificateLoader.LoadPkcs12FromFile(path, password);
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
        {
            throw new PlatformStartupException(
                $"The secret '{SecretsConfiguration.TlsCertificate}' could not be read. Check that it is a PKCS#12 file and that '{SecretsConfiguration.TlsCertificatePassword}' matches.");
        }
    }
}
