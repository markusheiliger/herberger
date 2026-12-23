using Amazon.S3;
using Herberger.Platform.Api.Management;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Uploads;
using Herberger.Platform.Storage;

namespace Herberger.Platform.Api.Uploads;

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
public sealed record UploadCompletion(Guid? ResultId, IResult? Problem);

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

    /// <summary>The smallest whole-MiB part size of at least 8 MiB that needs no more than 10,000 parts.</summary>
    public static long ChoosePartSize(long sizeBytes)
    {
        const long mebibyte = 1024 * 1024;
        var needed = (sizeBytes + MaxParts - 1) / MaxParts;
        return Math.Max(MinPartSize, (needed + mebibyte - 1) / mebibyte * mebibyte);
    }

    public async Task<(UploadSessionRow? Session, IResult? Problem)> CreateAsync(
        UploadPurpose purpose, UploadOwner owner, Guid? matchId, UploadCreateRequest request, long maxSizeBytes, CancellationToken cancellationToken)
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
        var partSize = ChoosePartSize(size);
        if (size > maxSizeBytes || partSize > MaxPartSize)
        {
            return (null, ProblemMapping.Problem(
                ProblemTypes.TooLarge,
                $"The file is larger than the limit of {maxSizeBytes / (1024.0 * 1024 * 1024):0.#} GiB. Split it into smaller files."));
        }

        var id = Ids.New(time);
        var key = purpose == UploadPurpose.Video ? $"media/{id:N}/source" : $"artifacts/{id:N}/content";
        var contentType = request.ContentType!.Trim();
        // Commit the key before contacting S3, even if the request is cancelled before S3 returns an upload ID.
        var cleanupAfter = time.GetUtcNow() + AbandonedUploadCleanup.Interval;
        await database.WriteAsync(s => new ReserveUploadCreationCommand(key, cleanupAfter).ExecuteAsync(s, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        var created = await database.WriteAsync(async s =>
        {
            // Hold the reservation lock until the new session commits; the sweeper skips locked keys.
            if (await new FinishUploadCreationCommand(key).ExecuteAsync(s, cancellationToken).ConfigureAwait(false) != 1)
            {
                throw new InvalidOperationException("The multipart upload reservation expired before the upload started.");
            }

            var s3UploadId = await objectStore.CreateMultipartUploadAsync(key, contentType, cancellationToken).ConfigureAwait(false);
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
            await new CreateUploadSessionCommand(session).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
            return session;
        }, cancellationToken).ConfigureAwait(false);
        return (created, null);
    }

    public Task<(UploadSessionRow Session, IReadOnlyList<UploadPartRow> Parts)?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        database.ReadAsync(s => new GetUploadSessionQuery(id).ExecuteAsync(s, cancellationToken), cancellationToken);

    public async Task<UploadProgressResponse> GetProgressAsync(
        UploadSessionRow session, IReadOnlyList<UploadPartRow> parts, CancellationToken cancellationToken) =>
        UploadProgressResponse.From(session, session.Status == "open"
            ? await ConfirmPartsAsync(session, parts, cancellationToken).ConfigureAwait(false)
            : parts);

    /// <summary>Streams one part into the store. Every part has the full part size except the last.</summary>
    public async Task<IResult?> PutPartAsync(UploadSessionRow session, int partNumber, HttpRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(request);
        if (session.Status != "open")
        {
            return Closed(session.Status);
        }

        if (partNumber < 1 || partNumber > session.PartCount)
        {
            return FieldErrors.ForField("partNumber", $"Use a part number from 1 to {session.PartCount}.");
        }

        var expected = session.ExpectedPartSize(partNumber);
        if (request.ContentLength != expected)
        {
            return FieldErrors.ForField("body", $"Part {partNumber} must be exactly {expected} bytes. Send the part again.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return await database.WriteAsync<IResult?>(async s =>
        {
            // Hold the session lock from before the S3 write until its ETag commits.
            var status = await new LockUploadSessionQuery(session.Id).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
            if (status != "open")
            {
                return status is null ? MissingUpload() : Closed(status);
            }

            var stored = await objectStore.UploadPartAsync(session.TargetKey, session.S3UploadId, partNumber, request.Body, expected, cancellationToken)
                .ConfigureAwait(false);
            // Once S3 acknowledges the write, record its ETag even if the caller disconnects.
            if (!await new RecordUploadPartCommand(session.Id, partNumber, stored.ETag, expected, time.GetUtcNow())
                    .ExecuteAsync(s, CancellationToken.None).ConfigureAwait(false))
            {
                throw new InvalidOperationException("An upload closed while its part was being recorded under lock.");
            }

            return null;
        }, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Completes the session and creates its record in the same transaction. Repeated completion returns the
    /// record created the first time. If the object store fails, nothing is recorded and the caller can retry.
    /// </summary>
    public async Task<UploadCompletion> CompleteAsync(
        Guid sessionId, Func<DbSession, UploadSessionRow, Guid, Task> createResult, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(createResult);
        if (await GetAsync(sessionId, cancellationToken).ConfigureAwait(false) is not var (snapshot, _))
        {
            return new UploadCompletion(null, MissingUpload());
        }

        if (snapshot.Status != "open")
        {
            return CompletionForClosedSession(snapshot);
        }

        return await database.WriteAsync(
            async s =>
            {
                if (snapshot.OwnerJobAttemptId is { } attemptId
                    && !await new LockArtifactUploadOwnerQuery(attemptId).ExecuteAsync(s, cancellationToken).ConfigureAwait(false))
                {
                    return new UploadCompletion(null, ProblemMapping.Problem(
                        ProblemTypes.Unauthenticated, "This job attempt has ended. The job credential is no longer valid."));
                }

                // Read the parts in a new statement after taking the lock, so a resend's committed ETag is visible.
                if (await new LockUploadSessionQuery(sessionId).ExecuteAsync(s, cancellationToken).ConfigureAwait(false) is null)
                {
                    return new UploadCompletion(null, MissingUpload());
                }

                var (session, parts) = (await new GetUploadSessionQuery(sessionId).ExecuteAsync(s, cancellationToken).ConfigureAwait(false))!.Value;
                if (session.Status != "open")
                {
                    return CompletionForClosedSession(session);
                }

                var confirmed = await ConfirmPartsAsync(session, parts, cancellationToken).ConfigureAwait(false);
                var received = confirmed.Select(p => p.PartNumber).ToHashSet();
                var missing = Enumerable.Range(1, session.PartCount).Where(n => !received.Contains(n)).Take(11).ToArray();
                if (missing.Length > 0)
                {
                    var listed = string.Join(", ", missing.Take(10)) + (missing.Length > 10 ? ", …" : string.Empty);
                    return new UploadCompletion(null, ProblemMapping.Problem(
                        ProblemTypes.Conflict,
                        $"Parts {listed} need to be sent or resent. Send them, then complete the upload again."));
                }

                var resultId = Ids.New(time);
                if (!await new CompleteUploadSessionCommand(session.Id, resultId, time.GetUtcNow()).ExecuteAsync(s, cancellationToken).ConfigureAwait(false))
                {
                    throw new InvalidOperationException("An upload closed while it was being completed under lock.");
                }

                await CompleteObjectAsync(session, confirmed, cancellationToken).ConfigureAwait(false);
                await createResult(s, session, resultId).ConfigureAwait(false);
                return new UploadCompletion(resultId, null);
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Aborts an open session and removes its parts. Cancelling a cancelled session succeeds.</summary>
    public async Task<IResult?> AbortAsync(UploadSessionRow session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.Status == "completed")
        {
            return Closed(session.Status);
        }

        if (await AbortAndCleanAsync(session.Id, null, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var current = await GetAsync(session.Id, cancellationToken).ConfigureAwait(false);
        return current?.Session is { Status: "completed" } completed ? Closed(completed.Status) : null;
    }

    public Task<bool> AbortAbandonedAsync(Guid sessionId, DateTimeOffset inactiveSince, CancellationToken cancellationToken) =>
        AbortAndCleanAsync(sessionId, inactiveSince, cancellationToken);

    private async Task<bool> AbortAndCleanAsync(Guid sessionId, DateTimeOffset? inactiveSince, CancellationToken cancellationToken)
    {
        var aborted = await database.WriteAsync(
            s => new AbortUploadSessionCommand(sessionId, time.GetUtcNow(), inactiveSince).ExecuteAsync(s, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        if (aborted is null)
        {
            return false;
        }

        await objectStore.AbortMultipartUploadAsync(aborted.TargetKey, aborted.S3UploadId, cancellationToken).ConfigureAwait(false);
        // A previous completion may have reached S3 before its database transaction rolled back.
        await objectStore.DeleteAsync(aborted.TargetKey, cancellationToken).ConfigureAwait(false);
        await database.WriteAsync(
            s => new FinishUploadCleanupCommand(sessionId).ExecuteAsync(s, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task<IReadOnlyList<UploadPartRow>> ConfirmPartsAsync(
        UploadSessionRow session, IReadOnlyList<UploadPartRow> parts, CancellationToken cancellationToken)
    {
        var recorded = parts.Where(p => p.SizeBytes == session.ExpectedPartSize(p.PartNumber)).ToArray();
        if (recorded.Length == 0)
        {
            return recorded;
        }

        try
        {
            // A replacement may reach S3 even when its database transaction rolls back.
            var stored = await objectStore.ListMultipartPartsAsync(session.TargetKey, session.S3UploadId, cancellationToken).ConfigureAwait(false);
            var etags = stored.ToDictionary(p => p.PartNumber, p => p.ETag.Trim('"'));
            return [.. recorded.Where(p => etags.TryGetValue(p.PartNumber, out var etag)
                && string.Equals(p.Etag.Trim('"'), etag, StringComparison.Ordinal))];
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode == "NoSuchUpload")
        {
            // Completion can also reach S3 before its database transaction commits.
            if (await objectStore.GetInfoAsync(session.TargetKey, cancellationToken).ConfigureAwait(false) is null)
            {
                throw;
            }

            return recorded;
        }
    }

    private async Task CompleteObjectAsync(UploadSessionRow session, IReadOnlyList<UploadPartRow> parts, CancellationToken cancellationToken)
    {
        try
        {
            await objectStore.CompleteMultipartUploadAsync(
                session.TargetKey, session.S3UploadId, parts.Select(p => new UploadedPart(p.PartNumber, p.Etag)), cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode == "NoSuchUpload")
        {
            // An earlier attempt may have completed the multipart upload without recording it; then the object is in place.
            if (await objectStore.GetInfoAsync(session.TargetKey, cancellationToken).ConfigureAwait(false) is null)
            {
                throw;
            }
        }
    }

    private static UploadCompletion CompletionForClosedSession(UploadSessionRow session) =>
        session.Status == "completed" ? new UploadCompletion(session.ResultId, null) : new UploadCompletion(null, Closed(session.Status));

    private static IResult MissingUpload() => ProblemMapping.Problem(ProblemTypes.NotFound, "This upload doesn't exist. Start a new upload.");

    private static IResult Closed(string status) => ProblemMapping.Problem(
        ProblemTypes.Conflict,
        status == "completed"
            ? "This upload is already complete. Nothing more needs to be sent."
            : "This upload was cancelled or expired after 24 hours without activity. Start a new upload.");
}
