WITH reinvited AS (
    UPDATE app.member
    SET status = 'invited',
        invited_by = @InvitedBy,
        invited_at = @Now,
        revoked_at = NULL,
        activated_at = NULL,
        password_hash = NULL,
        access_failed_count = 0,
        lockout_end = NULL,
        security_stamp = @SecurityStamp,
        version = version + 1
    WHERE id = @Id AND version = @ExpectedVersion AND status = 'revoked'
    RETURNING id, version
),
affected_teams AS (
    UPDATE app.team t SET version = t.version + 1
    FROM app.team_assignment a JOIN reinvited r ON r.id = a.member_id
    WHERE t.id = a.team_id
)
SELECT version FROM reinvited;
