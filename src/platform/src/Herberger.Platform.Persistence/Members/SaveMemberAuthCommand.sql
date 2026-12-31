UPDATE app.member
SET email = @Email,
    password_hash = @PasswordHash,
    security_stamp = @SecurityStamp,
    access_failed_count = @AccessFailedCount,
    lockout_end = @LockoutEnd,
    status = @Status,
    activated_at = @ActivatedAt,
    version = version + 1
WHERE id = @Id AND (@ExpectedVersion::int IS NULL OR version = @ExpectedVersion);
