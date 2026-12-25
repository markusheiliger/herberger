SELECT id, email::text AS email FROM app.member
WHERE is_administrator AND status = 'active' AND notification_emails_enabled
  AND (@AfterMemberId::uuid IS NULL OR id > @AfterMemberId)
ORDER BY id LIMIT @BatchSize
