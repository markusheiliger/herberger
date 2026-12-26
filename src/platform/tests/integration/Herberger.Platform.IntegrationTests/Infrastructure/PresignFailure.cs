using Amazon.S3;
using Amazon.S3.Model;
using Herberger.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.IntegrationTests.Infrastructure;

internal sealed class PresignFailure(int successfulCallsBeforeFailure = 0)
{
    private int _calls;
    private int _enabled = 1;

    public void Restore() => Volatile.Write(ref _enabled, 0);

    public void Register(IServiceCollection services) =>
        services.AddSingleton(sp => new ObjectStore(sp.GetRequiredService<IOptions<ObjectStoreOptions>>(),
            sp.GetRequiredService<TimeProvider>(), null, PresignAsync));

    private Task<string> PresignAsync(IAmazonS3 client, GetPreSignedUrlRequest request) =>
        Volatile.Read(ref _enabled) != 0 && Interlocked.Increment(ref _calls) > successfulCallsBeforeFailure
            ? Task.FromException<string>(new InvalidOperationException($"Private presign failure at {request.BucketName}/{request.Key}",
                new IOException("Untrusted presign inner diagnostic")))
            : client.GetPreSignedURLAsync(request);
}
