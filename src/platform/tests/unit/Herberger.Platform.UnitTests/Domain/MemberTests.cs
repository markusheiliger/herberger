using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Members;
using Microsoft.Extensions.Time.Testing;

namespace Herberger.Platform.UnitTests.Domain;

/// <summary>data-model.md Member.status transitions, security-stamp rotation and the last-administrator rule (FR-012).</summary>
public sealed class MemberTests
{
    private static readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
    private static readonly Guid _administratorId = Guid.NewGuid();

    [Fact]
    public void Invite_creates_an_invited_member_with_the_requested_access()
    {
        var result = Member.Invite("  coach@example.org ", " Alex Coach ", isAdministrator: false, _administratorId, _time);

        Assert.True(result.IsSuccess);
        var member = result.Value!;
        Assert.Equal((MemberStatus.Invited, "coach@example.org", "Alex Coach", false, _administratorId), (member.Status, member.Email, member.DisplayName, member.IsAdministrator, member.InvitedBy));
        Assert.Null(member.PasswordHash);
    }

    [Theory]
    [InlineData("not-an-address", "Name")]
    [InlineData("", "Name")]
    [InlineData("coach@example.org", "")]
    public void Invite_rejects_invalid_email_or_display_name(string email, string displayName)
    {
        var result = Member.Invite(email, displayName, isAdministrator: false, null, _time);

        Assert.Equal(ErrorCodes.ValidationFailed, result.Error?.Code);
    }

    [Fact]
    public void Invite_rejects_a_display_name_over_120_characters() =>
        Assert.False(Member.Invite("a@example.org", new string('x', 121), false, null, _time).IsSuccess);

    [Fact]
    public void Invited_member_activates_once_and_gets_a_new_stamp()
    {
        var member = Invited();
        var stamp = member.SecurityStamp;

        Assert.True(member.Activate("hash", _time.GetUtcNow()).IsSuccess);
        Assert.Equal(MemberStatus.Active, member.Status);
        Assert.NotEqual(stamp, member.SecurityStamp);
        Assert.Equal(ErrorCodes.Conflict, member.Activate("hash", _time.GetUtcNow()).Error?.Code);
    }

    [Fact]
    public void Revoked_member_cannot_activate() =>
        Assert.False(Revoked().Activate("hash", _time.GetUtcNow()).IsSuccess);

    [Fact]
    public void Invitation_can_be_withdrawn_and_active_member_revoked_rotating_the_stamp()
    {
        foreach (var member in new[] { Invited(), Active() })
        {
            var stamp = member.SecurityStamp;

            Assert.True(member.Revoke(_time.GetUtcNow(), activeAdministratorCount: 2).IsSuccess);
            Assert.Equal(MemberStatus.Revoked, member.Status);
            Assert.NotEqual(stamp, member.SecurityStamp);
            Assert.Equal(_time.GetUtcNow(), member.RevokedAt);
        }
    }

    [Fact]
    public void Revoked_member_cannot_be_revoked_again() =>
        Assert.Equal(ErrorCodes.Conflict, Revoked().Revoke(_time.GetUtcNow(), 2).Error?.Code);

    [Fact]
    public void Only_revoked_members_can_be_reinvited_which_clears_the_password()
    {
        var revoked = Revoked();

        Assert.True(revoked.Reinvite(_administratorId, _time.GetUtcNow()).IsSuccess);
        Assert.Equal((MemberStatus.Invited, (string?)null, (DateTimeOffset?)null), (revoked.Status, revoked.PasswordHash, revoked.RevokedAt));
        Assert.False(Active().Reinvite(_administratorId, _time.GetUtcNow()).IsSuccess);
        Assert.False(Invited().Reinvite(_administratorId, _time.GetUtcNow()).IsSuccess);
    }

    [Fact]
    public void Changing_administrator_access_rotates_the_stamp_and_unchanged_access_does_not()
    {
        var member = Active();
        var stamp = member.SecurityStamp;

        Assert.True(member.SetAdministratorAccess(false, activeAdministratorCount: 1).IsSuccess);
        Assert.Equal(stamp, member.SecurityStamp);

        Assert.True(member.SetAdministratorAccess(true, activeAdministratorCount: 1).IsSuccess);
        Assert.True(member.IsAdministrator);
        Assert.NotEqual(stamp, member.SecurityStamp);

        stamp = member.SecurityStamp;
        Assert.True(member.SetAdministratorAccess(false, activeAdministratorCount: 2).IsSuccess);
        Assert.False(member.IsAdministrator);
        Assert.NotEqual(stamp, member.SecurityStamp);
    }

    [Fact]
    public void Active_member_can_change_password_rotating_the_stamp()
    {
        var member = Active();
        var stamp = member.SecurityStamp;

        Assert.True(member.ChangePassword("new-hash").IsSuccess);
        Assert.Equal("new-hash", member.PasswordHash);
        Assert.NotEqual(stamp, member.SecurityStamp);
    }

    [Fact]
    public void Password_change_requires_an_active_member()
    {
        foreach (var member in new[] { Invited(), Revoked() })
        {
            var before = (member.PasswordHash, member.SecurityStamp);

            Assert.Equal(ErrorCodes.Conflict, member.ChangePassword("new-hash").Error?.Code);
            Assert.Equal(before, (member.PasswordHash, member.SecurityStamp));
        }
    }

    [Fact]
    public void Last_active_administrator_cannot_lose_access_or_be_revoked()
    {
        var administrator = Active(isAdministrator: true);

        Assert.Equal(ErrorCodes.LastAdministrator, administrator.SetAdministratorAccess(false, activeAdministratorCount: 1).Error?.Code);
        Assert.Equal(ErrorCodes.LastAdministrator, administrator.Revoke(_time.GetUtcNow(), activeAdministratorCount: 1).Error?.Code);
        Assert.True(administrator.IsAdministrator);
        Assert.Equal(MemberStatus.Active, administrator.Status);
    }

    [Fact]
    public void Administrator_can_lose_access_while_another_active_administrator_exists()
    {
        var administrator = Active(isAdministrator: true);

        Assert.True(administrator.SetAdministratorAccess(false, activeAdministratorCount: 2).IsSuccess);
        Assert.False(administrator.IsAdministrator);
    }

    [Fact]
    public void Invited_administrator_does_not_count_as_the_last_administrator() =>
        Assert.True(Invited(isAdministrator: true).Revoke(_time.GetUtcNow(), activeAdministratorCount: 1).IsSuccess);

    private static Member Invited(bool isAdministrator = false) =>
        Member.Invite($"{Guid.NewGuid():N}@example.org", "Member", isAdministrator, _administratorId, _time).Value!;

    private static Member Active(bool isAdministrator = false)
    {
        var member = Invited(isAdministrator);
        member.Activate("hash", _time.GetUtcNow());
        return member;
    }

    private static Member Revoked()
    {
        var member = Active();
        member.Revoke(_time.GetUtcNow(), activeAdministratorCount: 2);
        return member;
    }
}
