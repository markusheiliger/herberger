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
        var effectiveLimit = Math.Min(maxSizeBytes, MaxPartSize * MaxParts);
        if (size > effectiveLimit)
        {
            return (null, ProblemMapping.Problem(
                ProblemTypes.TooLarge,
                $"The file is larger than the limit of {effectiveLimit / (1024.0 * 1024 * 1024):0.#} GiB. Split it into smaller files."));
        }

        var partSize = ChoosePartSize(size);
        var id = Ids.New(time);
        var key = purpose == UploadPurpose.Video ? $"media/{id:N}/source" : $"artifacts/{id:N}/content";
        var contentType = request.ContentType!.Trim();
        var creation = new UploadCreation(id, key);
        await database.WriteAsync(s => creation.InsertAsync(s, time.GetUtcNow(), cancellationToken), cancellationToken).ConfigureAwait(false);
        return await database.WriteAsync<(UploadSessionRow?, IResult?)>(async s =>
        {
            if (await UploadCreation.LockAsync(s, id, cancellationToken).ConfigureAwait(false) is null)
            {
                throw new InvalidOperationException($"Upload creation {id} is no longer reserved.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            var s3UploadId = await objectStore.CreateMultipartUploadAsync(key, contentType, CancellationToken.None).ConfigureAwait(false);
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
                CreatedAt = time.GetUtcNow(),
                LastActivityAt = time.GetUtcNow(),
            };
            await new CreateUploadSessionCommand(session).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
            await UploadCreation.DeleteAsync(s, id, cancellationToken).ConfigureAwait(false);
            return (session, null);
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<(UploadSessionRow Session, IReadOnlyList<UploadPartRow> Parts)?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        database.ReadAsync(s => new GetUploadSessionQuery(id).ExecuteAsync(s, cancellationToken), cancellationToken);

    /// <summary>Streams one part into the store. Every part has the full part size except the last.</summary>
    public async Task<IResult?> PutPartAsync(UploadSessionRow session, int partNumber, HttpRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(request);
        if (session.Status != "open")
        {
            return Closed(session);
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

        return await database.WriteAsync<IResult?>(async s =>
        {
            var status = await new GetUploadSessionQuery(session.Id).LockAsync(s, cancellationToken).ConfigureAwait(false);
            if (status != "open")
            {
                return Closed(session with { Status = status ?? "aborted" });
            }

            var stored = await objectStore.UploadPartAsync(session.TargetKey, session.S3UploadId, partNumber, request.Body, expected, cancellationToken)
                .ConfigureAwait(false);
            // Once S3 has accepted the part, finish recording it even if the request is canceled.
            if (!await new RecordUploadPartCommand(session.Id, partNumber, stored.ETag, expected, time.GetUtcNow())
                    .ExecuteAsync(s, CancellationToken.None).ConfigureAwait(false))
            {
                throw new InvalidOperationException($"Locked upload {session.Id} could not record part {partNumber}.");
            }

            return null;
        }, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Completes the session and creates its record in the same transaction. Repeated completion returns the
    /// record created the first time. If the object store fails, nothing is recorded and the caller can retry.
    /// </summary>
    public Task<UploadCompletion> CompleteAsync(
        Guid sessionId, Func<DbSession, UploadSessionRow, Guid, Task> createResult, CancellationToken cancellationToken,
        Func<DbSession, Task<bool>>? lockTarget = null)
    {
        ArgumentNullException.ThrowIfNull(createResult);
        return database.WriteAsync(async s =>
        {
            if (lockTarget is not null && !await lockTarget(s).ConfigureAwait(false))
            {
                return new UploadCompletion(null, ProblemMapping.Problem(
                    ProblemTypes.Conflict, "This analysis is no longer accepting uploads."));
            }

            return await CompleteAsync(s, sessionId, createResult, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    private async Task<UploadCompletion> CompleteAsync(
        DbSession transaction, Guid sessionId, Func<DbSession, UploadSessionRow, Guid, Task> createResult, CancellationToken cancellationToken)
    {
        var query = new GetUploadSessionQuery(sessionId);
        await query.LockAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (await query.ExecuteAsync(transaction, cancellationToken).ConfigureAwait(false) is not var (session, parts))
        {
            return new UploadCompletion(null, ProblemMapping.Problem(ProblemTypes.NotFound, "This upload doesn't exist. Start a new upload."));
        }

        if (session.Status == "completed")
        {
            return new UploadCompletion(session.ResultId, null);
        }

        if (session.Status != "open")
        {
            return new UploadCompletion(null, Closed(session));
        }

        try
        {
            // S3 may have accepted a part before an interrupted request or database rollback.
            var stored = await objectStore.ListMultipartPartsAsync(session.TargetKey, session.S3UploadId, cancellationToken).ConfigureAwait(false);
            var valid = stored.Where(p => p.PartNumber >= 1 && p.PartNumber <= session.PartCount
                && p.SizeBytes == session.ExpectedPartSize(p.PartNumber)).ToDictionary(p => p.PartNumber);
            var recorded = parts.ToDictionary(p => p.PartNumber);
            foreach (var part in valid.Values)
            {
                if (!recorded.TryGetValue(part.PartNumber, out var previous) || previous.Etag != part.ETag || previous.SizeBytes != part.SizeBytes)
                {
                    await new RecordUploadPartCommand(session.Id, part.PartNumber, part.ETag, part.SizeBytes, time.GetUtcNow())
                        .ExecuteAsync(transaction, cancellationToken).ConfigureAwait(false);
                }
            }

            var missing = Enumerable.Range(1, session.PartCount).Where(n => !valid.ContainsKey(n)).Take(11).ToArray();
            if (missing.Length > 0)
            {
                var listed = string.Join(", ", missing.Take(10)) + (missing.Length > 10 ? ", …" : string.Empty);
                return new UploadCompletion(null, ProblemMapping.Problem(
                    ProblemTypes.Conflict,
                    $"Parts {listed} haven't arrived. Send them, then complete the upload again."));
            }

            cancellationToken.ThrowIfCancellationRequested();
            // Keep the session locked until finalization finishes, even if the caller disconnects.
            await objectStore.CompleteMultipartUploadAsync(
                session.TargetKey, session.S3UploadId, valid.Values.Select(p => new UploadedPart(p.PartNumber, p.ETag)), CancellationToken.None).ConfigureAwait(false);
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode == "NoSuchUpload")
        {
            // An earlier attempt may have completed the multipart upload without recording it; then the object is in place.
            if (await objectStore.GetInfoAsync(session.TargetKey, cancellationToken).ConfigureAwait(false) is null)
            {
                throw;
            }
        }

        var resultId = Ids.New(time);
        if (!await new CompleteUploadSessionCommand(session.Id, resultId, time.GetUtcNow()).ExecuteAsync(transaction, cancellationToken)
                .ConfigureAwait(false))
        {
            throw new InvalidOperationException($"Locked upload {session.Id} could not be completed.");
        }

        await createResult(transaction, session, resultId).ConfigureAwait(false);
        return new UploadCompletion(resultId, null);
    }

    /// <summary>Aborts an open session and removes its parts. Cancelling a cancelled session succeeds.</summary>
    public async Task<IResult?> AbortAsync(UploadSessionRow session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.Status == "completed")
        {
            return Closed(session);
        }

        if (!await AbortAsync(session.Id, null, cancellationToken).ConfigureAwait(false)
            && (await GetAsync(session.Id, cancellationToken).ConfigureAwait(false))?.Session is { Status: "completed" } completed)
        {
            return Closed(completed);
        }

        return null;
    }

    public async Task<bool> AbortAsync(Guid sessionId, DateTimeOffset? inactiveSince, CancellationToken cancellationToken)
    {
        var aborted = await database.WriteAsync(
            s => new AbortUploadSessionCommand(sessionId, time.GetUtcNow(), inactiveSince).ExecuteAsync(s, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        if (aborted is null)
        {
            return false;
        }

        await objectStore.AbortMultipartUploadAsync(aborted.TargetKey, aborted.S3UploadId, cancellationToken).ConfigureAwait(false);
        await objectStore.DeleteAsync(aborted.TargetKey, cancellationToken).ConfigureAwait(false);
        return await database.WriteAsync(
            s => new ConfirmUploadCleanupCommand(sessionId).ExecuteAsync(s, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    private static IResult Closed(UploadSessionRow session) => ProblemMapping.Problem(
        ProblemTypes.Conflict,
        session.Status == "completed"
            ? "This upload is already complete. Nothing more needs to be sent."
            : "This upload was cancelled or expired after 24 hours without activity. Start a new upload.");
}
