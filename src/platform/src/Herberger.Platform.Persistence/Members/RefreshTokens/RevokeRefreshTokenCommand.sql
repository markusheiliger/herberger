UPDATE app.member_refresh_token
SET revoked_at = @Now
WHERE token_hash = @TokenHash AND revoked_at IS NULL;
