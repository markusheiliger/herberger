using P = Herberger.Platform.Api.Hosting.ParameterContract;
using R = Herberger.Platform.Api.Hosting.ResponseContract;

namespace Herberger.Platform.Api.Hosting;

/// <summary>The documentation of the Client API (`src/shared/platform-api/client.v1.openapi.yaml`, contracts/client-api.md).</summary>
internal static class ClientApiContract
{
    public static DocumentContract Document { get; } = new()
    {
        Parameters = ["TeamId", "MatchId", "UploadId", "VideoId", "AnalysisId", "ArtifactId", "Range", "Limit", "Cursor", "IfMatch", "ArchiveIfMatch"],
        Responses = ["ValidationFailed", "Unauthenticated", "Forbidden", "NotFound", "Conflict", "TooLarge", "UnsupportedMediaType", "PreconditionRequired", "PreconditionFailed", "RangeNotSatisfiable", "NotReady", "VideoStream", "ArtifactStream", "DependencyUnavailable"],
        SharedSchemas = ["Problem", "PageInfo"],
        Operations =
        {
            ["POST /auth/token"] = new("issueToken", "Sign in with email and password and receive an access and refresh token (research R2).")
            {
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401],
            },
            ["POST /auth/refresh"] = new("refreshToken", "Rotate a refresh token; reusing a rotated token revokes every token of the member.")
            {
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401],
            },
            ["POST /auth/logout"] = new("logout", "Revoke a refresh token.")
            {
                Responses =
                {
                    [204] = R.Bare("Signed out"),
                },
                Problems = [400],
            },
            ["GET /me"] = new("getMe", "The signed-in coach.")
            {
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [401, 403],
            },
            ["PATCH /me/notification-settings"] = new("updateNotificationSettings", "Turn notification emails on or off (FR-038b).")
            {
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401, 403],
            },
            ["GET /teams"] = new("listTeams", "The teams the caller coaches.")
            {
                Parameters = [P.Ref("Limit"), P.Ref("Cursor")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401, 403],
            },
            ["GET /teams/{teamId}/matches"] = new("listMatches", "The team's matches that aren't archived.")
            {
                PathParameters = [P.Ref("TeamId")],
                Parameters = [P.Ref("Limit"), P.Ref("Cursor")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401, 403, 404],
            },
            ["POST /teams/{teamId}/matches"] = new("createMatch", "Create a match for the team.")
            {
                PathParameters = [P.Ref("TeamId")],
                Responses =
                {
                    [201] = R.Code("Created"),
                },
                Problems = [400, 401, 403, 404, 415],
            },
            ["GET /matches/{matchId}"] = new("getMatch")
            {
                PathParameters = [P.Ref("MatchId")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [401, 403, 404],
            },
            ["PATCH /matches/{matchId}"] = new("updateMatch")
            {
                PathParameters = [P.Ref("MatchId")],
                Parameters = [P.Ref("IfMatch")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401, 403, 404, 409, 415, 428],
            },
            ["POST /matches/{matchId}/archive"] = new("archiveMatch", "Archive a match; archiving an archived match also returns 204.")
            {
                PathParameters = [P.Ref("MatchId")],
                Parameters = [P.Ref("ArchiveIfMatch")],
                Responses =
                {
                    [204] = R.Bare("Archived"),
                },
                Problems = [401, 403, 404, 409, 428],
            },
            ["GET /matches/{matchId}/videos"] = new("listMatchVideos")
            {
                PathParameters = [P.Ref("MatchId")],
                Parameters = [P.Ref("Limit"), P.Ref("Cursor")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401, 403, 404],
            },
            ["POST /matches/{matchId}/videos/uploads"] = new("createVideoUpload", "Start a resumable upload (research R5).")
            {
                PathParameters = [P.Ref("MatchId")],
                Responses =
                {
                    [201] = R.Code("Created"),
                },
                Problems = [400, 401, 403, 404, 413, 415, 503],
            },
            ["GET /matches/{matchId}/videos/uploads/{uploadId}"] = new("getVideoUpload", "The parts received so far, to resume an interrupted upload.")
            {
                PathParameters = [P.Ref("MatchId"), P.Ref("UploadId")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [401, 403, 404],
            },
            ["DELETE /matches/{matchId}/videos/uploads/{uploadId}"] = new("cancelVideoUpload")
            {
                PathParameters = [P.Ref("MatchId"), P.Ref("UploadId")],
                Responses =
                {
                    [204] = R.Bare("Cancelled"),
                },
                Problems = [401, 403, 404, 409, 503],
            },
            ["PUT /matches/{matchId}/videos/uploads/{uploadId}/parts/{partNumber}"] = new("putVideoUploadPart", "Upload or replace one part.")
            {
                PathParameters = [P.Ref("MatchId"), P.Ref("UploadId"), P.Code("partNumber") with { Minimum = 1, Maximum = 10000 }],
                Responses =
                {
                    [204] = R.Bare("Stored"),
                },
                Problems = [400, 401, 403, 404, 409, 413, 503],
                RawBody = new("application/octet-stream"),
            },
            ["POST /matches/{matchId}/videos/uploads/{uploadId}/complete"] = new("completeVideoUpload", "Finish the upload; the Platform then inspects the video. Repeating the call returns the same video.")
            {
                PathParameters = [P.Ref("MatchId"), P.Ref("UploadId")],
                Responses =
                {
                    [202] = R.Code("Accepted"),
                },
                Problems = [401, 403, 404, 409, 503],
            },
            ["GET /videos/{videoId}"] = new("getVideo")
            {
                PathParameters = [P.Ref("VideoId")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [401, 403, 404],
            },
            ["GET /videos/{videoId}/playback"] = new("playVideo", "Stream the prepared video through the Platform; supports Range and If-Range (research R6).")
            {
                PathParameters = [P.Ref("VideoId")],
                Parameters = [P.Ref("Range")],
                Responses =
                {
                    [200] = R.Ref("VideoStream"),
                    [206] = R.Ref("VideoStream"),
                    [304] = R.Bare("Not modified (If-None-Match or If-Modified-Since)"),
                },
                Problems = [412, 416, 401, 403, 404, 409, 503],
            },
            ["HEAD /videos/{videoId}/playback"] = new("probeVideo")
            {
                PathParameters = [P.Ref("VideoId")],
                Parameters = [P.Ref("Range")],
                Responses =
                {
                    [200] = R.Bare("The headers of the full stream"),
                    [206] = R.Bare("The headers of the requested range"),
                    [304] = R.Bare("Not modified (If-None-Match or If-Modified-Since)"),
                    [412] = R.Bare("A conditional header didn't match; no body"),
                    [416] = R.Bare("The range is outside the video; Content-Range gives its size and there is no body"),
                },
                Problems = [401, 403, 404, 409, 503],
            },
            ["POST /videos/{videoId}/analyses"] = new("requestAnalysis", "Request an analysis of an accepted video. Processing runs on Staff; follow the stage with getAnalysis (FR-028, FR-033).")
            {
                PathParameters = [P.Ref("VideoId")],
                Responses =
                {
                    [202] = new(ResponseSource.Code, "Accepted; the analysis waits for a Staff Manager") { Headers = { ["Location"] = null } },
                },
                Problems = [401, 403, 404, 409],
            },
            ["GET /matches/{matchId}/analyses"] = new("listMatchAnalyses", "List analyses of visible videos in the match.")
            {
                PathParameters = [P.Ref("MatchId")],
                Parameters = [P.Ref("Limit"), P.Ref("Cursor")],
                Responses =
                {
                    [200] = R.Code("OK, oldest first"),
                },
                Problems = [400, 401, 403, 404],
            },
            ["GET /analyses/{analysisId}"] = new("getAnalysis", "Read the current stage, its last change and the available artifacts.")
            {
                PathParameters = [P.Ref("AnalysisId")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [401, 403, 404],
            },
            ["GET /artifacts/{artifactId}"] = new("streamArtifact", "Stream an artifact through the Platform; supports Range and If-Range (research R6).")
            {
                PathParameters = [P.Ref("ArtifactId")],
                Parameters = [P.Ref("Range")],
                Responses =
                {
                    [200] = R.Ref("ArtifactStream"),
                    [206] = R.Ref("ArtifactStream"),
                    [304] = R.Bare("Not modified (If-None-Match or If-Modified-Since)"),
                },
                Problems = [412, 416, 401, 403, 404, 503],
            },
            ["HEAD /artifacts/{artifactId}"] = new("probeArtifact", "Get the same status and headers as a GET of the artifact, without streaming its body.")
            {
                PathParameters = [P.Ref("ArtifactId")],
                Parameters = [P.Ref("Range")],
                Responses =
                {
                    [200] = R.Bare("The headers of the full stream"),
                    [206] = R.Bare("The headers of the requested range"),
                    [304] = R.Bare("Not modified (If-None-Match or If-Modified-Since)"),
                    [412] = R.Bare("A conditional header didn't match; no body"),
                    [416] = R.Bare("The range is outside the artifact; Content-Range gives its size and there is no body"),
                },
                Problems = [401, 403, 404, 503],
            },
        },
        Schemas =
        {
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
            ["TokenRequest"] = new()
            {
                Properties =
                {
                    ["email"] = new()
                    {
                        NotNull = true,
                        Format = "email",
                    },
                    ["password"] = new()
                    {
                        NotNull = true,
                    },
                },
            },
            ["RefreshRequest"] = new()
            {
                Properties =
                {
                    ["refreshToken"] = new()
                    {
                        NotNull = true,
                    },
                },
            },
            ["TokenResponse"] = new()
            {
                Properties =
                {
                    ["tokenType"] = new()
                    {
                        Const = "Bearer",
                    },
                    ["expiresIn"] = new()
                    {
                        Description = "Seconds until the access token expires.",
                    },
                },
            },
            ["NotificationSettingsRequest"] = new()
            {
                Properties =
                {
                    ["notificationEmailsEnabled"] = new()
                    {
                        NotNull = true,
                    },
                },
            },
            ["MatchRequest"] = new()
            {
                Optional = ["title"],
                Properties =
                {
                    ["title"] = new()
                    {
                        NotNull = true,
                        MinLength = 1,
                        MaxLength = 200,
                    },
                    ["notes"] = new()
                    {
                        MaxLength = 10000,
                    },
                },
            },
            ["Video"] = new()
            {
                Description = "A video without object-store keys (FR-022).",
                Properties =
                {
                    ["inspectionState"] = new()
                    {
                        Description = "pending, accepted or rejected; tolerate new values.",
                    },
                },
            },
            ["AnalysisRequested"] = new()
            {
                Properties =
                {
                    ["stage"] = new()
                    {
                        Enum = ["waiting"],
                    },
                },
            },
            ["Artifact"] = new()
            {
                Properties =
                {
                    ["kind"] = new()
                    {
                        Enum = ["detection-results", "overlay-video"],
                    },
                },
            },
            ["Analysis"] = new()
            {
                Optional = ["failureReason"],
                Properties =
                {
                    ["stage"] = new()
                    {
                        Enum = ["waiting", "detecting", "rendering", "completed", "failed", "withdrawn"],
                    },
                    ["stageChangedAt"] = new()
                    {
                        Description = "The time the current stage was entered; a retried attempt returns to waiting.",
                    },
                    ["failureReason"] = new()
                    {
                        Description = "A user-safe reason, present only when the stage is failed.",
                        NotNull = true,
                    },
                },
            },
        },
    };
}
