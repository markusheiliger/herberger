using System.Globalization;
using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.Storage;

/// <summary>One stored part of a multipart upload.</summary>
public sealed record UploadedPart(int PartNumber, string ETag);

/// <summary>Metadata of a stored object.</summary>
public sealed record ObjectInfo(long SizeBytes, string? ContentType, string? ETag);

/// <summary>
/// The private media store over AWSSDK.S3 with path-style addressing, so RustFS or any S3-compatible store
/// works (research R5, R6, R8). Object keys never leave the Platform.
/// </summary>
public sealed class ObjectStore : IDisposable
{
    /// <summary>Lifetime of internal presigned reads used by the media proxy and inspection (research R6).</summary>
    public static readonly TimeSpan PresignedReadLifetime = TimeSpan.FromSeconds(60);

    private readonly AmazonS3Client _client;
    private readonly AmazonS3Client _streamingClient;
    private readonly ObjectStoreOptions _options;
    private readonly TimeProvider _time;

    // Streaming uploads skip payload hashing, which the SDK only permits over HTTPS (TLS protects integrity there).
    private readonly bool _unsignedPayloads;

    public ObjectStore(IOptions<ObjectStoreOptions> options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _time = time;
        var endpoint = _options.Endpoint ?? throw new InvalidOperationException("The object-store endpoint is not configured.");
        var config = new AmazonS3Config
        {
            ServiceURL = endpoint.ToString(),
            ForcePathStyle = true,
            AuthenticationRegion = _options.Region,
            UseHttp = endpoint.Scheme == Uri.UriSchemeHttp,
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        };
        _unsignedPayloads = endpoint.Scheme == Uri.UriSchemeHttps;
        var credentials = new BasicAWSCredentials(_options.AccessKey, _options.SecretKey);
        _client = new AmazonS3Client(credentials, config);
        _streamingClient = new AmazonS3Client(credentials, new AmazonS3Config
        {
            ServiceURL = config.ServiceURL,
            ForcePathStyle = config.ForcePathStyle,
            AuthenticationRegion = config.AuthenticationRegion,
            UseHttp = config.UseHttp,
            RequestChecksumCalculation = config.RequestChecksumCalculation,
            ResponseChecksumValidation = config.ResponseChecksumValidation,
            MaxErrorRetry = 0,
        });
    }

    public string Bucket => _options.Bucket;

    /// <summary>Creates the media bucket when missing and removes any bucket policy, so nothing is public.</summary>
    public async Task EnsurePrivateBucketAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _client.PutBucketAsync(new PutBucketRequest { BucketName = Bucket }, cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists")
        {
        }

        try
        {
            await _client.DeleteBucketPolicyAsync(new DeleteBucketPolicyRequest { BucketName = Bucket }, cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NotImplemented)
        {
        }
    }

    /// <summary>Checks that the bucket is reachable, for readiness.</summary>
    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _client.GetBucketLocationAsync(new GetBucketLocationRequest { BucketName = Bucket }, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    public async Task<string> CreateMultipartUploadAsync(string key, string contentType, CancellationToken cancellationToken)
    {
        var response = await _client.InitiateMultipartUploadAsync(
            new InitiateMultipartUploadRequest { BucketName = Bucket, Key = key, ContentType = contentType },
            cancellationToken).ConfigureAwait(false);
        return response.UploadId;
    }

    /// <summary>
    /// Streams one part using the SDK's signed chunk encoding. A live request body is not replayable;
    /// the upload client, rather than the SDK, retries interrupted parts.
    /// </summary>
    public async Task<UploadedPart> UploadPartAsync(
        string key, string uploadId, int partNumber, Stream content, long length, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var singlePass = !content.CanSeek;
        using var streamingBody = singlePass ? new SinglePassUploadStream(content, length) : null;
        var response = await (singlePass ? _streamingClient : _client).UploadPartAsync(
            new UploadPartRequest
            {
                BucketName = Bucket,
                Key = key,
                UploadId = uploadId,
                PartNumber = partNumber,
                InputStream = streamingBody ?? content,
                PartSize = length,
                DisablePayloadSigning = !singlePass && _unsignedPayloads,
                UseChunkEncoding = singlePass,
            },
            cancellationToken).ConfigureAwait(false);
        return new UploadedPart(partNumber, response.ETag);
    }

    public Task CompleteMultipartUploadAsync(
        string key, string uploadId, IEnumerable<UploadedPart> parts, CancellationToken cancellationToken) =>
        _client.CompleteMultipartUploadAsync(
            new CompleteMultipartUploadRequest
            {
                BucketName = Bucket,
                Key = key,
                UploadId = uploadId,
                PartETags = parts.OrderBy(p => p.PartNumber).Select(p => new PartETag(p.PartNumber, p.ETag)).ToList(),
            },
            cancellationToken);

    /// <summary>Reads the current stored parts so completion can identify interrupted replacements.</summary>
    public async Task<IReadOnlyDictionary<int, string>> ListMultipartPartsAsync(string key, string uploadId, CancellationToken cancellationToken)
    {
        var parts = new Dictionary<int, string>();
        var request = new ListPartsRequest { BucketName = Bucket, Key = key, UploadId = uploadId };
        ListPartsResponse page;
        do
        {
            page = await _client.ListPartsAsync(request, cancellationToken).ConfigureAwait(false);
            foreach (var part in page.Parts ?? [])
            {
                if (part.PartNumber is not { } number || string.IsNullOrEmpty(part.ETag))
                {
                    throw new AmazonS3Exception("Object storage returned invalid multipart metadata.") { StatusCode = HttpStatusCode.BadGateway };
                }

                parts.Add(number, part.ETag);
            }

            request.PartNumberMarker = page.NextPartNumberMarker?.ToString(CultureInfo.InvariantCulture);
            if (page.IsTruncated == true && request.PartNumberMarker is null)
            {
                throw new AmazonS3Exception("Object storage omitted the multipart continuation marker.") { StatusCode = HttpStatusCode.BadGateway };
            }
        }
        while (page.IsTruncated == true);

        return parts;
    }

    public async Task AbortMultipartUploadAsync(string key, string uploadId, CancellationToken cancellationToken)
    {
        try
        {
            await _client.AbortMultipartUploadAsync(
                new AbortMultipartUploadRequest { BucketName = Bucket, Key = key, UploadId = uploadId },
                cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
        }
    }

    /// <summary>Lifetime of presigned reads used by inspection and preparation, which read the file for longer.</summary>
    public static readonly TimeSpan ProcessingReadLifetime = TimeSpan.FromHours(1);

    /// <summary>
    /// A presigned GET (or HEAD) for the internal network only; it is never returned to callers. The expiry uses the
    /// real clock, because the object store checks it against its own clock.
    /// </summary>
    public Task<string> GetPresignedReadUrlAsync(string key, TimeSpan? lifetime = null, bool head = false) =>
        _client.GetPreSignedURLAsync(new GetPreSignedUrlRequest
        {
            BucketName = Bucket,
            Key = key,
            Verb = head ? HttpVerb.HEAD : HttpVerb.GET,
            Expires = DateTime.UtcNow.Add(lifetime ?? PresignedReadLifetime),
            Protocol = _options.Endpoint!.Scheme == Uri.UriSchemeHttp ? Protocol.HTTP : Protocol.HTTPS,
        });

    public async Task<ObjectInfo?> GetInfoAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _client.GetObjectMetadataAsync(
                new GetObjectMetadataRequest { BucketName = Bucket, Key = key }, cancellationToken).ConfigureAwait(false);
            return new ObjectInfo(response.ContentLength, response.Headers.ContentType, response.ETag);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken) =>
        await _client.PutObjectAsync(
            new PutObjectRequest
            {
                BucketName = Bucket,
                Key = key,
                InputStream = content,
                ContentType = contentType,
                DisablePayloadSigning = _unsignedPayloads,
                UseChunkEncoding = false,
            },
            cancellationToken).ConfigureAwait(false);

    /// <summary>Deletes an object; deleting a missing object succeeds.</summary>
    public Task DeleteAsync(string key, CancellationToken cancellationToken) =>
        _client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = Bucket, Key = key }, cancellationToken);

    public void Dispose()
    {
        _streamingClient.Dispose();
        _client.Dispose();
    }
}
