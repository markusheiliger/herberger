WITH revoked AS (
    UPDATE app.member
    SET status = 'revoked',
        revoked_at = @Now,
        security_stamp = @SecurityStamp,
        version = version + 1
    WHERE id = @Id AND version = @ExpectedVersion AND status <> 'revoked'
    AND (NOT (is_administrator AND status = 'active')
       OR EXISTS (SELECT 1 FROM app.member o WHERE o.id <> @Id AND o.is_administrator AND o.status = 'active'))
    RETURNING id, version
),
affected_teams AS (
    UPDATE app.team t SET version = t.version + 1
    FROM app.team_assignment a JOIN revoked r ON r.id = a.member_id
    WHERE t.id = a.team_id
),
voided AS (
    UPDATE app.member_token
    SET used_at = @Now
    WHERE member_id IN (SELECT id FROM revoked) AND used_at IS NULL
    RETURNING 1
),
signed_out AS (
    UPDATE app.member_refresh_token
    SET revoked_at = @Now
    WHERE member_id IN (SELECT id FROM revoked) AND revoked_at IS NULL
    RETURNING 1
)
SELECT version FROM revoked;
