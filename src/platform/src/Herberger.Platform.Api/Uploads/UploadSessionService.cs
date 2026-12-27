using System.Globalization;
using Amazon.S3;
using Herberger.Platform.Api.Authorization;
using Herberger.Platform.Api.Management;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
using Herberger.Platform.Persistence.Uploads;
using Herberger.Platform.Storage;
using Microsoft.AspNetCore.Http.Features;

namespace Herberger.Platform.Api.Uploads;

public delegate Task<bool> UploadWriteAuthorization(DbSession session, UploadSessionRow upload);

public enum UploadPurpose
{
    Video,
    Artifact,
}

/// <summary>Who owns an upload session: a member (video) or a job attempt (artifact). Exactly one is set.</summary>
public sealed record UploadOwner(Guid? MemberId, Guid? JobAttemptId);

/// <summary><c>{ fileName, sizeBytes, contentType }</c> (contracts/http-conventions.md § Upload sessions).</summary>
public sealed record UploadCreateRequest(string? FileName, long? SizeBytes, string? ContentType);

public sealed record UploadCreatedResponse(Guid UploadId, long PartSizeBytes, int PartCount);

public sealed record UploadProgressResponse(Guid UploadId, string Status, long PartSizeBytes, int PartCount, IReadOnlyList<int> ReceivedParts)
{
    public static UploadProgressResponse From(UploadSessionRow session, IReadOnlyList<UploadPartRow> parts)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(parts);
        return new(session.Id, session.Status, session.PartSize, session.PartCount, [.. parts.Select(p => p.PartNumber)]);
    }
}

/// <summary>The record a completed upload produced, or the problem that stopped completion.</summary>
public sealed record UploadCompletion(Guid? ResultId, IResult? Problem, bool AccessLost = false, UploadProgressResponse? Progress = null);

/// <summary>
/// Resumable uploads (research R5): numbered parts of 8–64 MiB stream straight into an S3 multipart upload, so
/// the Platform never buffers a whole file; re-sending a part replaces it; media becomes visible only when the
/// session completes, and completing twice returns the same result. Owner checks are the caller's job.
/// </summary>
public sealed class UploadSessionService(PlatformDatabase database, ObjectStore objectStore, TimeProvider time)
{
    public const long MinPartSize = 8L * 1024 * 1024;
    public const long MaxPartSize = 64L * 1024 * 1024;
    public const int MaxParts = 10_000;
    public const int FileNameMaxLength = 255;
    public static readonly TimeSpan CreationCleanupDelay = TimeSpan.FromMinutes(5);

    /// <summary>The smallest whole-MiB part size of at least 8 MiB that needs no more than 10,000 parts.</summary>
    public static long ChoosePartSize(long sizeBytes)
    {
        const long mebibyte = 1024 * 1024;
        var needed = (sizeBytes + MaxParts - 1) / MaxParts;
        return Math.Max(MinPartSize, (needed + mebibyte - 1) / mebibyte * mebibyte);
    }

    public async Task<(UploadSessionRow? Session, IResult? Problem)> CreateAsync(
        UploadPurpose purpose, UploadOwner owner, Guid? matchId, UploadCreateRequest request, long maxSizeBytes, CancellationToken cancellationToken,
        UploadWriteAuthorization? authorizeWrite = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(request);
        var invalid = FieldErrors.From(
            ("fileName", TextRules.RequireLength(request.FileName, 1, FileNameMaxLength, "The file name")),
            ("sizeBytes", request.SizeBytes is null or < 1 ? DomainError.Validation("Send the file size in bytes.") : null),
            ("contentType", string.IsNullOrWhiteSpace(request.ContentType) ? DomainError.Validation("Send the file's content type.") : null));
        if (invalid is not null)
        {
            return (null, invalid);
        }

        var size = request.SizeBytes!.Value;
        var limit = Math.Min(maxSizeBytes, MaxPartSize * MaxParts);
        if (size > limit)
        {
            var nextStep = purpose == UploadPurpose.Video
                ? "Split the video into smaller files and upload them separately."
                : "Generate a smaller artifact of the same kind and upload it as a single file. If that is not possible, report the job as failed.";
            return (null, ProblemMapping.Problem(
                ProblemTypes.TooLarge,
                string.Create(CultureInfo.InvariantCulture, $"The file is larger than the limit of {limit:N0} {(limit == 1 ? "byte" : "bytes")}. {nextStep}")));
        }

        var partSize = ChoosePartSize(size);
        var id = Ids.New(time);
        var key = purpose == UploadPurpose.Video ? $"media/{id:N}/source" : $"artifacts/{id:N}/content";
        var contentType = request.ContentType!.Trim();
        await database.WriteAsync(s => UploadCreationQueue.AddAsync(s, key, time.GetUtcNow() + CreationCleanupDelay, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        return await database.WriteAsync<(UploadSessionRow?, IResult?)>(async s =>
        {
            if (await UploadCreationQueue.LockAsync(s, key, cancellationToken).ConfigureAwait(false) is null)
            {
                throw new InvalidOperationException("The multipart creation intent expired before storage initiation.");
            }

            var s3UploadId = await WithStorageDeadlineAsync(
                ct => objectStore.CreateMultipartUploadAsync(key, contentType, ct), "Multipart creation", cancellationToken)
                .ConfigureAwait(false);
            var now = time.GetUtcNow();
            var session = new UploadSessionRow
            {
                Id = id,
                Purpose = EnumText.ToText(purpose),
                OwnerMemberId = owner.MemberId,
                OwnerJobAttemptId = owner.JobAttemptId,
                MatchId = matchId,
                FileName = request.FileName!.Trim(),
                ContentType = contentType,
                TargetKey = key,
                S3UploadId = s3UploadId,
                DeclaredSize = size,
                PartSize = partSize,
                PartCount = (int)((size + partSize - 1) / partSize),
                Status = "open",
                CreatedAt = now,
                LastActivityAt = now,
            };
            if (await WriteDenialAsync(s, session, authorizeWrite, cancellationToken).ConfigureAwait(false) is { } denial)
            {
                return (null, denial);
            }

            await new CreateUploadSessionCommand(session).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
            await UploadCreationQueue.RescheduleAsync(s, key, null, cancellationToken).ConfigureAwait(false);
            return (session, null);
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<(UploadSessionRow Session, IReadOnlyList<UploadPartRow> Parts)?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        database.ReadAsync(s => new GetUploadSessionQuery(id).ExecuteAsync(s, cancellationToken), cancellationToken);

    /// <summary>Streams one part into the store. Every part has the full part size except the last.</summary>
    public async Task<IResult?> PutPartAsync(
        UploadSessionRow session, int partNumber, HttpRequest request, CancellationToken cancellationToken,
        UploadWriteAuthorization? authorizeWrite = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(request);
        return await database.WriteAsync<IResult?>(async s =>
        {
            var status = await new LockUploadSessionQuery(session.Id).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
            if (status != "open")
            {
                return await WriteDenialAsync(s, session, authorizeWrite, cancellationToken).ConfigureAwait(false) ?? Closed(status);
            }

            if (partNumber < 1 || partNumber > session.PartCount)
            {
                return await WriteDenialAsync(s, session, authorizeWrite, cancellationToken).ConfigureAwait(false)
                    ?? FieldErrors.ForField("partNumber", $"Use a part number from 1 to {session.PartCount}.");
            }

            var expected = session.ExpectedPartSize(partNumber);
            if (request.ContentLength != expected)
            {
                return await WriteDenialAsync(s, session, authorizeWrite, cancellationToken).ConfigureAwait(false)
                    ?? FieldErrors.ForField("body", $"Part {partNumber} must be exactly {expected} bytes. Send the part again.");
            }

            if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodySize)
            {
                bodySize.MaxRequestBodySize = expected;
            }

            UploadedPart? stored;
            var assembled = false;
            try
            {
                try
                {
                    stored = await objectStore.StreamPartAsync(session.TargetKey, session.S3UploadId, partNumber, request.Body, expected, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (AmazonS3Exception ex) when (ex.ErrorCode == "NoSuchUpload")
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    stored = null;
                    assembled = await HasAssembledObjectAsync(session, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                var failure = StorageRequestException.Sanitize("Multipart part write", ex, cancellationToken);
                if (failure is StorageRequestException { Outage: not null }
                    && await WriteDenialAsync(s, session, authorizeWrite, cancellationToken).ConfigureAwait(false) is { } denied)
                {
                    return denied;
                }

                throw failure;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (await WriteDenialAsync(s, session, authorizeWrite, cancellationToken).ConfigureAwait(false) is { } denial)
            {
                return denial;
            }

            if (stored is null)
            {
                return assembled
                    ? ProblemMapping.Problem(ProblemTypes.Conflict, "The file is already assembled. Complete this upload without sending more parts.")
                    : MultipartLost();
            }

            return await new RecordUploadPartCommand(session.Id, partNumber, stored.ETag, expected, time.GetUtcNow())
                .ExecuteAsync(s, cancellationToken).ConfigureAwait(false)
                ? null : Closed("aborted");
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Completes the session and creates its record in the same transaction. Repeated completion returns the
    /// record created the first time. If the object store fails, nothing is recorded and the caller can retry.
    /// </summary>
    public Task<UploadCompletion> CompleteAsync(
        Guid sessionId, Func<DbSession, UploadSessionRow, Guid, Task> createResult, CancellationToken cancellationToken,
        UploadWriteAuthorization? authorizeResult = null)
    {
        ArgumentNullException.ThrowIfNull(createResult);
        return database.WriteAsync(s => CompleteCoreAsync(s, sessionId, createResult, authorizeResult, cancellationToken), cancellationToken);
    }

    private async Task<UploadCompletion> CompleteCoreAsync(
        DbSession transaction, Guid sessionId, Func<DbSession, UploadSessionRow, Guid, Task> createResult,
        UploadWriteAuthorization? authorizeResult, CancellationToken cancellationToken)
    {
        await new LockUploadSessionQuery(sessionId).ExecuteAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (await new GetUploadSessionQuery(sessionId).ExecuteAsync(transaction, cancellationToken).ConfigureAwait(false) is not var (session, parts))
        {
            return new UploadCompletion(null, ProblemMapping.Problem(ProblemTypes.NotFound, "This upload doesn't exist. Start a new upload."));
        }

        if (session.Status != "open")
        {
            if (!await CanWriteAsync(transaction, session, cancellationToken).ConfigureAwait(false))
            {
                return new UploadCompletion(null, Denials.InactiveJobClaim());
            }

            if (authorizeResult is not null && !await authorizeResult(transaction, session).ConfigureAwait(false))
            {
                return new UploadCompletion(null, null, AccessLost: true);
            }

            return session.Status == "completed" ? Completed(session, parts) : new UploadCompletion(null, Closed(session.Status));
        }

        var received = parts.Where(p => p.SizeBytes == session.ExpectedPartSize(p.PartNumber)).Select(p => p.PartNumber).ToHashSet();
        var missing = Enumerable.Range(1, session.PartCount)
            .Where(n => !received.Contains(n))
            .ToArray();
        int[] changed;
        bool lost;
        try
        {
            (changed, lost) = await WithStorageDeadlineAsync(
                ct => ReconcileAndCompleteAsync(session, parts, missing.Length > 0, ct), "Multipart completion reconciliation",
                cancellationToken).ConfigureAwait(false);
        }
        catch (StorageRequestException ex) when (ex.BucketUnavailable)
        {
            if (await CheckPublicationAccessAsync().ConfigureAwait(false) is { } denied)
            {
                return denied;
            }

            throw;
        }

        if (await CheckPublicationAccessAsync().ConfigureAwait(false) is { } denial)
        {
            return denial;
        }

        if (lost)
        {
            return new UploadCompletion(null, MultipartLost());
        }

        if (missing.Length > 0)
        {
            return new UploadCompletion(null, ProblemMapping.Problem(
                ProblemTypes.Conflict,
                $"Parts {ListPartNumbers(missing)} haven't arrived. Send them, then complete the upload again."));
        }

        if (changed.Length > 0)
        {
            return new UploadCompletion(null, ProblemMapping.Problem(
                ProblemTypes.Conflict,
                $"Parts {ListPartNumbers(changed)} no longer match the recorded upload. Resend them, then complete the upload again."));
        }

        var resultId = Ids.New(time);
        if (!await new CompleteUploadSessionCommand(session.Id, resultId, time.GetUtcNow()).ExecuteAsync(transaction, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("A locked open upload changed unexpectedly.");
        }

        await createResult(transaction, session, resultId).ConfigureAwait(false);
        return Completed(session with { Status = "completed", ResultId = resultId }, parts);

        async Task<UploadCompletion?> CheckPublicationAccessAsync()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!await CanWriteAsync(transaction, session, cancellationToken).ConfigureAwait(false))
            {
                return new UploadCompletion(null, Denials.InactiveJobClaim());
            }

            if (authorizeResult is null || await authorizeResult(transaction, session).ConfigureAwait(false))
            {
                return null;
            }

            // S3 may already hold the object. Leave it to the durable upload cleanup queue.
            if (!await new AbortUploadSessionCommand(session.Id, time.GetUtcNow()).ExecuteAsync(transaction, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException("A locked open upload changed unexpectedly.");
            }

            return new UploadCompletion(null, null, AccessLost: true);
        }
    }

    private static UploadCompletion Completed(UploadSessionRow session, IReadOnlyList<UploadPartRow> parts) =>
        new(session.ResultId, null, Progress: session.OwnerJobAttemptId is null ? null : UploadProgressResponse.From(session, parts));

    private async Task<T> WithStorageDeadlineAsync<T>(
        Func<CancellationToken, Task<T>> operation, string context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Let in-flight storage work settle even if the caller cancels, before releasing the transaction to cleanup.
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2), time);
        try
        {
            return await operation(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            throw StorageRequestException.Sanitize(context, new TimeoutException(), cancellationToken);
        }
        catch (Exception ex)
        {
            throw StorageRequestException.Sanitize(context, ex, cancellationToken);
        }
    }

    private async Task<(int[] Changed, bool Lost)> ReconcileAndCompleteAsync(
        UploadSessionRow session, IReadOnlyList<UploadPartRow> parts, bool missingParts, CancellationToken cancellationToken)
    {
        try
        {
            // A failed database write can leave S3 holding a replacement for the recorded part.
            var stored = await objectStore.ListMultipartPartEtagsAsync(session.TargetKey, session.S3UploadId, cancellationToken)
                .ConfigureAwait(false);
            if (missingParts)
            {
                return ([], false);
            }

            var changed = parts.Where(p => !stored.TryGetValue(p.PartNumber, out var etag)
                    || !string.Equals(p.Etag.Trim('"'), etag.Trim('"'), StringComparison.Ordinal))
                .Select(p => p.PartNumber)
                .ToArray();
            if (changed.Length > 0)
            {
                return (changed, false);
            }

            await objectStore.CompleteMultipartUploadAsync(
                session.TargetKey, session.S3UploadId, parts.Select(p => new UploadedPart(p.PartNumber, p.Etag)), cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode == "NoSuchUpload")
        {
            // An earlier attempt may have completed the multipart upload without recording it; then the object is in place.
            return ([], missingParts || !await HasAssembledObjectAsync(session, cancellationToken).ConfigureAwait(false));
        }

        return ([], false);
    }

    private async Task<bool> HasAssembledObjectAsync(UploadSessionRow session, CancellationToken cancellationToken) =>
        (await objectStore.GetInfoAsync(session.TargetKey, cancellationToken).ConfigureAwait(false))?.SizeBytes == session.DeclaredSize;

    /// <summary>Aborts an open session and removes its parts. Cancelling a cancelled session succeeds.</summary>
    public Task<IResult?> AbortAsync(UploadSessionRow session, CancellationToken cancellationToken, UploadWriteAuthorization? authorizeWrite = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        return database.WriteAsync<IResult?>(async s =>
        {
            var status = await new LockUploadSessionQuery(session.Id).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
            if (await WriteDenialAsync(s, session, authorizeWrite, cancellationToken).ConfigureAwait(false) is { } denial)
            {
                return denial;
            }

            if (status == "completed")
            {
                return Closed(status);
            }

            await new AbortUploadSessionCommand(session.Id, time.GetUtcNow()).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
            return null;
        }, cancellationToken);
    }

    private async Task<IResult?> WriteDenialAsync(
        DbSession session, UploadSessionRow upload, UploadWriteAuthorization? authorizeWrite, CancellationToken cancellationToken)
    {
        if (!await CanWriteAsync(session, upload, cancellationToken).ConfigureAwait(false))
        {
            return Denials.InactiveJobClaim();
        }

        return authorizeWrite is not null && !await authorizeWrite(session, upload).ConfigureAwait(false) ? Denials.OutOfScope() : null;
    }

    private async Task<bool> CanWriteAsync(DbSession session, UploadSessionRow upload, CancellationToken cancellationToken)
    {
        if (upload.OwnerJobAttemptId is not { } attemptId)
        {
            return true;
        }

        var current = await new LockActiveJobAttemptQuery(attemptId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        return current is { EndedAt: null } && time.GetUtcNow() < current.ClaimExpiresAt;
    }

    private static string ListPartNumbers(int[] parts) =>
        string.Join(", ", parts.Take(10)) + (parts.Length > 10 ? ", …" : string.Empty);

    private static IResult MultipartLost() => ProblemMapping.Problem(
        ProblemTypes.Conflict, "The stored parts for this upload are no longer available. Start a new upload.");

    private static IResult Closed(string? status) => ProblemMapping.Problem(
        ProblemTypes.Conflict,
        status == "completed"
            ? "This upload is already complete. Nothing more needs to be sent."
            : "This upload was cancelled or expired after 24 hours without activity. Start a new upload.");
}
