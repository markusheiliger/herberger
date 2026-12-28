using P = Herberger.Platform.Api.Hosting.ParameterContract;
using R = Herberger.Platform.Api.Hosting.ResponseContract;

namespace Herberger.Platform.Api.Hosting;

/// <summary>The documentation of the Staff API (`src/shared/platform-api/staff.v1.openapi.yaml`, contracts/staff-api.md).</summary>
internal static class StaffApiContract
{
    public static DocumentContract Document { get; } = new()
    {
        Parameters = ["UploadId", "Limit", "Cursor", "IfMatch"],
        Responses = ["ValidationFailed", "Unauthenticated", "Forbidden", "NotFound", "Conflict", "TooLarge", "PreconditionRequired", "NotReady", "PreconditionFailed", "RangeNotSatisfiable", "DependencyUnavailable"],
        SharedSchemas = ["Binary", "Problem", "PageInfo"],
        SharedTypes = [typeof(Uploads.UploadCreateRequest)],
        ResponseDescriptions = { ["DependencyUnavailable"] = "dependency-unavailable: a backing service is unavailable; retry after the Retry-After interval" },
        Operations =
        {
            ["GET /manager/me"] = new("getManager", "The calling Manager's own registration.")
            {
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [401],
            },
            ["GET /manager/jobs/available"] = new("listAvailableJobs", "Jobs that can be claimed, oldest first. Items carry no club data (User Story 5 scenario 1).")
            {
                Parameters = [P.Ref("Limit"), P.Ref("Cursor"), P.Code("kind") with { Enum = ["detection", "render"] }, P.Code("maxCpuCores") with { Description = "Only jobs that need at most this many CPU cores." }, P.Code("maxMemoryMib") with { Description = "Only jobs that need at most this much memory." }, P.Code("gpuAvailable") with { Description = "When false, only jobs that don't require a GPU." }],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401],
            },
            ["POST /manager/jobs/{jobId}/claims"] = new("claimJob", "Claim a job. Of concurrent claims exactly one succeeds (SC-010).")
            {
                Parameters = [P.Code("jobId")],
                Responses =
                {
                    [201] = R.Code("Claimed"),
                },
                Problems = [401, 404, 409],
            },
            ["DELETE /manager/claims/{attemptId}"] = new("releaseClaim", "Release a claim before starting; it counts as a failed attempt (\"released by Manager\").")
            {
                Parameters = [P.Code("attemptId")],
                Responses =
                {
                    [204] = R.Bare("Released"),
                },
                Problems = [401, 404],
            },
            ["GET /job"] = new("getJob", "Read the job's declared resources and inputs. A dependency outage does not end the claim.")
            {
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [401, 503],
            },
            ["GET /job/inputs/{inputId}"] = new("readJobInput", "Stream one listed input; supports Range, If-Range, ETag and HEAD (research R6).")
            {
                Parameters = [P.Code("inputId"), P.Header("Range")],
                Responses =
                {
                    [200] = R.Stream("The whole input, with its stored content type (video/mp4 or the detection results' type)", "*/*", "Binary"),
                    [206] = R.Stream("The requested range", "*/*", "Binary"),
                    [304] = R.Bare("Not modified"),
                },
                Problems = [401, 404, 412, 416, 503],
            },
            ["HEAD /job/inputs/{inputId}"] = new("headJobInput", "The input's headers without its content.")
            {
                Parameters = [P.Code("inputId"), P.Header("Range")],
                Responses =
                {
                    [200] = R.Bare("The whole input's headers"),
                    [206] = R.Bare("The requested range's headers"),
                    [304] = R.Bare("Not modified"),
                    [401] = R.Bare("The attempt credential is not valid"),
                    [404] = R.Bare("The input is not listed for this attempt"),
                    [412] = R.Bare("A conditional header didn't match"),
                    [416] = new(ResponseSource.Code, "The range is outside the input") { Headers = { ["Content-Range"] = null } },
                    [503] = new(ResponseSource.Code, "An input dependency is unavailable; the claim stays active") { Headers = { ["Retry-After"] = null } },
                },
            },
            ["POST /job/progress"] = new("reportProgress", "Report progress; renews the claim for 5 more minutes (FR-030).")
            {
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401],
            },
            ["POST /job/artifacts/uploads"] = new("createArtifactUpload", "Start an artifact upload; kind must match the job.")
            {
                Responses =
                {
                    [201] = R.Code("Created"),
                },
                Problems = [400, 401, 413, 503],
            },
            ["GET /job/artifacts/uploads/{uploadId}"] = new("getArtifactUpload", "Which parts were received, to resume an upload.")
            {
                PathParameters = [P.Ref("UploadId")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [401, 404],
            },
            ["DELETE /job/artifacts/uploads/{uploadId}"] = new("cancelArtifactUpload", "Cancel an upload and remove its parts.")
            {
                PathParameters = [P.Ref("UploadId")],
                Responses =
                {
                    [204] = R.Bare("Cancelled"),
                },
                Problems = [401, 404, 409, 503],
            },
            ["PUT /job/artifacts/uploads/{uploadId}/parts/{partNumber}"] = new("putArtifactUploadPart", "Send one part; re-sending a part replaces it.")
            {
                Parameters = [P.Ref("UploadId"), P.Code("partNumber") with { Minimum = 1, Maximum = 10000 }],
                Responses =
                {
                    [204] = R.Bare("Stored"),
                },
                Problems = [400, 401, 404, 409, 413, 503],
                RawBody = new("application/octet-stream", "Binary"),
            },
            ["POST /job/artifacts/uploads/{uploadId}/complete"] = new("completeArtifactUpload", "Complete the upload. Completing it again returns the same result.")
            {
                Parameters = [P.Ref("UploadId")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [401, 404, 409, 503],
            },
            ["POST /job/outcome"] = new("reportOutcome", "Report the final outcome. Success publishes exactly one completed artifact upload; repeating the report returns the stored outcome (FR-031).")
            {
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401, 409],
            },
        },
        Schemas =
        {
            ["ManagerMe"] = new()
            {
                Properties =
                {
                    ["status"] = new()
                    {
                        Enum = ["active", "revoked"],
                    },
                },
            },
            ["AvailableJob"] = new()
            {
                Description = "A claimable job. It carries no club data.",
                Closed = true,
                Properties =
                {
                    ["kind"] = new()
                    {
                        Enum = ["detection", "render"],
                    },
                    ["attemptNumber"] = new()
                    {
                        Minimum = 1,
                        Maximum = 3,
                    },
                },
            },
            ["AvailableJobPage"] = new()
            {
                ComposedPage = true,
            },
            ["Claim"] = new()
            {
                Properties =
                {
                    ["jobCredential"] = new()
                    {
                        Description = "Valid only for this attempt; pass it to the container.",
                        Pattern = "^hj_",
                    },
                },
            },
            ["JobInput"] = new()
            {
                Properties =
                {
                    ["kind"] = new()
                    {
                        Enum = ["video", "detection-results"],
                    },
                },
            },
            ["JobDescriptor"] = new()
            {
                Properties =
                {
                    ["kind"] = new()
                    {
                        Enum = ["detection", "render"],
                    },
                },
            },
            ["ProgressReport"] = new()
            {
                Closed = true,
                Properties =
                {
                    ["percent"] = new()
                    {
                        Minimum = 0,
                        Maximum = 100,
                    },
                },
            },
            ["ArtifactUploadCreate"] = new()
            {
                Properties =
                {
                    ["fileName"] = new()
                    {
                        NotNull = true,
                        MinLength = 1,
                        MaxLength = 255,
                    },
                    ["sizeBytes"] = new()
                    {
                        NotNull = true,
                        Minimum = 1,
                    },
                    ["contentType"] = new()
                    {
                        Description = "application/json for detection-results, video/mp4 for overlay-video.",
                        NotNull = true,
                        Enum = ["application/json", "video/mp4"],
                    },
                    ["kind"] = new()
                    {
                        Description = "Must match the job; detection jobs produce detection-results and render jobs overlay-video.",
                        NotNull = true,
                        Enum = ["detection-results", "overlay-video"],
                    },
                },
            },
            ["OutcomeReport"] = new()
            {
                Closed = true,
                Properties =
                {
                    ["result"] = new()
                    {
                        NotNull = true,
                        Enum = ["succeeded", "failed"],
                    },
                    ["resourceNeedsUnmet"] = new()
                    {
                        Description = "True when the Manager couldn't provide the declared resources; recorded as a failure (FR-028a).",
                    },
                    ["artifactUploadIds"] = new()
                    {
                        Description = "For success, exactly one completed upload of the expected kind owned by this attempt.",
                    },
                },
            },
            ["Outcome"] = new()
            {
                Properties =
                {
                    ["result"] = new()
                    {
                        Enum = ["succeeded", "failed"],
                    },
                },
            },
            ["UploadSessionCreate"] = new()
            {
                Properties =
                {
                    ["fileName"] = new()
                    {
                        NotNull = true,
                        MinLength = 1,
                        MaxLength = 255,
                    },
                    ["sizeBytes"] = new()
                    {
                        NotNull = true,
                        Minimum = 1,
                    },
                    ["contentType"] = new()
                    {
                        NotNull = true,
                    },
                },
            },
            ["UploadSessionCreated"] = new()
            {
                Properties =
                {
                    ["partSizeBytes"] = new()
                    {
                        Description = "Between 8 and 64 MiB; the last part may be smaller.",
                    },
                    ["partCount"] = new()
                    {
                        Minimum = 1,
                        Maximum = 10000,
                    },
                },
            },
            ["UploadSessionProgress"] = new()
            {
                Properties =
                {
                    ["status"] = new()
                    {
                        Enum = ["open", "completed", "aborted"],
                    },
                },
            },
        },
    };
}
