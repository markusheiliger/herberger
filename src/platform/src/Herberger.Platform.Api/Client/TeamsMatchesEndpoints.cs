using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Authorization;
using Herberger.Platform.Api.Http;
using Herberger.Platform.Api.Management;
using Herberger.Platform.Domain.Authorization;
using Herberger.Platform.Domain.Matches;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Matches;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Teams;
using Herberger.Platform.Processing.Workflows;

namespace Herberger.Platform.Api.Client;

/// <summary>
/// Teams and matches for coaches (contracts/client-api.md). Every member, administrators included, reaches only
/// the teams they are assigned to; anything else is 404, so its existence isn't revealed (FR-004, FR-005).
/// </summary>
public static class TeamsMatchesEndpoints
{
    public static RouteGroupBuilder MapClientTeamsMatches(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapGet("/teams", ListTeamsAsync).Produces<PageResponse<ClientTeamResponse>>();
        group.MapGet("/teams/{teamId:guid}/matches", ListMatchesAsync).Produces<PageResponse<MatchResponse>>();
        group.MapPost("/teams/{teamId:guid}/matches", CreateMatchAsync)
            .Accepts<MatchRequest>("application/json", "*/*")
            .Produces<MatchResponse>(StatusCodes.Status201Created);
        group.MapGet("/matches/{matchId:guid}", GetMatchAsync).Produces<MatchResponse>();
        group.MapPatch("/matches/{matchId:guid}", UpdateMatchAsync).Accepts<MatchRequest>("application/json", "*/*").Produces<MatchResponse>();
        group.MapPost("/matches/{matchId:guid}/archive", ArchiveMatchAsync).Produces(StatusCodes.Status204NoContent);
        return group;
    }

    private static async Task<IResult> ListTeamsAsync(
        [AsParameters] PageParameters paging, HttpContext http, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        var memberId = http.GetCurrentMember().Id;
        var result = await database.ReadAsync(s => new ListTeamsQuery(memberId, page).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(result.ToResponse(ClientTeamResponse.From));
    }

    private static async Task<IResult> ListMatchesAsync(
        Guid teamId, [AsParameters] PageParameters paging, HttpContext http, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        if (!await MayAccessTeamAsync(teamId, http, database, cancellationToken).ConfigureAwait(false))
        {
            return await Denials.NotFoundAsync(http).ConfigureAwait(false);
        }

        var memberId = http.GetCurrentMember().Id;
        var result = await database.ReadAsync(s => new ListTeamMatchesQuery(teamId, memberId, page).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(result.ToResponse(MatchResponse.From));
    }

    private static async Task<IResult> CreateMatchAsync(
        Guid teamId, MatchRequest request, HttpContext http, PlatformDatabase database, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!await MayAccessTeamAsync(teamId, http, database, cancellationToken).ConfigureAwait(false))
        {
            return await Denials.NotFoundAsync(http).ConfigureAwait(false);
        }

        var created = Match.Create(teamId, request.Title, request.KickoffAt, request.Notes, http.GetCurrentMember().Id, time);
        if (FieldErrors.From(("title", Match.ValidateTitle(request.Title)), ("notes", Match.ValidateNotes(request.Notes))) is { } invalid)
        {
            return invalid;
        }

        var match = created.Value!;
        var row = await database.WriteAsync(
            async s =>
            {
                await new CreateMatchCommand(match).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                return await new GetMatchQuery(match.Id, null).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
        ETags.Set(http.Response, row!.Version);
        return TypedResults.Created(new Uri($"{Routing.ApiRoutes.Client}/matches/{row.Id}", UriKind.Relative), MatchResponse.From(row));
    }

    private static async Task<IResult> GetMatchAsync(Guid matchId, HttpContext http, PlatformDatabase database, CancellationToken cancellationToken)
    {
        var row = await VisibleMatchAsync(matchId, http, database, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return await Denials.NotFoundAsync(http).ConfigureAwait(false);
        }

        ETags.Set(http.Response, row.Version);
        return TypedResults.Ok(MatchResponse.From(row));
    }

    private static async Task<IResult> UpdateMatchAsync(
        Guid matchId, MatchRequest request, HttpContext http, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (await VisibleMatchAsync(matchId, http, database, cancellationToken).ConfigureAwait(false) is null)
        {
            return await Denials.NotFoundAsync(http).ConfigureAwait(false);
        }

        if (!ETags.TryGetExpectedVersion(http.Request, out var expected, out var problem))
        {
            return problem!;
        }

        if (FieldErrors.From(("title", Match.ValidateTitle(request.Title)), ("notes", Match.ValidateNotes(request.Notes))) is { } invalid)
        {
            return invalid;
        }

        var row = await database.WriteAsync(
            async s => await new UpdateMatchCommand(matchId, request.Title!.Trim(), request.KickoffAt, Match.NormalizeNotes(request.Notes), expected)
                .ExecuteAsync(s, cancellationToken).ConfigureAwait(false) is null
                    ? null
                    : await new GetMatchQuery(matchId, null).ExecuteAsync(s, cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return ETags.Stale();
        }

        ETags.Set(http.Response, row.Version);
        return TypedResults.Ok(MatchResponse.From(row));
    }

    /// <summary>Archives a match and withdraws its unfinished analyses (FR-026).</summary>
    private static async Task<IResult> ArchiveMatchAsync(
        Guid matchId, HttpContext http, PlatformDatabase database, AnalysisRequests analyses, TimeProvider time, CancellationToken cancellationToken)
    {
        var match = new GetMatchQuery(matchId, http.GetCurrentMember().Id, IncludeArchived: true);
        var row = await database.ReadAsync(s => match.ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return await Denials.NotFoundAsync(http).ConfigureAwait(false);
        }

        if (row.ArchivedAt is not null)
        {
            return TypedResults.NoContent();
        }

        if (!ETags.TryGetExpectedVersion(http.Request, out var expected, out var problem))
        {
            return problem!;
        }

        var withdrawn = await database.WriteAsync<IReadOnlyList<Guid>?>(
            async s =>
            {
                if (!await new ArchiveMatchCommand(matchId, time.GetUtcNow(), expected).ExecuteAsync(s, cancellationToken).ConfigureAwait(false))
                {
                    return (await match.ExecuteAsync(s, cancellationToken).ConfigureAwait(false))?.ArchivedAt is not null ? [] : null;
                }

                return await AnalysisRequests.WithdrawAsync(s, WithdrawAnalysisCommand.ForMatch(matchId, time.GetUtcNow()), cancellationToken).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
        if (withdrawn is null)
        {
            return ETags.Stale();
        }

        await analyses.WakeAsync(withdrawn).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    internal static async Task<bool> MayAccessTeamAsync(Guid teamId, HttpContext http, PlatformDatabase database, CancellationToken cancellationToken)
    {
        var team = await database.ReadAsync(s => new GetTeamQuery(teamId).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        return team is not null && AccessPolicy.MayAccessTeam(team.CoachIds.Contains(http.GetCurrentMember().Id), team.ArchivedAt is not null);
    }

    internal static Task<MatchRow?> VisibleMatchAsync(Guid matchId, HttpContext http, PlatformDatabase database, CancellationToken cancellationToken)
    {
        var memberId = http.GetCurrentMember().Id;
        return database.ReadAsync(s => new GetMatchQuery(matchId, memberId).ExecuteAsync(s, cancellationToken), cancellationToken);
    }
}
