SELECT id, display_name, contact_email::text AS contact_email, status, registered_by, registered_at, revoked_by, revoked_at, last_seen_at,
    CASE WHEN status = 'revoked' THEN
        CASE WHEN NOT EXISTS (SELECT 1 FROM app.job_attempt a WHERE a.manager_id = m.id AND a.ended_at IS NULL) THEN 'completed'
             WHEN settlement_retrying THEN 'retrying' ELSE 'pending'
        END
    END AS settlement_status
FROM app.staff_manager m
WHERE (@AfterCreatedAt::timestamptz IS NULL OR (registered_at, id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY registered_at, id
LIMIT @Limit;
