UPDATE app.member
SET status = 'active',
    password_hash = @PasswordHash,
    security_stamp = @SecurityStamp,
    activated_at = @ActivatedAt,
    access_failed_count = 0,
    lockout_end = NULL,
    version = version + 1
WHERE id = @Id AND status = 'invited';
