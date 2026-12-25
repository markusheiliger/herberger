using Amazon.S3;
using Herberger.Platform.Api.Management;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
using Herberger.Platform.Persistence.Uploads;
using Herberger.Platform.Storage;
using Microsoft.AspNetCore.Http.Features;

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
        var limit = Math.Min(maxSizeBytes, MaxPartSize * MaxParts);
        if (size > limit)
        {
            return (null, ProblemMapping.Problem(
                ProblemTypes.TooLarge,
                $"The file is larger than the limit of {limit / (1024.0 * 1024 * 1024):0.#} GiB. Split it into smaller files."));
        }

        var partSize = ChoosePartSize(size);
        var id = Ids.New(time);
        var key = purpose == UploadPurpose.Video ? $"media/{id:N}/source" : $"artifacts/{id:N}/content";
        var contentType = request.ContentType!.Trim();
        var s3UploadId = await objectStore.CreateMultipartUploadAsync(key, contentType, cancellationToken).ConfigureAwait(false);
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
        var authorized = await database.WriteAsync(async s =>
        {
            if (!await CanWriteAsync(s, session, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            await new CreateUploadSessionCommand(session).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        if (!authorized)
        {
            await objectStore.AbortMultipartUploadAsync(key, s3UploadId, CancellationToken.None).ConfigureAwait(false);
            return (null, InactiveClaim());
        }

        return (session, null);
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

        if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodySize)
        {
            bodySize.MaxRequestBodySize = expected;
        }

        var stored = await objectStore.UploadPartAsync(session.TargetKey, session.S3UploadId, partNumber, request.Body, expected, cancellationToken)
            .ConfigureAwait(false);
        return await database.WriteAsync<IResult?>(async s =>
        {
            await new LockUploadSessionQuery(session.Id).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
            if (!await CanWriteAsync(s, session, cancellationToken).ConfigureAwait(false))
            {
                return InactiveClaim();
            }

            return await new RecordUploadPartCommand(session.Id, partNumber, stored.ETag, expected, time.GetUtcNow())
                .ExecuteAsync(s, cancellationToken).ConfigureAwait(false)
                ? null : Closed(session with { Status = "aborted" });
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Completes the session and creates its record in the same transaction. Repeated completion returns the
    /// record created the first time. If the object store fails, nothing is recorded and the caller can retry.
    /// </summary>
    public async Task<UploadCompletion> CompleteAsync(
        Guid sessionId, Func<DbSession, UploadSessionRow, Guid, Task> createResult, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(createResult);
        if (await GetAsync(sessionId, cancellationToken).ConfigureAwait(false) is not var (session, parts))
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

        var received = parts.Where(p => p.SizeBytes == session.ExpectedPartSize(p.PartNumber)).Select(p => p.PartNumber).ToHashSet();
        var missing = Enumerable.Range(1, session.PartCount)
            .Where(n => !received.Contains(n))
            .ToArray();
        if (missing.Length > 0)
        {
            var listed = string.Join(", ", missing.Take(10)) + (missing.Length > 10 ? ", …" : string.Empty);
            return new UploadCompletion(null, ProblemMapping.Problem(
                ProblemTypes.Conflict,
                $"Parts {listed} haven't arrived. Send them, then complete the upload again."));
        }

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

        var resultId = Ids.New(time);
        var (claimed, authorized) = await database.WriteAsync(
            async s =>
            {
                await new LockUploadSessionQuery(session.Id).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                if (!await CanWriteAsync(s, session, cancellationToken).ConfigureAwait(false))
                {
                    return (false, false);
                }

                if (!await new CompleteUploadSessionCommand(session.Id, resultId, time.GetUtcNow()).ExecuteAsync(s, cancellationToken).ConfigureAwait(false))
                {
                    return (false, true);
                }

                await createResult(s, session, resultId).ConfigureAwait(false);
                return (true, true);
            },
            cancellationToken).ConfigureAwait(false);
        if (!authorized)
        {
            return new UploadCompletion(null, InactiveClaim());
        }

        if (claimed)
        {
            return new UploadCompletion(resultId, null);
        }

        var current = await GetAsync(sessionId, cancellationToken).ConfigureAwait(false);
        return current?.Session is { Status: "completed", ResultId: { } existing }
            ? new UploadCompletion(existing, null)
            : new UploadCompletion(null, Closed(current?.Session ?? session));
    }

    /// <summary>Aborts an open session and removes its parts. Cancelling a cancelled session succeeds.</summary>
    public async Task<IResult?> AbortAsync(UploadSessionRow session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.Status == "completed")
        {
            return Closed(session);
        }

        return await AbortCoreAsync(session.Id, session, cancellationToken).ConfigureAwait(false);
    }

    public Task AbortAsync(Guid sessionId, CancellationToken cancellationToken) =>
        AbortCoreAsync(sessionId, null, cancellationToken);

    private async Task<IResult?> AbortCoreAsync(Guid sessionId, UploadSessionRow? owned, CancellationToken cancellationToken)
    {
        var (aborted, authorized) = await database.WriteAsync(async s =>
        {
            await new LockUploadSessionQuery(sessionId).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
            if (owned is not null && !await CanWriteAsync(s, owned, cancellationToken).ConfigureAwait(false))
            {
                return ((UploadSessionRow?)null, false);
            }

            return (await new AbortUploadSessionCommand(sessionId, time.GetUtcNow())
                .ExecuteAsync(s, cancellationToken).ConfigureAwait(false), true);
        }, cancellationToken).ConfigureAwait(false);
        if (aborted is not null)
        {
            await objectStore.AbortMultipartUploadAsync(aborted.TargetKey, aborted.S3UploadId, cancellationToken).ConfigureAwait(false);
        }

        return authorized ? null : InactiveClaim();
    }

    private async Task<bool> CanWriteAsync(DbSession session, UploadSessionRow upload, CancellationToken cancellationToken)
    {
        if (upload.OwnerJobAttemptId is not { } attemptId)
        {
            return true;
        }

        var owner = await new GetJobAttemptQuery(attemptId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        if (owner is null || await new GetActiveManagerForUpdateQuery(owner.ManagerId)
                .ExecuteAsync(session, cancellationToken).ConfigureAwait(false) is null)
        {
            return false;
        }

        // Release and withdrawal both update open attempts; sample the clock and read their state after the lock.
        await new LockJobAttemptQuery(attemptId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        var current = await new GetJobAttemptQuery(attemptId).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        return current is { EndedAt: null, AnalysisStage: not "withdrawn" } && time.GetUtcNow() < current.ClaimExpiresAt;
    }

    private static IResult InactiveClaim() =>
        ProblemMapping.Problem(ProblemTypes.Unauthenticated, "This job attempt has ended. The job credential is no longer valid.");

    private static IResult Closed(UploadSessionRow session) => ProblemMapping.Problem(
        ProblemTypes.Conflict,
        session.Status == "completed"
            ? "This upload is already complete. Nothing more needs to be sent."
            : "This upload was cancelled or expired after 24 hours without activity. Start a new upload.");
}
