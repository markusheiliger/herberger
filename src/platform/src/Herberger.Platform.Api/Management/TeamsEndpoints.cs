using Herberger.Platform.Api.Http;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Domain.Teams;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Teams;

namespace Herberger.Platform.Api.Management;

/// <summary>
/// Team administration (contracts/management-api.md § Teams). Any member who isn't revoked can coach a team,
/// administrators included; changes reach coaches on their next request.
/// </summary>
public static class TeamsEndpoints
{
    private const string DuplicateName = "An active team already has this name. Choose a different name.";
    private const string MissingTeam = "This team doesn't exist. Reload the list to see the current state.";

    public static RouteGroupBuilder MapTeams(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapGet("/teams", ListAsync).Produces<PageResponse<TeamResponse>>();
        group.MapPost("/teams", CreateAsync).Produces<TeamResponse>(StatusCodes.Status201Created);
        group.MapGet("/teams/{id:guid}", GetAsync).Produces<TeamResponse>();
        group.MapPatch("/teams/{id:guid}", RenameAsync).Produces<TeamResponse>();
        group.MapPost("/teams/{id:guid}/archive", ArchiveAsync).Produces<TeamResponse>();
        group.MapGet("/teams/{id:guid}/coaches", ListCoachesAsync).Produces<PageResponse<TeamCoachResponse>>();
        group.MapPut("/teams/{id:guid}/coaches", SetCoachesAsync).Produces<TeamResponse>();
        return group;
    }

    private static async Task<IResult> ListCoachesAsync(
        Guid id, [AsParameters] PageParameters paging, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        var roster = await database.ReadAsync(async session =>
            await new GetTeamQuery(id).ExecuteAsync(session, cancellationToken).ConfigureAwait(false) is null
                ? null
                : await new ListTeamCoachesQuery(id, page).ExecuteAsync(session, cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);
        return roster is null
            ? ProblemMapping.Problem(ProblemTypes.NotFound, MissingTeam)
            : TypedResults.Ok(roster.ToResponse(row => new TeamCoachResponse(row.Id, row.DisplayName, row.Status)));
    }

    private static async Task<IResult> ListAsync([AsParameters] PageParameters paging, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        var result = await database.ReadAsync(s => new ListTeamsQuery(null, page).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(result.ToResponse(TeamResponse.From));
    }

    private static async Task<IResult> GetAsync(Guid id, HttpContext http, PlatformDatabase database, CancellationToken cancellationToken)
    {
        var row = await database.ReadAsync(s => new GetTeamQuery(id).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return ProblemMapping.Problem(ProblemTypes.NotFound, MissingTeam);
        }

        ETags.Set(http.Response, row.Version);
        return TypedResults.Ok(TeamResponse.From(row));
    }

    private static async Task<IResult> CreateAsync(TeamNameRequest request, HttpContext http, PlatformDatabase database, TimeProvider time, CancellationToken cancellationToken)
    {
        var created = Team.Create(request.Name!, time);
        if (FieldErrors.From(("name", Team.ValidateName(request.Name))) is { } invalid)
        {
            return invalid;
        }

        var team = created.Value!;
        var row = await database.WriteAsync(
            async session => await new CreateTeamCommand(team).ExecuteAsync(session, cancellationToken).ConfigureAwait(false)
                ? await new GetTeamQuery(team.Id).ExecuteAsync(session, cancellationToken).ConfigureAwait(false)
                : null,
            cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return ProblemMapping.Problem(ProblemTypes.Conflict, DuplicateName);
        }

        ETags.Set(http.Response, row.Version);
        return TypedResults.Created(new Uri($"{Routing.ApiRoutes.Management}/teams/{row.Id}", UriKind.Relative), TeamResponse.From(row));
    }

    private static Task<IResult> RenameAsync(Guid id, TeamNameRequest request, HttpContext http, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (FieldErrors.From(("name", Team.ValidateName(request.Name))) is { } invalid)
        {
            return Task.FromResult(invalid);
        }

        return ChangeAsync(id, http, database, async (session, expected) =>
        {
            var (nameTaken, version) = await new RenameTeamCommand(id, request.Name!.Trim(), expected).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
            return nameTaken ? ProblemMapping.Problem(ProblemTypes.Conflict, DuplicateName) : version is null ? ETags.Stale() : null;
        }, cancellationToken);
    }

    /// <summary>Archives a team and withdraws its unfinished analyses (FR-026).</summary>
    private static Task<IResult> ArchiveAsync(
        Guid id, HttpContext http, PlatformDatabase database, TimeProvider time, CancellationToken cancellationToken)
    {
        return ChangeAsync(
            id,
            http,
            database,
            async (session, expected) =>
            {
                var now = time.GetUtcNow();
                if (await new ArchiveTeamCommand(id, now, expected).ExecuteAsync(session, cancellationToken).ConfigureAwait(false) is null)
                {
                    return ETags.Stale();
                }

                await WithdrawAnalysisCommand.ForTeam(id, now).ExecuteAsync(session, cancellationToken)
                    .ConfigureAwait(false);
                return null;
            },
            cancellationToken);
    }

    private static Task<IResult> SetCoachesAsync(
        Guid id, SetCoachesRequest request, HttpContext http, PlatformDatabase database, TimeProvider time, CancellationToken cancellationToken)
    {
        if (request.MemberIds is null)
        {
            return Task.FromResult(FieldErrors.ForField("memberIds", "List the members who coach this team; send an empty list for none."));
        }

        return ChangeAsync(id, http, database, async (session, expected) =>
        {
            var result = await new SetTeamCoachesCommand(id, request.MemberIds, time.GetUtcNow(), expected).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
            return result.IsSuccess
                ? null
                : result.Error!.Code == Domain.Common.ErrorCodes.ValidationFailed
                    ? FieldErrors.ForField("memberIds", result.Error.Message)
                    : ETags.Stale();
        }, cancellationToken);
    }

    /// <summary>
    /// Checks <c>If-Match</c>, that the team exists and isn't archived, applies the change, and returns the
    /// updated team. The change returns a problem, or null on success.
    /// </summary>
    private static async Task<IResult> ChangeAsync(
        Guid id, HttpContext http, PlatformDatabase database, Func<DbSession, int, Task<IResult?>> change, CancellationToken cancellationToken)
    {
        if (!ETags.TryGetExpectedVersion(http.Request, out var expected, out var problem))
        {
            return problem!;
        }

        var (outcome, row) = await database.WriteAsync<(IResult? Outcome, TeamRow? Row)>(
            async session =>
            {
                var team = await new GetTeamQuery(id).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                if (team is null)
                {
                    return (ProblemMapping.Problem(ProblemTypes.NotFound, MissingTeam), null);
                }

                if (team.ArchivedAt is not null)
                {
                    return (ProblemMapping.Problem(ProblemTypes.Conflict, "This team is archived and can't be changed. Create a new team if you need one."), null);
                }

                if (team.Version != expected)
                {
                    return (ETags.Stale(), null);
                }

                var failed = await change(session, expected).ConfigureAwait(false);
                return failed is not null
                    ? (failed, null)
                    : (null, await new GetTeamQuery(id).ExecuteAsync(session, cancellationToken).ConfigureAwait(false));
            },
            cancellationToken).ConfigureAwait(false);
        if (outcome is not null)
        {
            return outcome;
        }

        ETags.Set(http.Response, row!.Version);
        return TypedResults.Ok(TeamResponse.From(row));
    }
}
