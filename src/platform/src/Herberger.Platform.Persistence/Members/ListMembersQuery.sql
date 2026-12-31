SELECT id, email::text AS email, display_name, is_administrator, status, password_hash, security_stamp,
       notification_emails_enabled, access_failed_count, lockout_end, invited_by, invited_at,
       activated_at, revoked_at, version
FROM app.member
WHERE (NOT @EligibleForCoaching OR status <> 'revoked')
  AND (@AfterCreatedAt::timestamptz IS NULL OR (invited_at, id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY invited_at, id
LIMIT @Limit;
