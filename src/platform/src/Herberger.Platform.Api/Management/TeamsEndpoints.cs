using System.Text.Json;
using Herberger.Platform.Api.Http;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Domain.Teams;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Teams;
using Herberger.Platform.Processing.Workflows;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.Api.Management;

/// <summary>
/// Team administration (contracts/management-api.md § Teams). Any member who isn't revoked can coach a team,
/// administrators included; changes reach coaches on their next request.
/// </summary>
public static class TeamsEndpoints
{
    private const string DuplicateName = "An active team already has this name. Choose a different name.";
    private const int MaxCoachEntries = 500;
    private const int MaxCoachBytes = 32 * 1024;

    public static RouteGroupBuilder MapTeams(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapGet("/teams", ListAsync).Produces<PageResponse<TeamResponse>>();
        group.MapPost("/teams", CreateAsync).Produces<TeamResponse>(StatusCodes.Status201Created);
        group.MapGet("/teams/{id:guid}", GetAsync).Produces<TeamResponse>();
        group.MapPatch("/teams/{id:guid}", RenameAsync).Produces<TeamResponse>();
        group.MapPost("/teams/{id:guid}/archive", ArchiveAsync).Produces<TeamResponse>();
        group.MapGet("/teams/{id:guid}/coaches", ListCoachesAsync).Produces<PageResponse<MemberResponse>>();
        group.MapPut("/teams/{id:guid}/coaches", SetCoachesAsync).Accepts<SetCoachesRequest>("application/json").Produces<TeamResponse>();
        return group;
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
            return TeamNotFound();
        }

        ETags.Set(http.Response, row.Version);
        return TypedResults.Ok(TeamResponse.From(row));
    }

    private static async Task<IResult> ListCoachesAsync(Guid id, [AsParameters] PageParameters paging, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        var coaches = await database.ReadAsync(
            async session => await new GetTeamQuery(id).ExecuteAsync(session, cancellationToken).ConfigureAwait(false) is null
                ? null
                : await new ListTeamCoachesQuery(id, page).ExecuteAsync(session, cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);
        return coaches is null ? TeamNotFound() : TypedResults.Ok(coaches.ToResponse(MemberResponse.From));
    }

    private static async Task<IResult> CreateAsync(CreateTeamRequest request, HttpContext http, PlatformDatabase database, TimeProvider time, CancellationToken cancellationToken)
    {
        var created = Team.Create(request.Name!, time, request.CreationId);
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
            return ProblemMapping.Problem(ProblemTypes.Conflict, request.CreationId is null
                ? DuplicateName
                : "A team already uses this ID or active name. Find it in the team list or choose a different name.");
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
    private static async Task<IResult> ArchiveAsync(
        Guid id, HttpContext http, PlatformDatabase database, AnalysisRequests analyses, TimeProvider time, CancellationToken cancellationToken)
    {
        IReadOnlyList<Guid> withdrawn = [];
        var result = await ChangeAsync(
            id,
            http,
            database,
            async (session, expected) =>
            {
                if (await new ArchiveTeamCommand(id, time.GetUtcNow(), expected).ExecuteAsync(session, cancellationToken).ConfigureAwait(false) is null)
                {
                    return ETags.Stale();
                }

                withdrawn = await AnalysisRequests.WithdrawAsync(session, WithdrawAnalysisCommand.ForTeam(id, time.GetUtcNow()), cancellationToken)
                    .ConfigureAwait(false);
                return null;
            },
            cancellationToken).ConfigureAwait(false);
        await analyses.WakeAsync(withdrawn).ConfigureAwait(false);
        return result;
    }

    private static async Task<IResult> SetCoachesAsync(
        Guid id, HttpContext http, PlatformDatabase database, TimeProvider time, IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json,
        CancellationToken cancellationToken)
    {
        if (http.Request.ContentLength > MaxCoachBytes)
        {
            return CoachRosterTooLarge();
        }

        var bytes = new byte[MaxCoachBytes + 1];
        var length = await http.Request.Body.ReadAtLeastAsync(bytes, bytes.Length, throwIfEndOfStream: false, cancellationToken).ConfigureAwait(false);
        if (length > MaxCoachBytes)
        {
            return CoachRosterTooLarge();
        }

        IReadOnlyList<Guid>? memberIds;
        try
        {
            memberIds = JsonSerializer.Deserialize<SetCoachesRequest>(bytes.AsSpan(0, length), json.Value.SerializerOptions)?.MemberIds;
        }
        catch (JsonException)
        {
            return FieldErrors.ForField("memberIds", "Send a valid JSON list of member IDs.");
        }

        if (memberIds is null)
        {
            return FieldErrors.ForField("memberIds", "List the members who coach this team; send an empty list for none.");
        }

        if (memberIds.Count > MaxCoachEntries)
        {
            return FieldErrors.ForField("memberIds", "Select at most 500 coaches.");
        }

        return await ChangeAsync(id, http, database, async (session, expected) =>
        {
            var result = await new SetTeamCoachesCommand(id, memberIds, time.GetUtcNow(), expected).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
            return result.IsSuccess
                ? null
                : result.Error!.Code == Domain.Common.ErrorCodes.ValidationFailed
                    ? FieldErrors.ForField("memberIds", result.Error.Message)
                    : ETags.Stale();
        }, cancellationToken).ConfigureAwait(false);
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
                    return (TeamNotFound(), null);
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

    private static IResult CoachRosterTooLarge() =>
        ProblemMapping.Problem(ProblemTypes.TooLarge, "The coach roster exceeds 32 KiB. Select fewer coaches and try again.");

    private static IResult TeamNotFound() =>
        ProblemMapping.Problem(ProblemTypes.NotFound, "This team doesn't exist. Reload the list to see the current state.");
}
