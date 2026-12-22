INSERT INTO app.member_refresh_token (id, member_id, token_hash, expires_at, created_at)
VALUES (@Id, @MemberId, @TokenHash, @ExpiresAt, @Now);
