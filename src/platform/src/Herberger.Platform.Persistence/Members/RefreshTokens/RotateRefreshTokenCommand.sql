WITH presented AS (
    SELECT id, member_id, revoked_at, expires_at, replaced_by
    FROM app.member_refresh_token
    WHERE token_hash = @TokenHash
    FOR UPDATE
),
reused AS (
    UPDATE app.member_refresh_token t
    SET revoked_at = @Now
    FROM presented p
    WHERE p.replaced_by IS NOT NULL AND t.member_id = p.member_id AND t.revoked_at IS NULL
    RETURNING 1
),
issued AS (
    INSERT INTO app.member_refresh_token (id, member_id, token_hash, expires_at, created_at)
    SELECT @NewId, member_id, @NewTokenHash, @NewExpiresAt, @Now
    FROM presented
    WHERE revoked_at IS NULL AND expires_at > @Now
    RETURNING id, member_id
),
rotated AS (
    UPDATE app.member_refresh_token t
    SET revoked_at = @Now, replaced_by = i.id
    FROM presented p, issued i
    WHERE t.id = p.id
    RETURNING 1
)
SELECT member_id FROM issued;
