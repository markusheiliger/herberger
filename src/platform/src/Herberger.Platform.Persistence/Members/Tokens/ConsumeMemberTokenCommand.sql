UPDATE app.member_token
SET used_at = @Now
WHERE token_hash = @TokenHash AND purpose = @Purpose AND used_at IS NULL AND expires_at > @Now
RETURNING member_id;
