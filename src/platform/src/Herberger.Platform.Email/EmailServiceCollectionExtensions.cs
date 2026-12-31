using Herberger.Platform.Email.Dispatch;
using Herberger.Platform.Email.Outbox;
using Herberger.Platform.Email.Templates;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.Email;

public static class EmailServiceCollectionExtensions
{
    /// <summary>Registers the outbox, the templates, the MailKit sender and the dispatcher.</summary>
    public static IServiceCollection AddPlatformEmail(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<SmtpOptions>()
            .Bind(configuration.GetSection("Herberger:Smtp"))
            .Configure(o => o.Password = configuration["smtp_password"])
            .Validate(o => !string.IsNullOrWhiteSpace(o.Host), "Herberger:Smtp:Host is required.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.From), "Herberger:Smtp:From is required.")
            .Validate(o => string.IsNullOrWhiteSpace(o.UserName) || !string.IsNullOrWhiteSpace(o.Password),
                "The secret 'smtp_password' is missing or empty. Mount it to authenticate the configured SMTP username.")
            .ValidateOnStart();
        services.AddOptions<EmailOptions>()
            .Configure(o =>
            {
                if (Uri.TryCreate(configuration["Herberger:PublicBaseUrl"], UriKind.Absolute, out var url))
                {
                    o.PublicBaseUrl = url;
                }

                o.ClubName = configuration["Herberger:Club:Name"] ?? o.ClubName;
                o.PollInterval = configuration.GetValue("Herberger:Email:PollInterval", o.PollInterval);
                o.DispatcherEnabled = !string.Equals(configuration["Herberger:Email:DispatcherEnabled"], "false", StringComparison.OrdinalIgnoreCase);
            })
            .Validate(o => o.PollInterval.TotalMilliseconds is >= 1 and <= uint.MaxValue - 1,
                "Herberger:Email:PollInterval must be a positive interval supported by the dispatcher timer.")
            .ValidateOnStart();
        services.AddSingleton<EmailOutbox>();
        services.AddSingleton<JobFailureRecipientsEnqueuer>();
        services.AddHostedService(sp => sp.GetRequiredService<JobFailureRecipientsEnqueuer>());
        services.AddSingleton<TemplateRenderer>();
        services.AddSingleton<ISmtpSender, MailKitSmtpSender>();
        services.AddSingleton<EmailDispatcher>();
        services.AddHostedService(sp => sp.GetRequiredService<EmailDispatcher>());
        return services;
    }
}
