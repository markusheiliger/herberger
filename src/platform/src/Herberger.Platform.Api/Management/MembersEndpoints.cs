using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Http;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Email.Outbox;
using Herberger.Platform.Persistence.Email;
using Herberger.Platform.Persistence.Members;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Api.Management;

/// <summary>
/// Member administration (contracts/management-api.md § Members). Changes that can remove administrator access
/// run under the administrator lock and a guarded update, so the club always keeps an active administrator
/// (FR-012). Invitation emails are queued in the same transaction as the change (FR-008).
/// </summary>
public static class MembersEndpoints
{
    public static RouteGroupBuilder MapMembers(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapGet("/members", ListAsync).Produces<PageResponse<MemberResponse>>();
        group.MapGet("/members/{id:guid}", GetAsync).Produces<MemberResponse>().ProducesProblem(StatusCodes.Status404NotFound);
        group.MapPost("/members/invitations", InviteAsync).Produces<MemberResponse>(StatusCodes.Status201Created);
        group.MapPatch("/members/{id:guid}", UpdateAsync).Produces<MemberResponse>();
        group.MapPost("/members/{id:guid}/revoke", RevokeAsync).Produces<MemberResponse>();
        group.MapPost("/members/{id:guid}/reinvite", ReinviteAsync).Produces<MemberResponse>();
        return group;
    }

    private static async Task<IResult> ListAsync(
        bool? eligibleForCoaching, [AsParameters] PageParameters paging, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        var result = await database.ReadAsync(s => new ListMembersQuery(page, eligibleForCoaching == true).ExecuteAsync(s, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        return TypedResults.Ok(result.ToResponse(MemberResponse.From));
    }

    private static async Task<IResult> GetAsync(Guid id, HttpContext http, PlatformDatabase database, CancellationToken cancellationToken)
    {
        var member = await database.ReadAsync(s => GetMemberForAuthQuery.ById(id).ExecuteAsync(s, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        if (member is null)
        {
            return ProblemMapping.Problem(ProblemTypes.NotFound, "This member doesn't exist. Reload the list to see the current state.");
        }

        ETags.Set(http.Response, member.Version);
        return TypedResults.Ok(MemberResponse.From(member));
    }

    private static async Task<IResult> InviteAsync(
        InviteMemberRequest request, HttpContext http, PlatformDatabase database, MemberTokenService tokens, EmailOutbox outbox,
        TimeProvider time, CancellationToken cancellationToken)
    {
        var invalid = FieldErrors.From(
            ("email", Member.ValidateEmail(request.Email)),
            ("displayName", Member.ValidateDisplayName(request.DisplayName)),
            ("creationId", request.CreationId == Guid.Empty ? DomainError.Validation("Use a non-empty creation ID.") : null));
        if (invalid is not null)
        {
            return invalid;
        }

        var member = Member.Invite(request.Email!, request.DisplayName!, request.IsAdministrator, http.GetCurrentMember().Id, time, request.CreationId).Value!;
        return await AdministratorWrite.ExecuteAsync(http, database,
            async session =>
            {
                if (!await new InviteMemberCommand(member).ExecuteAsync(session, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }

                await QueueInvitationAsync(session, member, tokens, outbox, cancellationToken).ConfigureAwait(false);
                return true;
            },
            created =>
            {
                if (!created)
                {
                    return ProblemMapping.Problem(
                        ProblemTypes.Conflict, "This invitation conflicts with an existing member. Find them in the member list or use a different email address.");
                }

                ETags.Set(http.Response, member.Version);
                return TypedResults.Created(new Uri($"{Routing.ApiRoutes.Management}/members/{member.Id}", UriKind.Relative), MemberResponse.From(member));
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static Task<IResult> UpdateAsync(Guid id, UpdateMemberRequest request, HttpContext http, PlatformDatabase database, CancellationToken cancellationToken) =>
        ChangeAsync(
            id, http, database, lockAdministrators: true, lockCoachRoster: false,
            (member, administrators) => member.SetAdministratorAccess(request.IsAdministrator, administrators),
            (session, member, expected) => new SetAdministratorAccessCommand(member.Id, member.IsAdministrator, member.SecurityStamp, expected).ExecuteAsync(session, cancellationToken),
            cancellationToken);

    private static Task<IResult> RevokeAsync(Guid id, HttpContext http, PlatformDatabase database, TimeProvider time, CancellationToken cancellationToken) =>
        ChangeAsync(
            id, http, database, lockAdministrators: true, lockCoachRoster: true,
            (member, administrators) => member.Revoke(time.GetUtcNow(), administrators),
            (session, member, expected) => new RevokeMemberCommand(member.Id, member.SecurityStamp, member.RevokedAt!.Value, expected).ExecuteAsync(session, cancellationToken),
            cancellationToken);

    private static Task<IResult> ReinviteAsync(
        Guid id, HttpContext http, PlatformDatabase database, MemberTokenService tokens, EmailOutbox outbox, TimeProvider time,
        CancellationToken cancellationToken) =>
        ChangeAsync(
            id, http, database, lockAdministrators: false, lockCoachRoster: true,
            (member, _) => member.Reinvite(http.GetCurrentMember().Id, time.GetUtcNow()),
            async (session, member, expected) =>
            {
                var version = await new ReinviteMemberCommand(member.Id, member.InvitedBy!.Value, member.SecurityStamp, member.InvitedAt, expected)
                    .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                if (version is not null)
                {
                    await QueueInvitationAsync(session, member, tokens, outbox, cancellationToken).ConfigureAwait(false);
                }

                return version;
            },
            cancellationToken);

    /// <summary>
    /// Loads the member, applies the domain change, and saves it with the version from <c>If-Match</c>, all in
    /// one transaction.
    /// </summary>
    private static async Task<IResult> ChangeAsync(
        Guid id,
        HttpContext http,
        PlatformDatabase database,
        bool lockAdministrators,
        bool lockCoachRoster,
        Func<Member, int, Result> change,
        Func<DbSession, Member, int, Task<int?>> save,
        CancellationToken cancellationToken)
    {
        if (!ETags.TryGetExpectedVersion(http.Request, out var expected, out var problem))
        {
            return problem!;
        }

        return await AdministratorWrite.ExecuteAsync<(IResult? Outcome, Member? Member)>(http, database,
            async session =>
            {
                var member = await GetMemberForAuthQuery.ById(id).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                if (member is null)
                {
                    return (ProblemMapping.Problem(ProblemTypes.NotFound, "This member doesn't exist. Reload the list to see the current state."), null);
                }

                if (member.Version != expected)
                {
                    return (ETags.Stale(), null);
                }

                var administrators = await CountActiveAdministratorsQuery.ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                var result = change(member, administrators);
                if (!result.IsSuccess)
                {
                    return (ProblemMapping.FromError(result.Error!), null);
                }

                var version = await save(session, member, expected).ConfigureAwait(false);
                if (version is null)
                {
                    return (ETags.Stale(), null);
                }

                member.Version = version.Value;
                return (null, member);
            },
            result =>
            {
                var (outcome, member) = result;
                if (outcome is not null)
                {
                    return outcome;
                }

                ETags.Set(http.Response, member!.Version);
                return TypedResults.Ok(MemberResponse.From(member));
            },
            cancellationToken, lockAdministrators, lockCoachRoster, updatesMember: true).ConfigureAwait(false);
    }

    private static async Task QueueInvitationAsync(DbSession session, Member member, MemberTokenService tokens, EmailOutbox outbox, CancellationToken cancellationToken)
    {
        var issued = await tokens.IssueAsync(session, member.Id, MemberTokenPurpose.Invitation, cancellationToken).ConfigureAwait(false);
        await outbox.EnqueueAsync(
            session,
            EmailTemplate.Invitation,
            member.Email,
            new Dictionary<string, string?> { ["displayName"] = member.DisplayName, ["token"] = issued.Token },
            cancellationToken).ConfigureAwait(false);
    }
}
