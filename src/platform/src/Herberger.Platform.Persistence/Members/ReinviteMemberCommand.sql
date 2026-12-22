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
RETURNING version;
