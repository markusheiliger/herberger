using P = Herberger.Platform.Api.Hosting.ParameterContract;
using R = Herberger.Platform.Api.Hosting.ResponseContract;

namespace Herberger.Platform.Api.Hosting;

/// <summary>The documentation of the Management API (`openapi/management.v1.openapi.yaml`, contracts/management-api.md).</summary>
internal static class ManagementApiContract
{
    public static DocumentContract Document { get; } = new()
    {
        Parameters = ["Limit", "Cursor", "Id", "Token", "IfMatch", "Antiforgery"],
        Responses = ["ValidationFailed", "Unauthenticated", "Forbidden", "NotFound", "Conflict", "TooLarge", "PreconditionRequired", "NotReady", "DependencyUnavailable"],
        Headers = ["ETag"],
        SharedSchemas = ["Problem", "PageInfo"],
        Operations =
        {
            ["POST /auth/sign-in"] = new("signIn", "Sign in with email and password; sets the session cookie. Any active member can sign in; Management operations still need administrator access.")
            {
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401],
            },
            ["POST /auth/sign-out"] = new("signOut", "Remove the session cookie with or without a valid session or antiforgery header.")
            {
                Responses =
                {
                    [204] = R.Bare("Signed out"),
                },
            },
            ["POST /auth/invitations/{token}/activate"] = new("activateInvitation", "Set a password and activate an invited account.")
            {
                Parameters = [P.Ref("Token")],
                Responses =
                {
                    [204] = R.Bare("Activated"),
                },
                Problems = [400, 404],
            },
            ["POST /auth/recovery"] = new("requestRecovery", "Request an account-recovery email. Always 202, whether or not the address belongs to a member.")
            {
                Responses =
                {
                    [202] = R.Bare("Accepted"),
                },
            },
            ["POST /auth/recovery/{token}"] = new("resetPassword", "Set a new password with a recovery token; signs the member out everywhere.")
            {
                Parameters = [P.Ref("Token")],
                Responses =
                {
                    [204] = R.Bare("Password changed"),
                },
                Problems = [400, 404],
            },
            ["GET /members"] = new("listMembers", "List members.")
            {
                Parameters = [P.Code("eligibleForCoaching"), P.Ref("Limit"), P.Ref("Cursor")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401, 403],
            },
            ["POST /members/invitations"] = new("inviteMember", "Invite a member; the invitation email is queued (FR-008).")
            {
                Parameters = [P.Ref("Antiforgery")],
                Responses =
                {
                    [201] = new(ResponseSource.Code, "Invited") { Headers = { ["ETag"] = "ETag", ["Location"] = null } },
                },
                Problems = [400, 401, 403, 409],
            },
            ["GET /members/{id}"] = new("getMember", "Read one member, including revoked members.")
            {
                Parameters = [P.Ref("Id")],
                Responses =
                {
                    [200] = new(ResponseSource.Code, "OK") { Headers = { ["ETag"] = "ETag" } },
                },
                Problems = [401, 403, 404],
            },
            ["PATCH /members/{id}"] = new("updateMember", "Grant or remove administrator access; rotates the member's security stamp.")
            {
                Parameters = [P.Ref("Id"), P.Ref("IfMatch"), P.Ref("Antiforgery")],
                Responses =
                {
                    [200] = new(ResponseSource.Code, "OK") { Headers = { ["ETag"] = "ETag" } },
                },
                Problems = [400, 401, 403, 404, 409, 428],
            },
            ["POST /members/{id}/revoke"] = new("revokeMember", "Revoke access; the member's next request is rejected.")
            {
                Parameters = [P.Ref("Id"), P.Ref("IfMatch"), P.Ref("Antiforgery")],
                Responses =
                {
                    [200] = new(ResponseSource.Code, "OK") { Headers = { ["ETag"] = "ETag" } },
                },
                Problems = [401, 403, 404, 409, 428],
            },
            ["POST /members/{id}/reinvite"] = new("reinviteMember", "Invite a revoked member again; a new invitation email is queued.")
            {
                Parameters = [P.Ref("Id"), P.Ref("IfMatch"), P.Ref("Antiforgery")],
                Responses =
                {
                    [200] = new(ResponseSource.Code, "OK") { Headers = { ["ETag"] = "ETag" } },
                },
                Problems = [401, 403, 404, 409, 428],
            },
            ["GET /teams"] = new("listTeams", "List every team, archived ones included.")
            {
                Parameters = [P.Ref("Limit"), P.Ref("Cursor")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401, 403],
            },
            ["POST /teams"] = new("createTeam", "Create a team.")
            {
                Parameters = [P.Ref("Antiforgery")],
                Responses =
                {
                    [201] = new(ResponseSource.Code, "Created") { Headers = { ["ETag"] = "ETag", ["Location"] = null } },
                },
                Problems = [400, 401, 403, 409],
            },
            ["GET /teams/{id}"] = new("getTeam", "Read one team, including archived teams.")
            {
                Parameters = [P.Ref("Id")],
                Responses =
                {
                    [200] = new(ResponseSource.Code, "OK") { Headers = { ["ETag"] = "ETag" } },
                },
                Problems = [401, 403, 404],
            },
            ["PATCH /teams/{id}"] = new("renameTeam", "Rename an active team.")
            {
                Parameters = [P.Ref("Id"), P.Ref("IfMatch"), P.Ref("Antiforgery")],
                Responses =
                {
                    [200] = new(ResponseSource.Code, "OK") { Headers = { ["ETag"] = "ETag" } },
                },
                Problems = [400, 401, 403, 404, 409, 428],
            },
            ["POST /teams/{id}/archive"] = new("archiveTeam", "Archive a team, which hides it from coaches.")
            {
                Parameters = [P.Ref("Id"), P.Ref("IfMatch"), P.Ref("Antiforgery")],
                Responses =
                {
                    [200] = new(ResponseSource.Code, "OK") { Headers = { ["ETag"] = "ETag" } },
                },
                Problems = [401, 403, 404, 409, 428],
            },
            ["GET /teams/{id}/coaches"] = new("listTeamCoaches", "Page through a team's assignments, excluding revoked members.")
            {
                Parameters = [P.Ref("Id"), P.Ref("Limit"), P.Ref("Cursor")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401, 403, 404],
            },
            ["PUT /teams/{id}/coaches"] = new("setTeamCoaches", "Replace a team's roster. Accepts up to 500 non-revoked member ID entries and 32 KiB of JSON.")
            {
                Parameters = [P.Ref("Id"), P.Ref("IfMatch"), P.Ref("Antiforgery")],
                Responses =
                {
                    [200] = new(ResponseSource.Code, "OK") { Headers = { ["ETag"] = "ETag" } },
                },
                Problems = [400, 401, 403, 404, 409, 413, 428],
            },
            ["GET /email-deliveries"] = new("listEmailDeliveries", "List email deliveries, for example only failed ones (FR-038a).")
            {
                Parameters = [P.Code("status") with { Enum = ["queued", "sent", "failed"] }, P.Code("deliveryId"), P.Ref("Limit"), P.Ref("Cursor")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401, 403],
            },
            ["POST /email-deliveries/{id}/retry"] = new("retryEmailDelivery", "Queue a failed delivery again.")
            {
                Parameters = [P.Ref("Id"), P.Code("operationId"), P.Ref("Antiforgery")],
                Responses =
                {
                    [202] = new(ResponseSource.Code, "Queued") { Headers = { ["Location"] = null } },
                },
                Problems = [400, 401, 403, 404, 409],
            },
            ["GET /email-deliveries/{id}/retries/{operationId}"] = new("getEmailRetryReceipt", "Read the status of an exact administrator retry.")
            {
                Parameters = [P.Ref("Id"), P.Code("operationId")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [401, 403, 404],
            },
            ["GET /access-denials"] = new("listAccessDenials", "List Access Denial entries (FR-005).")
            {
                Parameters = [P.Ref("Limit"), P.Ref("Cursor")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401, 403],
            },
            ["GET /me"] = new("getMe", "The signed-in administrator.")
            {
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [401, 403],
            },
            ["PATCH /me/notification-settings"] = new("updateNotificationSettings", "Turn notification emails on or off (FR-038b).")
            {
                Parameters = [P.Ref("Antiforgery")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401, 403],
            },
            ["GET /videos"] = new("listVideos", "List the club's videos with their match and team (FR-026).")
            {
                Parameters = [P.Ref("Limit"), P.Ref("Cursor"), P.Code("matchId"), P.Code("videoId")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401, 403],
            },
            ["DELETE /videos/{id}"] = new("deleteVideo", "Hide a video immediately and queue removal of its stored objects and derived results (FR-026).")
            {
                Parameters = [P.Ref("Id"), P.Ref("IfMatch")],
                Responses =
                {
                    [202] = new(ResponseSource.Code, "Cleanup accepted") { Headers = { ["Location"] = null } },
                },
                Problems = [401, 403, 404, 409, 428, 503],
            },
            ["GET /videos/{id}/deletion"] = new("getVideoDeletion", "Find the exact cleanup receipt for a video deletion.")
            {
                Parameters = [P.Ref("Id")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [401, 403, 404],
            },
            ["GET /media-deletions/{id}"] = new("getMediaDeletion", "Track discovery and removal of stored media objects.")
            {
                Parameters = [P.Ref("Id")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [401, 403, 404],
            },
            ["GET /staff-managers"] = new("listStaffManagers", "List Staff Manager registrations (FR-010).")
            {
                Parameters = [P.Ref("Limit"), P.Ref("Cursor")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401, 403],
            },
            ["POST /staff-managers"] = new("registerStaffManager", "Register a Staff Manager. The secret is returned only in this response.")
            {
                Responses =
                {
                    [201] = R.Code("Registered"),
                },
                Problems = [400, 401, 403, 409],
            },
            ["GET /staff-managers/{id}"] = new("getStaffManager", "Read the registration and its settlement status, without its secret.")
            {
                Parameters = [P.Ref("Id")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [401, 403, 404],
            },
            ["POST /staff-managers/{id}/revoke"] = new("revokeStaffManager", "Revoke access immediately; queue attempt settlement and email the contact address (FR-038a).")
            {
                Parameters = [P.Ref("Id")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [401, 403, 404, 409],
            },
            ["GET /staff-managers/{id}/attempts"] = new("listStaffManagerAttempts", "The job attempts a registration claimed.")
            {
                Parameters = [P.Ref("Id"), P.Ref("Limit"), P.Ref("Cursor")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401, 403, 404],
            },
            ["DELETE /artifacts/{id}"] = new("deleteArtifact", "Hide an artifact and queue deletion of its stored object; an analysis still running is withdrawn (FR-026).")
            {
                Parameters = [P.Ref("Id"), P.Ref("IfMatch")],
                Responses =
                {
                    [202] = new(ResponseSource.Code, "Cleanup accepted") { Headers = { ["Location"] = null } },
                },
                Problems = [401, 403, 404, 409, 428, 503],
            },
            ["GET /artifacts/{id}/deletion"] = new("getArtifactDeletion", "Find the exact cleanup receipt for an artifact deletion.")
            {
                Parameters = [P.Ref("Id")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [401, 403, 404],
            },
            ["GET /analyses"] = new("listAnalyses", "The club's analyses and where each stands, oldest first (FR-011, FR-033).")
            {
                Parameters = [P.Code("stage") with { Enum = ["waiting", "detecting", "rendering", "completed", "failed", "withdrawn"] }, P.Ref("Limit"), P.Ref("Cursor")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [400, 401, 403],
            },
            ["GET /analyses/{id}"] = new("getAnalysis", "Read the analysis stage, its last change, any final failure and artifact metadata, not content.")
            {
                Parameters = [P.Ref("Id")],
                Responses =
                {
                    [200] = R.Code("OK"),
                },
                Problems = [401, 403, 404],
            },
        },
        Schemas =
        {
            ["ManagedArtifact"] = new()
            {
                Properties =
                {
                    ["kind"] = new()
                    {
                        Enum = ["detection-results", "overlay-video"],
                    },
                },
            },
            ["ManagedAnalysis"] = new()
            {
                Optional = ["failureReason"],
                Properties =
                {
                    ["stage"] = new()
                    {
                        Enum = ["waiting", "detecting", "rendering", "completed", "failed", "withdrawn"],
                    },
                    ["failureReason"] = new()
                    {
                        Description = "A user-safe reason, present only when the stage is failed.",
                        NotNull = true,
                    },
                },
            },
            ["StaffManagerRegistration"] = new()
            {
                Properties =
                {
                    ["displayName"] = new()
                    {
                        NotNull = true,
                        MinLength = 1,
                        MaxLength = 120,
                    },
                    ["contactEmail"] = new()
                    {
                        NotNull = true,
                        Format = "email",
                    },
                    ["registrationId"] = new()
                    {
                        Description = "Optional caller-selected ID for checking an unconfirmed registration.",
                    },
                },
            },
            ["StaffManager"] = new()
            {
                Optional = ["settlementStatus"],
                Properties =
                {
                    ["status"] = new()
                    {
                        Enum = ["active", "revoked"],
                    },
                    ["settlementStatus"] = new()
                    {
                        Description = "Open attempt settlement, independent of email delivery. Present for revoked registrations.",
                        Enum = ["pending", "retrying", "completed"],
                        NotNull = true,
                    },
                },
            },
            ["StaffManagerRegistered"] = new()
            {
                Properties =
                {
                    ["status"] = new()
                    {
                        Enum = ["active", "revoked"],
                    },
                    ["secret"] = new()
                    {
                        Description = "Shown only once; it is stored only as a hash (research R3).",
                        Pattern = "^hm_",
                    },
                },
            },
            ["StaffManagerPage"] = new()
            {
                ComposedPage = true,
            },
            ["ManagerAttempt"] = new()
            {
                Properties =
                {
                    ["jobKind"] = new()
                    {
                        Enum = ["detection", "render"],
                    },
                    ["result"] = new()
                    {
                        Enum = ["succeeded", "failed", "expired", "withdrawn", null],
                    },
                },
            },
            ["ManagerAttemptPage"] = new()
            {
                ComposedPage = true,
            },
            ["Member"] = new()
            {
                Properties =
                {
                    ["status"] = new()
                    {
                        Description = "invited, active or revoked; tolerate new values.",
                    },
                    ["version"] = new()
                    {
                        Description = "The value the ETag holds; send it as If-Match.",
                    },
                },
            },
            ["ManagedVideo"] = new()
            {
                Properties =
                {
                    ["inspectionState"] = new()
                    {
                        Description = "pending, accepted or rejected; tolerate new values.",
                    },
                },
            },
            ["EmailDelivery"] = new()
            {
                Properties =
                {
                    ["status"] = new()
                    {
                        Description = "queued, sent or failed; tolerate new values.",
                    },
                },
            },
            ["SignInRequest"] = new()
            {
                Properties =
                {
                    ["email"] = new()
                    {
                        NotNull = true,
                    },
                    ["password"] = new()
                    {
                        NotNull = true,
                    },
                },
            },
            ["PasswordRequest"] = new()
            {
                Properties =
                {
                    ["password"] = new()
                    {
                        NotNull = true,
                        MinLength = 12,
                    },
                },
            },
            ["RecoveryRequest"] = new()
            {
                Properties =
                {
                    ["email"] = new()
                    {
                        NotNull = true,
                    },
                },
            },
            ["InviteMemberRequest"] = new()
            {
                Optional = ["isAdministrator", "creationId"],
                Properties =
                {
                    ["email"] = new()
                    {
                        NotNull = true,
                    },
                    ["displayName"] = new()
                    {
                        NotNull = true,
                        MaxLength = 120,
                    },
                    ["isAdministrator"] = new()
                    {
                        Default = false,
                    },
                },
            },
            ["TeamNameRequest"] = new()
            {
                Properties =
                {
                    ["name"] = new()
                    {
                        NotNull = true,
                        MaxLength = 120,
                    },
                },
            },
            ["EmailRetryReceipt"] = new()
            {
                Properties =
                {
                    ["status"] = new()
                    {
                        Enum = ["queued", "sent", "failed"],
                    },
                },
            },
            ["CreateTeamRequest"] = new()
            {
                Optional = ["creationId"],
                Properties =
                {
                    ["name"] = new()
                    {
                        NotNull = true,
                        MaxLength = 120,
                    },
                },
            },
            ["SetCoachesRequest"] = new()
            {
                Properties =
                {
                    ["memberIds"] = new()
                    {
                        NotNull = true,
                    },
                },
            },
        },
    };
}
