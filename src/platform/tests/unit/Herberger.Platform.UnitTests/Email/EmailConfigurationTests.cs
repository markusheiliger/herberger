using Herberger.Platform.Email;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.UnitTests.Email;

public sealed class EmailConfigurationTests
{
    [Fact]
    public void Dispatcher_uses_the_configured_poll_interval()
    {
        using var services = CreateServices("00:00:01");

        Assert.Equal(TimeSpan.FromSeconds(1), services.GetRequiredService<IOptions<EmailOptions>>().Value.PollInterval);
    }

    [Fact]
    public void Dispatcher_rejects_a_zero_poll_interval()
    {
        using var services = CreateServices("00:00:00");

        Assert.Throws<OptionsValidationException>(() => services.GetRequiredService<IOptions<EmailOptions>>().Value);
    }

    private static ServiceProvider CreateServices(string pollInterval)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Herberger:Email:PollInterval"] = pollInterval,
        }).Build();
        return new ServiceCollection().AddPlatformEmail(configuration).BuildServiceProvider();
    }
}
