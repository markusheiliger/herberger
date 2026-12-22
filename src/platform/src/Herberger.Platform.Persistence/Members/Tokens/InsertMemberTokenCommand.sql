INSERT INTO app.member_token (id, member_id, purpose, token_hash, expires_at)
VALUES (@Id, @MemberId, @Purpose, @TokenHash, @ExpiresAt);
