SELECT id, occurred_at, caller_kind, caller_id, operation, reason
FROM app.access_denial
WHERE occurred_at >= @Cutoff
  AND (@AfterCreatedAt::timestamptz IS NULL OR (occurred_at, id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY occurred_at, id
LIMIT @Limit;
