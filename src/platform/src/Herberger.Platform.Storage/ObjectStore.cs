using System.Globalization;
using System.Net;
using System.Xml;
using System.Xml.Linq;
using Amazon.Runtime;
using Amazon.Runtime.Internal;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;
using OpenTelemetry;

namespace Herberger.Platform.Storage;

/// <summary>One stored part of a multipart upload.</summary>
public sealed record UploadedPart(int PartNumber, string ETag);

/// <summary>Metadata of a stored object.</summary>
public sealed record ObjectInfo(long SizeBytes, string? ContentType, string? ETag);

/// <summary>The configured media bucket could not be found.</summary>
public sealed class ObjectStoreBucketUnavailableException() : IOException("The configured object-store bucket is unavailable.");

/// <summary>
/// The private media store over AWSSDK.S3 with path-style addressing, so RustFS or any S3-compatible store
/// works (research R5, R6, R8). Object keys never leave the Platform.
/// </summary>
public sealed class ObjectStore : IDisposable
{
    private const long RenditionPartSize = 64L * 1024 * 1024;
    /// <summary>Lifetime of internal presigned reads used by the media proxy and inspection (research R6).</summary>
    public static readonly TimeSpan PresignedReadLifetime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan _bucketBootstrapBudget = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan _writeAttemptBudget = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan _rangeReadBudget = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _metadataReadBudget = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _readinessBudget = TimeSpan.FromSeconds(3);

    private readonly AmazonS3Client _client;
    private readonly HttpClient _partClient;
    private readonly Func<IAmazonS3, GetPreSignedUrlRequest, Task<string>> _presign;
    private readonly ObjectStoreOptions _options;
    private readonly TimeProvider _time;

    // Streaming uploads skip payload hashing, which the SDK only permits over HTTPS (TLS protects integrity there).
    private readonly bool _unsignedPayloads;

    public ObjectStore(IOptions<ObjectStoreOptions> options, TimeProvider time, HttpClientFactory? httpClientFactory = null)
        : this(options, time, httpClientFactory, static (client, request) => client.GetPreSignedURLAsync(request))
    {
    }

    internal ObjectStore(IOptions<ObjectStoreOptions> options, TimeProvider time, HttpClientFactory? httpClientFactory,
        Func<IAmazonS3, GetPreSignedUrlRequest, Task<string>> presign)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _time = time;
        _presign = presign;
        var endpoint = _options.Endpoint ?? throw new InvalidOperationException("The object-store endpoint is not configured.");
        var config = new AmazonS3Config
        {
            ServiceURL = endpoint.ToString(),
            ForcePathStyle = true,
            AuthenticationRegion = _options.Region,
            UseHttp = endpoint.Scheme == Uri.UriSchemeHttp,
            HttpClientFactory = httpClientFactory,
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        };
        _unsignedPayloads = endpoint.Scheme == Uri.UriSchemeHttps;
        _client = new PrivateS3Client(new BasicAWSCredentials(_options.AccessKey, _options.SecretKey), config);
        _partClient = httpClientFactory?.CreateHttpClient(config) ?? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false });
    }

    public string Bucket => _options.Bucket;

    public static bool IsBucketUnavailable(Exception exception) =>
        exception is ObjectStoreBucketUnavailableException or AmazonS3Exception { ErrorCode: "NoSuchBucket" };

    /// <summary>Creates the media bucket and verifies its privacy within a single storage deadline.</summary>
    public Task EnsurePrivateBucketAsync(CancellationToken cancellationToken) =>
        StorageDeadline.RunAsync(EnsurePrivateBucketCoreAsync, _bucketBootstrapBudget, _time, cancellationToken);

    private async Task EnsurePrivateBucketCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _client.PutBucketAsync(new PutBucketRequest { BucketName = Bucket }, cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode == "BucketAlreadyOwnedByYou")
        {
        }

        await _client.PutPublicAccessBlockAsync(new PutPublicAccessBlockRequest
        {
            BucketName = Bucket,
            PublicAccessBlockConfiguration = new PublicAccessBlockConfiguration
            {
                BlockPublicAcls = true,
                IgnorePublicAcls = true,
                BlockPublicPolicy = true,
                RestrictPublicBuckets = true,
            },
        }, cancellationToken).ConfigureAwait(false);

        var response = await _client.GetPublicAccessBlockAsync(
            new GetPublicAccessBlockRequest { BucketName = Bucket }, cancellationToken).ConfigureAwait(false);
        if (response.PublicAccessBlockConfiguration is not
            { BlockPublicAcls: true, IgnorePublicAcls: true, BlockPublicPolicy: true, RestrictPublicBuckets: true })
        {
            throw new InvalidOperationException("The object store did not confirm all public-access protections for the media bucket.");
        }

        try
        {
            await _client.DeleteBucketPolicyAsync(new DeleteBucketPolicyRequest { BucketName = Bucket }, cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode == "NoSuchBucketPolicy")
        {
        }
    }

    /// <summary>Checks that the bucket is reachable, for readiness.</summary>
    public Task ProbeAvailabilityAsync(CancellationToken cancellationToken) =>
        StorageDeadline.RunAsync(ct => _client.GetBucketLocationAsync(new GetBucketLocationRequest { BucketName = Bucket }, ct),
            _readinessBudget, _time, cancellationToken);

    public async Task<string> CreateMultipartUploadAsync(string key, string contentType, CancellationToken cancellationToken)
    {
        var response = await _client.InitiateMultipartUploadAsync(
            new InitiateMultipartUploadRequest { BucketName = Bucket, Key = key, ContentType = contentType },
            cancellationToken).ConfigureAwait(false);
        return response.UploadId;
    }

    /// <summary>
    /// Streams an incoming part into a private S3 request without staging or replaying the caller's body.
    /// </summary>
    public Task<UploadedPart> StreamPartAsync(
        string key, string uploadId, int partNumber, Stream content, long length, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        return StorageDeadline.RunAsync(async ct =>
        {
            // Sign the exact multipart operation, not the forward-only payload. The signed URL never leaves the Platform.
            var signing = new GetPreSignedUrlRequest
            {
                BucketName = Bucket,
                Key = key,
                Verb = HttpVerb.PUT,
                Expires = DateTime.UtcNow.Add(_writeAttemptBudget + PresignedReadLifetime),
                Protocol = _unsignedPayloads ? Protocol.HTTPS : Protocol.HTTP,
            };
            signing.Parameters.Add("uploadId", uploadId);
            signing.Parameters.Add("partNumber", partNumber.ToString(CultureInfo.InvariantCulture));
            var signedUrl = await _client.GetPreSignedURLAsync(signing).ConfigureAwait(false);

            using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(signedUrl))
            {
                Content = new PartContent(content, length),
            };
            using var suppression = SuppressInstrumentationScope.Begin();
            using var response = await _partClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw await PartFailureAsync(response, ct).ConfigureAwait(false);
            }

            var etag = response.Headers.ETag?.ToString()
                ?? throw new InvalidDataException("The object store did not return an ETag for the uploaded part.");
            return new UploadedPart(partNumber, etag);
        }, _writeAttemptBudget, _time, cancellationToken);
    }

    private static async Task<AmazonS3Exception> PartFailureAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var failure = new AmazonS3Exception("The object store rejected a multipart part.") { StatusCode = response.StatusCode };
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var reader = XmlReader.Create(body, new XmlReaderSettings { Async = true, MaxCharactersInDocument = 16_384 });
            var error = await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken).ConfigureAwait(false);
            failure.ErrorCode = error.Root?.Element("Code")?.Value;
            return failure;
        }
        catch (XmlException ex)
        {
            return new AmazonS3Exception("The object store returned a non-S3 multipart error response.", ex) { StatusCode = response.StatusCode };
        }
    }

    private sealed class PartContent(Stream source, long length) : HttpContent
    {
        private int _started;

        protected override bool TryComputeLength(out long computedLength)
        {
            computedLength = length;
            return true;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _started, 1) != 0)
            {
                throw new InvalidOperationException("The incoming multipart body cannot be replayed.");
            }

            return source.CopyToAsync(stream, cancellationToken);
        }
    }

    private async Task<UploadedPart> UploadSeekablePartAsync(
        string key, string uploadId, int partNumber, Stream content, long length, CancellationToken cancellationToken)
    {
        var response = await StorageDeadline.RunAsync(ct => _client.UploadPartAsync(
            new UploadPartRequest
            {
                BucketName = Bucket,
                Key = key,
                UploadId = uploadId,
                PartNumber = partNumber,
                InputStream = content,
                PartSize = length,
                DisablePayloadSigning = _unsignedPayloads,
                UseChunkEncoding = false,
            },
            ct), _writeAttemptBudget, _time, cancellationToken).ConfigureAwait(false);
        return new UploadedPart(partNumber, response.ETag);
    }

    public async Task<IReadOnlyDictionary<int, string>> ListMultipartPartEtagsAsync(
        string key, string uploadId, CancellationToken cancellationToken)
    {
        var etags = new Dictionary<int, string>();
        var listing = _client.Paginators.ListParts(new ListPartsRequest { BucketName = Bucket, Key = key, UploadId = uploadId });
        await foreach (var part in listing.Parts.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (part.PartNumber is not int number || string.IsNullOrEmpty(part.ETag))
            {
                throw new InvalidDataException("The object store returned a multipart part without a number or ETag.");
            }

            etags.Add(number, part.ETag);
        }

        return etags;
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

    /// <summary>Aborts the upload or confirms it no longer exists; other storage failures propagate.</summary>
    public async Task AbortMultipartUploadAsync(string key, string uploadId, CancellationToken cancellationToken)
    {
        try
        {
            await _client.AbortMultipartUploadAsync(
                new AbortMultipartUploadRequest { BucketName = Bucket, Key = key, UploadId = uploadId },
                cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode == "NoSuchUpload")
        {
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Aborts one page of incomplete uploads for the exact key, leaving completed objects intact.</summary>
    public async Task<bool> AbortMultipartCreationsAsync(string key, CancellationToken cancellationToken)
    {
        var page = await _client.ListMultipartUploadsAsync(
            new ListMultipartUploadsRequest { BucketName = Bucket, Prefix = key, MaxUploads = 20 },
            cancellationToken).ConfigureAwait(false);
        foreach (var upload in page.MultipartUploads ?? [])
        {
            if (string.Equals(upload.Key, key, StringComparison.Ordinal))
            {
                await AbortMultipartUploadAsync(key, upload.UploadId, cancellationToken).ConfigureAwait(false);
            }
        }

        return page.IsTruncated != true;
    }

    /// <summary>Lifetime of presigned reads used by inspection and preparation, which read the file for longer.</summary>
    public static readonly TimeSpan ProcessingReadLifetime = TimeSpan.FromHours(1);

    /// <summary>
    /// A presigned GET (or HEAD) for the internal network only; it is never returned to callers. The expiry uses the
    /// real clock, because the object store checks it against its own clock.
    /// </summary>
    public Task<string> GetPresignedReadUrlAsync(string key, TimeSpan? lifetime = null, bool head = false) =>
        _presign(_client, new GetPreSignedUrlRequest
        {
            BucketName = Bucket,
            Key = key,
            Verb = head ? HttpVerb.HEAD : HttpVerb.GET,
            Expires = DateTime.UtcNow.Add(lifetime ?? PresignedReadLifetime),
            Protocol = _options.Endpoint!.Scheme == Uri.UriSchemeHttp ? Protocol.HTTP : Protocol.HTTPS,
        });

    /// <summary>Reads metadata within a storage deadline, returning null only if the object is missing.</summary>
    public async Task<ObjectInfo?> GetInfoAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            var response = await StorageDeadline.RunAsync(ct => _client.GetObjectMetadataAsync(
                new GetObjectMetadataRequest { BucketName = Bucket, Key = key }, ct),
                _metadataReadBudget, _time, cancellationToken).ConfigureAwait(false);
            return new ObjectInfo(response.ContentLength, response.Headers.ContentType, response.ETag);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound && !IsBucketUnavailable(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ex.ErrorCode != "NoSuchKey")
            {
                // HEAD can return a bare 404 for either a missing key or a missing bucket.
                try
                {
                    await ProbeAvailabilityAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (AmazonS3Exception bucketError) when (bucketError.StatusCode == HttpStatusCode.NotFound)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new ObjectStoreBucketUnavailableException();
                }
            }

            return null;
        }
    }

    /// <summary>Reads at most the supplied buffer's length from the beginning of a private object.</summary>
    public Task<int> ReadPrefixAsync(string key, Memory<byte> buffer, CancellationToken cancellationToken) =>
        ReadRangeAsync(key, 0, buffer, cancellationToken);

    /// <summary>Reads at most the supplied buffer's length starting at the given offset in a private object.</summary>
    public Task<int> ReadRangeAsync(string key, long offset, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfZero(buffer.Length);
        return StorageDeadline.RunAsync(async ct =>
        {
            using var response = await _client.GetObjectAsync(
                new GetObjectRequest { BucketName = Bucket, Key = key, ByteRange = new ByteRange(offset, checked(offset + buffer.Length - 1)) },
                ct).ConfigureAwait(false);
            var length = (int)Math.Min(buffer.Length, response.ContentLength);
            await response.ResponseStream.ReadExactlyAsync(buffer[..length], ct).ConfigureAwait(false);
            return length;
        }, _rangeReadBudget, _time, cancellationToken);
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

    public static bool RequiresMultipartRendition(long length) => length > RenditionPartSize;

    /// <summary>Stores a prepared, seekable rendition with a separate deadline for each S3 write.</summary>
    public async Task PutRenditionAsync(string key, Stream content, string contentType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!content.CanSeek)
        {
            throw new ArgumentException("The prepared rendition must be seekable.", nameof(content));
        }

        var length = content.Length;
        content.Position = 0;
        if (!RequiresMultipartRendition(length))
        {
            await StorageDeadline.RunAsync(ct => PutAsync(key, content, contentType, ct),
                _writeAttemptBudget, _time, cancellationToken).ConfigureAwait(false);
            return;
        }

        var upload = await StorageDeadline.RunAsync(ct => CreateMultipartUploadAsync(key, contentType, ct),
            _writeAttemptBudget, _time, cancellationToken).ConfigureAwait(false);
        try
        {
            var parts = new List<UploadedPart>();
            for (var offset = 0L; offset < length; offset += RenditionPartSize)
            {
                content.Position = offset;
                parts.Add(await UploadSeekablePartAsync(key, upload, parts.Count + 1, content, Math.Min(RenditionPartSize, length - offset),
                    cancellationToken).ConfigureAwait(false));
            }

            await StorageDeadline.RunAsync(ct => CompleteMultipartUploadAsync(key, upload, parts, ct),
                _writeAttemptBudget, _time, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception uploadError)
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                await AbortMultipartUploadAsync(key, upload, cleanup.Token).ConfigureAwait(false);
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException("The rendition upload failed and its parts could not be discarded.", uploadError, cleanupError);
            }

            throw;
        }
    }

    /// <summary>Deletes an object; deleting a missing object succeeds.</summary>
    public Task DeleteAsync(string key, CancellationToken cancellationToken) =>
        _client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = Bucket, Key = key }, cancellationToken);

    public void Dispose()
    {
        _partClient.Dispose();
        _client.Dispose();
    }

    private sealed class PrivateS3Client(AWSCredentials credentials, AmazonS3Config config) : AmazonS3Client(credentials, config)
    {
        protected override void CustomizeRuntimePipeline(RuntimePipeline pipeline)
        {
            base.CustomizeRuntimePipeline(pipeline);
            pipeline.AddHandlerBefore<HttpHandler<HttpContent>>(new SuppressObjectRequestInstrumentation());
        }
    }

    private sealed class SuppressObjectRequestInstrumentation : PipelineHandler
    {
        public override async Task<T> InvokeAsync<T>(IExecutionContext executionContext)
        {
            // Path-style S3 URLs contain private keys. Suppress HTTP spans on each SDK attempt, not the surrounding operation.
            using var suppression = SuppressInstrumentationScope.Begin();
            return await base.InvokeAsync<T>(executionContext).ConfigureAwait(false);
        }
    }
}
