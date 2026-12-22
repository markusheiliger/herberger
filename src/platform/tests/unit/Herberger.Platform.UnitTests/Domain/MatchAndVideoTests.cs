using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Matches;
using Herberger.Platform.Domain.Media;
using Microsoft.Extensions.Time.Testing;

namespace Herberger.Platform.UnitTests.Domain;

/// <summary>data-model.md Match and Video rules: title and notes limits, archiving, and inspection transitions (FR-025, FR-026).</summary>
public sealed class MatchAndVideoTests
{
    private static readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
    private static readonly MediaProperties _h264 = new("matroska,webm", "h264", "aac", 2000, 1920, 1080, 25);

    [Fact]
    public void Match_trims_its_title_keeps_notes_as_plain_text_and_drops_blank_notes()
    {
        var match = Match.Create(Guid.NewGuid(), "  Home game ", null, "<b>Press high</b>", Guid.NewGuid(), _time).Value!;
        var blank = Match.Create(Guid.NewGuid(), "Away game", null, "   ", Guid.NewGuid(), _time).Value!;

        Assert.Equal(("Home game", "<b>Press high</b>"), (match.Title, match.Notes));
        Assert.Null(blank.Notes);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    [InlineData("Valid", "notes-too-long")]
    public void Match_rejects_an_invalid_title_or_overlong_notes(string? title, string? notes)
    {
        var result = Match.Create(Guid.NewGuid(), title, null, notes == "notes-too-long" ? new string('x', Match.NotesMaxLength + 1) : notes, Guid.NewGuid(), _time);

        Assert.Equal(ErrorCodes.ValidationFailed, result.Error?.Code);
    }

    [Fact]
    public void Match_title_may_be_200_characters_but_not_201()
    {
        Assert.Null(Match.ValidateTitle(new string('x', 200)));
        Assert.NotNull(Match.ValidateTitle(new string('x', 201)));
    }

    [Fact]
    public void Match_archives_once()
    {
        var match = Match.Create(Guid.NewGuid(), "Home game", null, null, Guid.NewGuid(), _time).Value!;

        Assert.True(match.Archive(_time.GetUtcNow()).IsSuccess);
        Assert.Equal(ErrorCodes.Conflict, match.Archive(_time.GetUtcNow()).Error?.Code);
        Assert.True(match.IsArchived);
    }

    [Fact]
    public void Pending_video_is_accepted_once_and_then_may_be_analysed()
    {
        var video = Pending();

        Assert.True(video.Accept("media/x/playback.mp4", _h264).IsSuccess);
        Assert.Equal((InspectionState.Accepted, "media/x/playback.mp4", true), (video.InspectionState, video.PlaybackKey, video.MayBeAnalysed));
        Assert.Equal(ErrorCodes.Conflict, video.Reject("Too late", null).Error?.Code);
    }

    [Fact]
    public void Rejected_video_needs_a_reason_and_cannot_be_analysed()
    {
        var video = Pending();

        Assert.Equal(ErrorCodes.ValidationFailed, video.Reject("  ", null).Error?.Code);
        Assert.True(video.Reject("Unsupported codec", null).IsSuccess);
        Assert.Equal((InspectionState.Rejected, "Unsupported codec", false), (video.InspectionState, video.RejectionReason, video.MayBeAnalysed));
        Assert.Equal(ErrorCodes.Conflict, video.Accept("media/x/playback.mp4", _h264).Error?.Code);
    }

    [Fact]
    public void Deleted_video_cannot_be_analysed()
    {
        var video = Pending();
        video.Accept("media/x/playback.mp4", _h264);

        Assert.True(video.Delete(_time.GetUtcNow()).IsSuccess);
        Assert.False(video.MayBeAnalysed);
        Assert.Equal(ErrorCodes.Conflict, video.Delete(_time.GetUtcNow()).Error?.Code);
    }

    private static Video Pending() => new()
    {
        Id = Guid.NewGuid(),
        MatchId = Guid.NewGuid(),
        UploadedBy = Guid.NewGuid(),
        OriginalFileName = "game.mkv",
        SourceKey = "media/x/source",
    };
}
