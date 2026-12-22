namespace Herberger.Platform.Storage;

/// <summary>Where the private object store is and how to reach it (contracts/operations.md).</summary>
public sealed class ObjectStoreOptions
{
    /// <summary>The S3-compatible endpoint on the internal network, for example <c>http://rustfs:9000</c>.</summary>
    public Uri? Endpoint { get; set; }

    public string Bucket { get; set; } = "herberger-media";

    public string Region { get; set; } = "us-east-1";

    /// <summary>Read from the <c>s3_access_key</c> secret.</summary>
    public string? AccessKey { get; set; }

    /// <summary>Read from the <c>s3_secret_key</c> secret.</summary>
    public string? SecretKey { get; set; }
}
