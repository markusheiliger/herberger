using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Matches;
using Microsoft.Extensions.Time.Testing;

namespace Herberger.Platform.UnitTests.Domain;

/// <summary>data-model.md Match rules: title and notes limits.</summary>
public sealed class MatchTests
{
    private static readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));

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
}
