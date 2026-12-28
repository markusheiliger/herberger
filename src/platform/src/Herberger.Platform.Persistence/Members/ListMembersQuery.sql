SELECT id, email::text AS email, display_name, is_administrator, status, invited_at, activated_at, revoked_at, version
FROM app.member
WHERE (NOT @EligibleForCoaching OR status <> 'revoked')
  AND (@AfterCreatedAt::timestamptz IS NULL OR (invited_at, id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY invited_at, id
LIMIT @Limit;
