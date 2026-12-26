-- Serialize by member before taking the statement snapshot used for replay revocation.
SELECT m.id
FROM app.member m
JOIN app.member_refresh_token t ON t.member_id = m.id
WHERE t.token_hash = @TokenHash
FOR UPDATE OF m;

WITH presented AS (
    SELECT t.id, t.member_id, t.revoked_at, t.expires_at, t.replaced_by
    FROM app.member_refresh_token t
    JOIN app.member m ON m.id = t.member_id
    WHERE t.token_hash = @TokenHash AND m.status = 'active'
    FOR UPDATE OF t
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
