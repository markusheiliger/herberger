-- After acquiring the lock, use a new statement snapshot to see any receipt created by the previous retry.
SELECT id FROM app.email_delivery WHERE id = @Id FOR UPDATE;

WITH receipt AS (
    SELECT 1 FROM app.email_retry_receipt WHERE email_delivery_id = @Id AND operation_id = @OperationId::uuid
),
retried AS (
    UPDATE app.email_delivery
    SET status = 'queued', attempt_count = 0, next_attempt_at = @Now, last_error = NULL
    WHERE id = @Id AND status = 'failed' AND NOT EXISTS (SELECT 1 FROM receipt)
    RETURNING id
),
created AS (
    INSERT INTO app.email_retry_receipt (email_delivery_id, operation_id, status, created_at)
    SELECT id, @OperationId, 'queued', @Now FROM retried WHERE @OperationId::uuid IS NOT NULL
)
SELECT EXISTS (SELECT 1 FROM receipt) OR EXISTS (SELECT 1 FROM retried);
