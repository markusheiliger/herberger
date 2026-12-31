SELECT id, display_name, contact_email::text AS contact_email, status, registered_by, registered_at, revoked_by, revoked_at, last_seen_at, settlement_status
FROM app.staff_manager
WHERE (@AfterCreatedAt::timestamptz IS NULL OR (registered_at, id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY registered_at, id
LIMIT @Limit;
