using Amazon.Runtime;
using Amazon.S3;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace Herberger.Platform.ContractTests.Infrastructure;

/// <summary>A real RustFS object store in a container, shared by a test collection (FR-044).</summary>
public sealed class RustFsFixture : IAsyncLifetime
{
    public const string AccessKey = "herberger-test";
    public const string SecretKey = "herberger-test-secret";
    private const int Port = 9000;

    private readonly IContainer _container = new ContainerBuilder("rustfs/rustfs@sha256:2b7ab5b97481d4670de29826b09999ec809ad94e1825cec39642023477742620")
        .WithEnvironment("RUSTFS_ACCESS_KEY", AccessKey)
        .WithEnvironment("RUSTFS_SECRET_KEY", SecretKey)
        .WithEnvironment("RUSTFS_VOLUMES", "/data")
        // Test objects are throwaway; keeping them in memory stops multi-GiB fixtures from filling the runner's disk.
        // The image runs as a non-root user, so the mount must be writable by everyone.
        .WithCreateParameterModifier(parameters => (parameters.HostConfig ??= new()).Tmpfs = new Dictionary<string, string> { ["/data"] = "rw,mode=1777" })
        .WithPortBinding(Port, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(Port))
        .Build();

    internal string ImageName => _container.Image.FullName;

    public Uri Endpoint => new($"http://{_container.Hostname}:{_container.GetMappedPublicPort(Port)}");

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        await WaitUntilServingAsync();
    }

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    /// <summary>A unique bucket name, so test classes don't share objects.</summary>
    public static string NewBucketName() => "t-" + Guid.NewGuid().ToString("N")[..20];

    private async Task WaitUntilServingAsync()
    {
        using var client = new AmazonS3Client(
            new BasicAWSCredentials(AccessKey, SecretKey),
            new AmazonS3Config { ServiceURL = Endpoint.ToString(), ForcePathStyle = true, UseHttp = true, AuthenticationRegion = "us-east-1" });
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await client.ListBucketsAsync();
                return;
            }
            catch (Exception) when (attempt < 60)
            {
                await Task.Delay(500);
            }
        }
    }
}
