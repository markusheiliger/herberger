SELECT id, email::text AS email, display_name, is_administrator, status, password_hash, security_stamp,
       notification_emails_enabled, access_failed_count, lockout_end, invited_by, invited_at,
       activated_at, revoked_at, version
FROM app.member
WHERE is_administrator AND status = 'active'
ORDER BY invited_at, id;
