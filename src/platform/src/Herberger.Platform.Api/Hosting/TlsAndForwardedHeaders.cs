using System.Security.Cryptography.X509Certificates;
using Herberger.Platform.Api.Configuration;
using Microsoft.AspNetCore.HttpOverrides;

namespace Herberger.Platform.Api.Hosting;

/// <summary>
/// Transport security (FR-002, research R9): Kestrel serves HTTPS with the operator's certificate secret, or,
/// in trusted reverse-proxy mode, accepts forwarded headers from the operator's proxy. The development
/// orchestrator supplies Kestrel's listener addresses and HTTPS certificate.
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
            var peer = options.ReverseProxy.GetTrustedPeer()
                ?? throw new PlatformStartupException("Herberger:ReverseProxy:TrustedPeer must identify the immediate proxy by IP address.");
            builder.Services.Configure<ForwardedHeadersOptions>(o =>
            {
                o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
                o.KnownIPNetworks.Clear();
                o.KnownProxies.Clear();
                o.KnownProxies.Add(peer);
            });
            builder.WebHost.ConfigureKestrel(k => k.ListenAnyIP(ReverseProxyHttpPort));
            return builder;
        }

        var certificate = LoadCertificate(builder.Configuration[SecretsConfiguration.TlsCertificatePassword]);
        var port = builder.Configuration.GetValue("Herberger:Https:Port", DefaultHttpsPort);
        builder.WebHost.ConfigureKestrel(k => k.ListenAnyIP(port, listen => listen.UseHttps(certificate)));
        return builder;
    }

    public static WebApplication UsePlatformTransport(this WebApplication app, HerbergerOptions options)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(options);
        if (app.Environment.IsEnvironment("Testing"))
        {
            return app;
        }

        if (options.ReverseProxy.Trusted && !app.Environment.IsDevelopment())
        {
            app.UseForwardedHeaders();
        }

        app.Use(async (context, next) =>
        {
            if (!context.Request.IsHttps && context.Request.Path != "/health/live" && context.Request.Path != "/health/ready")
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            await next(context).ConfigureAwait(false);
        });

        return app;
    }

    /// <summary>Reads the PKCS#12 certificate from the <c>tls_certificate</c> secret file.</summary>
    private static X509Certificate2 LoadCertificate(string? password)
    {
        var directory = Environment.GetEnvironmentVariable("HERBERGER_SECRETS_DIR") ?? SecretsConfiguration.DefaultDirectory;
        var path = Path.Combine(directory, SecretsConfiguration.TlsCertificate);
        if (!File.Exists(path))
        {
            throw new PlatformStartupException(
                $"The secret '{SecretsConfiguration.TlsCertificate}' is missing. Mount the PKCS#12 certificate under {directory}, or set Herberger__ReverseProxy__Trusted=true behind your own TLS proxy.");
        }

        if (string.IsNullOrEmpty(password))
        {
            throw new PlatformStartupException($"The secret '{SecretsConfiguration.TlsCertificatePassword}' is missing.");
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
