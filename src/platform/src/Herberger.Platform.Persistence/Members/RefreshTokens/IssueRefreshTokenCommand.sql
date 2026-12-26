INSERT INTO app.member_refresh_token (id, member_id, token_hash, expires_at, created_at)
SELECT @Id, id, @TokenHash, @ExpiresAt, @Now
FROM app.member
WHERE id = @MemberId AND status = 'active' AND security_stamp = @SecurityStamp
FOR UPDATE;
