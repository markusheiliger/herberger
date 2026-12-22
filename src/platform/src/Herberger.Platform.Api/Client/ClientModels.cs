using Herberger.Platform.Persistence.Matches;
using Herberger.Platform.Persistence.Teams;
using Herberger.Platform.Persistence.Videos;

namespace Herberger.Platform.Api.Client;

public sealed record TokenRequest(string? Email, string? Password);

public sealed record RefreshRequest(string? RefreshToken);

/// <summary>A one-hour access token and a 14-day refresh token that rotates on use (research R2).</summary>
public sealed record TokenResponse(string TokenType, string AccessToken, long ExpiresIn, string RefreshToken);

public sealed record ClientNotificationSettingsRequest(bool? NotificationEmailsEnabled);

/// <summary>A team as a coach sees it.</summary>
public sealed record ClientTeamResponse(Guid Id, string Name)
{
    public static ClientTeamResponse From(TeamRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new(row.Id, row.Name);
    }
}

public sealed record MatchRequest(string? Title, DateTimeOffset? KickoffAt, string? Notes);

public sealed record MatchResponse(Guid Id, Guid TeamId, string Title, DateTimeOffset? KickoffAt, string? Notes, DateTimeOffset CreatedAt, int Version)
{
    public static MatchResponse From(MatchRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new(row.Id, row.TeamId, row.Title, row.KickoffAt, row.Notes, row.CreatedAt, row.Version);
    }
}

/// <summary>A video without its object-store keys (FR-022).</summary>
public sealed record VideoResponse(
    Guid Id,
    Guid MatchId,
    string OriginalFileName,
    string InspectionState,
    string? RejectionReason,
    string? Container,
    string? VideoCodec,
    string? AudioCodec,
    long? DurationMs,
    int? Width,
    int? Height,
    double? FrameRate,
    long SizeBytes,
    DateTimeOffset CreatedAt)
{
    public static VideoResponse From(VideoRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new(row.Id, row.MatchId, row.OriginalFileName, row.InspectionState, row.RejectionReason, row.Container, row.VideoCodec,
            row.AudioCodec, row.DurationMs, row.Width, row.Height, row.FrameRate, row.SizeBytes, row.CreatedAt);
    }
}

public sealed record VideoUploadCompletedResponse(Guid VideoId, string InspectionState);
