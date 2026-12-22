UPDATE app.member_refresh_token
SET revoked_at = @Now
WHERE member_id = @MemberId AND revoked_at IS NULL;
