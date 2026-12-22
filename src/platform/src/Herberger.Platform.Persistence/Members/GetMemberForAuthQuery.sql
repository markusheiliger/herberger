SELECT id, email::text AS email, display_name, is_administrator, status, password_hash, security_stamp,
       notification_emails_enabled, access_failed_count, lockout_end, invited_by, invited_at,
       activated_at, revoked_at, version
FROM app.member
WHERE (@Id::uuid IS NOT NULL AND id = @Id)
   OR (@Id::uuid IS NULL AND email = @Email::citext);
