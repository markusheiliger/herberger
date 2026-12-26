using System.Text.Json;
using Herberger.Platform.Api.Http;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Teams;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Teams;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.Api.Management;

/// <summary>
/// Team administration (contracts/management-api.md § Teams). Any member who isn't revoked can coach a team,
/// administrators included; changes reach coaches on their next request.
/// </summary>
public static class TeamsEndpoints
{
    private const string DuplicateName = "An active team already has this name. Choose a different name.";
    private const int MaxCoachIds = 500;
    private const int MaxCoachRequestBytes = 32 * 1024;

    public static RouteGroupBuilder MapTeams(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapGet("/teams", ListAsync).Produces<PageResponse<TeamResponse>>();
        group.MapGet("/teams/{id:guid}", GetAsync).Produces<TeamResponse>().ProducesProblem(StatusCodes.Status404NotFound);
        group.MapPost("/teams", CreateAsync).Produces<TeamResponse>(StatusCodes.Status201Created);
        group.MapPatch("/teams/{id:guid}", RenameAsync).Produces<TeamResponse>();
        group.MapPost("/teams/{id:guid}/archive", ArchiveAsync).Produces<TeamResponse>();
        group.MapGet("/teams/{id:guid}/coaches", ListCoachesAsync).Produces<PageResponse<TeamCoachRow>>();
        group.MapPut("/teams/{id:guid}/coaches", SetCoachesAsync)
            .Accepts<SetCoachesRequest>("application/json")
            .Produces<TeamResponse>()
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);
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
        var team = await database.ReadAsync(s => new GetTeamQuery(id).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (team is null)
        {
            return ProblemMapping.Problem(ProblemTypes.NotFound, "This team doesn't exist. Reload the list to see the current state.");
        }

        ETags.Set(http.Response, team.Version);
        return TypedResults.Ok(TeamResponse.From(team));
    }

    private static async Task<IResult> ListCoachesAsync(
        Guid id, [AsParameters] PageParameters paging, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        var result = await database.ReadAsync(
            async session => await new GetTeamQuery(id).ExecuteAsync(session, cancellationToken).ConfigureAwait(false) is null
                ? null
                : await new ListTeamCoachesQuery(id, page).ExecuteAsync(session, cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);
        return result is null
            ? ProblemMapping.Problem(ProblemTypes.NotFound, "This team doesn't exist. Reload the list to see the current state.")
            : TypedResults.Ok(result.ToResponse(static row => row));
    }

    private static async Task<IResult> CreateAsync(CreateTeamRequest request, HttpContext http, PlatformDatabase database, TimeProvider time, CancellationToken cancellationToken)
    {
        if (FieldErrors.From(
            ("name", Team.ValidateName(request.Name)),
            ("creationId", request.CreationId == Guid.Empty ? DomainError.Validation("Use a non-empty creation ID.") : null)) is { } invalid)
        {
            return invalid;
        }

        var team = Team.Create(request.Name!, time, request.CreationId).Value!;
        return await AdministratorWrite.ExecuteAsync(http, database,
            async session => await new CreateTeamCommand(team).ExecuteAsync(session, cancellationToken).ConfigureAwait(false)
                ? await new GetTeamQuery(team.Id).ExecuteAsync(session, cancellationToken).ConfigureAwait(false)
                : null,
            row =>
            {
                if (row is null)
                {
                    return ProblemMapping.Problem(ProblemTypes.Conflict, DuplicateName);
                }

                ETags.Set(http.Response, row.Version);
                return TypedResults.Created(new Uri($"{Routing.ApiRoutes.Management}/teams/{row.Id}", UriKind.Relative), TeamResponse.From(row));
            },
            cancellationToken).ConfigureAwait(false);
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
        Guid id, HttpContext http, PlatformDatabase database, TimeProvider time, CancellationToken cancellationToken) =>
        ChangeAsync(
            id,
            http,
            database,
            async (session, expected) => await new ArchiveTeamCommand(id, time.GetUtcNow(), expected)
                .ExecuteAsync(session, cancellationToken).ConfigureAwait(false) ? null : ETags.Stale(),
            cancellationToken);

    private static async Task<IResult> SetCoachesAsync(
        Guid id, HttpContext http, PlatformDatabase database, TimeProvider time, IOptions<JsonOptions> json, CancellationToken cancellationToken)
    {
        const string tooLarge = "The coach roster request exceeds 32 KiB. Send only the selected member IDs.";
        if (http.Request.ContentLength > MaxCoachRequestBytes)
        {
            return ProblemMapping.Problem(ProblemTypes.TooLarge, tooLarge);
        }

        if (!http.Request.HasJsonContentType())
        {
            return ProblemMapping.Problem(ProblemTypes.UnsupportedMediaType);
        }

        var bytes = new byte[MaxCoachRequestBytes + 1];
        var length = await http.Request.Body.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        if (length > MaxCoachRequestBytes)
        {
            return ProblemMapping.Problem(ProblemTypes.TooLarge, tooLarge);
        }

        SetCoachesRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<SetCoachesRequest>(bytes.AsSpan(0, length), json.Value.SerializerOptions);
        }
        catch (JsonException)
        {
            return FieldErrors.ForField("memberIds", "Send a valid JSON list of member IDs.");
        }

        if (request?.MemberIds is not { } memberIds)
        {
            return FieldErrors.ForField("memberIds", "List the members who coach this team; send an empty list for none.");
        }

        if (memberIds.Count > MaxCoachIds)
        {
            return FieldErrors.ForField("memberIds", "Choose at most 500 members to coach this team.");
        }

        return await ChangeAsync(id, http, database, async (session, expected) =>
        {
            var result = await new SetTeamCoachesCommand(id, memberIds, time.GetUtcNow(), expected).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
            return result.IsSuccess
                ? null
                : result.Error!.Code == Domain.Common.ErrorCodes.ValidationFailed
                    ? FieldErrors.ForField("memberIds", result.Error.Message)
                    : ETags.Stale();
        }, cancellationToken, lockCoachRoster: true).ConfigureAwait(false);
    }

    /// <summary>
    /// Checks <c>If-Match</c>, that the team exists and isn't archived, applies the change, and returns the
    /// updated team. The change returns a problem, or null on success.
    /// </summary>
    private static async Task<IResult> ChangeAsync(
        Guid id, HttpContext http, PlatformDatabase database, Func<DbSession, int, Task<IResult?>> change, CancellationToken cancellationToken,
        bool lockCoachRoster = false)
    {
        if (!ETags.TryGetExpectedVersion(http.Request, out var expected, out var problem))
        {
            return problem!;
        }

        return await AdministratorWrite.ExecuteAsync<(IResult? Outcome, TeamRow? Row)>(http, database,
            async session =>
            {
                var team = await new GetTeamQuery(id).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                if (team is null)
                {
                    return (ProblemMapping.Problem(ProblemTypes.NotFound, "This team doesn't exist. Reload the list to see the current state."), null);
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
            result =>
            {
                var (outcome, row) = result;
                if (outcome is not null)
                {
                    return outcome;
                }

                ETags.Set(http.Response, row!.Version);
                return TypedResults.Ok(TeamResponse.From(row));
            },
            cancellationToken, lockCoachRoster: lockCoachRoster).ConfigureAwait(false);
    }
}
