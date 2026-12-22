SELECT pg_advisory_xact_lock(202612210001);

WITH member AS (
    INSERT INTO app.member (id, email, display_name, is_administrator, status, security_stamp, invited_at)
    SELECT @Id, @Email, @DisplayName, true, @Status, @SecurityStamp, @InvitedAt
    WHERE NOT EXISTS (SELECT 1 FROM app.member WHERE is_administrator AND status <> 'revoked')
    RETURNING id
),
token AS (
    INSERT INTO app.member_token (id, member_id, purpose, token_hash, expires_at)
    SELECT @TokenId, id, @Purpose, @TokenHash, @TokenExpiresAt FROM member
    RETURNING 1
)
SELECT EXISTS (SELECT 1 FROM member) AND EXISTS (SELECT 1 FROM token);
