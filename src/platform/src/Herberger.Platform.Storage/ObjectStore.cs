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
    private readonly AmazonS3Client _multipartInitiationClient;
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
        AmazonS3Config CreateConfig() => new()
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
        _client = new AmazonS3Client(credentials, CreateConfig());
        // Initiation is not idempotent: retrying a lost response can create another upload under the same key.
        var initiationConfig = CreateConfig();
        initiationConfig.MaxErrorRetry = 0;
        _multipartInitiationClient = new AmazonS3Client(credentials, initiationConfig);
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
        var response = await _multipartInitiationClient.InitiateMultipartUploadAsync(
            new InitiateMultipartUploadRequest { BucketName = Bucket, Key = key, ContentType = contentType },
            cancellationToken).ConfigureAwait(false);
        return response.UploadId;
    }

    /// <summary>
    /// Stores one part without buffering it in memory (research R5). The SDK needs a seekable stream to size and
    /// sign the part, so a non-seekable request body is first spooled to a temporary file of at most one part.
    /// </summary>
    public async Task<UploadedPart> UploadPartAsync(
        string key, string uploadId, int partNumber, Stream content, long length, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.CanSeek)
        {
            return await UploadSeekablePartAsync(key, uploadId, partNumber, content, length, cancellationToken).ConfigureAwait(false);
        }

        var spool = new FileStream(
            Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        await using (spool.ConfigureAwait(false))
        {
            await content.CopyToAsync(spool, cancellationToken).ConfigureAwait(false);
            if (spool.Length != length)
            {
                throw new InvalidDataException($"Part {partNumber} has {spool.Length} bytes instead of {length}.");
            }

            spool.Position = 0;
            return await UploadSeekablePartAsync(key, uploadId, partNumber, spool, length, cancellationToken).ConfigureAwait(false);
        }
    }

    private Task<UploadedPart> UploadSeekablePartAsync(
        string key, string uploadId, int partNumber, Stream content, long length, CancellationToken cancellationToken) =>
        UploadPartAsync(partNumber, new UploadPartRequest
        {
            Key = key,
            UploadId = uploadId,
            InputStream = content,
            PartSize = length,
        }, cancellationToken);

    private async Task<UploadedPart> UploadPartAsync(int partNumber, UploadPartRequest request, CancellationToken cancellationToken)
    {
        request.BucketName = Bucket;
        request.PartNumber = partNumber;
        request.DisablePayloadSigning = _unsignedPayloads;
        request.UseChunkEncoding = false;
        var response = await _client.UploadPartAsync(request, cancellationToken).ConfigureAwait(false);
        return new UploadedPart(partNumber, response.ETag);
    }

    /// <summary>Uploads a completed local file in sequential slices without buffering it in memory.</summary>
    public async Task PutMultipartFileAsync(string key, string path, string contentType, CancellationToken cancellationToken)
    {
        const long preferredPartSize = 8 * 1024 * 1024;
        const int maxParts = 10_000;
        var length = new FileInfo(path).Length;
        if (length == 0)
        {
            throw new InvalidDataException("A multipart file upload requires a nonempty file.");
        }

        var partSize = Math.Max(preferredPartSize, (length - 1) / maxParts + 1);
        var parts = new List<UploadedPart>((int)((length - 1) / partSize + 1));
        var uploadId = await CreateMultipartUploadAsync(key, contentType, cancellationToken).ConfigureAwait(false);
        try
        {
            for (long offset = 0; offset < length; offset += partSize)
            {
                parts.Add(await UploadPartAsync(parts.Count + 1, new UploadPartRequest
                {
                    Key = key,
                    UploadId = uploadId,
                    FilePath = path,
                    FilePosition = offset,
                    PartSize = Math.Min(partSize, length - offset),
                }, cancellationToken).ConfigureAwait(false));
            }

            await CompleteMultipartUploadAsync(key, uploadId, parts, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception uploadError)
        {
            // Cleanup still needs to run when the caller cancelled the upload.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30), _time);
            try
            {
                await AbortMultipartUploadAsync(key, uploadId, cleanup.Token).ConfigureAwait(false);
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException("The multipart upload failed and could not be aborted.", uploadError, cleanupError);
            }

            throw;
        }
    }

    /// <summary>Lists the current ETags of the parts in a pending multipart upload.</summary>
    public async Task<IReadOnlyList<UploadedPart>> ListMultipartPartsAsync(string key, string uploadId, CancellationToken cancellationToken)
    {
        var request = new ListPartsRequest { BucketName = Bucket, Key = key, UploadId = uploadId };
        var parts = new List<UploadedPart>();
        var marker = 0;
        while (true)
        {
            var page = await _client.ListPartsAsync(request, cancellationToken).ConfigureAwait(false);
            foreach (var part in page.Parts ?? [])
            {
                if (part.PartNumber is not > 0 || string.IsNullOrEmpty(part.ETag))
                {
                    throw new InvalidOperationException("The object store returned an incomplete multipart part.");
                }

                parts.Add(new UploadedPart(part.PartNumber.Value, part.ETag));
            }

            if (page.IsTruncated != true)
            {
                return parts;
            }

            if (page.NextPartNumberMarker is not { } next || next <= marker)
            {
                throw new InvalidOperationException("The object store returned a non-advancing multipart part marker.");
            }

            marker = next;
            request.PartNumberMarker = next.ToString(CultureInfo.InvariantCulture);
        }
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

    /// <summary>Aborts pending uploads for an exact key when initiation did not yield a recorded upload ID.</summary>
    public async Task AbortMultipartUploadsForKeyAsync(string key, CancellationToken cancellationToken)
    {
        var request = new ListMultipartUploadsRequest { BucketName = Bucket, Prefix = key };
        ListMultipartUploadsResponse page;
        do
        {
            page = await _client.ListMultipartUploadsAsync(request, cancellationToken).ConfigureAwait(false);
            foreach (var upload in page.MultipartUploads ?? [])
            {
                if (string.Equals(upload.Key, key, StringComparison.Ordinal))
                {
                    await AbortMultipartUploadAsync(key, upload.UploadId, cancellationToken).ConfigureAwait(false);
                }
            }

            request.KeyMarker = page.NextKeyMarker;
            request.UploadIdMarker = page.NextUploadIdMarker;
        }
        while (page.IsTruncated == true);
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
        _multipartInitiationClient.Dispose();
        _client.Dispose();
    }
}
