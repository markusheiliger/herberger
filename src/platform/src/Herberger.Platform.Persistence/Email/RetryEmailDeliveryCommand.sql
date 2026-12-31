-- Serialize retries of one delivery. The next statement sees receipts committed before the lock was acquired.
SELECT true FROM app.email_delivery WHERE id = @Id FOR UPDATE;

WITH existing AS (
    SELECT 1 FROM app.email_retry_receipt WHERE email_delivery_id = @Id AND operation_id = @OperationId
),
retried AS (
    UPDATE app.email_delivery
    SET status = 'queued', attempt_count = 0, next_attempt_at = @Now, last_error = NULL
    WHERE id = @Id AND status = 'failed' AND NOT EXISTS (SELECT 1 FROM existing)
    RETURNING id
),
recorded AS (
    INSERT INTO app.email_retry_receipt (email_delivery_id, operation_id, status, created_at)
    SELECT id, @OperationId, 'queued', @Now FROM retried WHERE @OperationId::uuid IS NOT NULL
    RETURNING 1
)
SELECT EXISTS (SELECT 1 FROM existing) OR EXISTS (SELECT 1 FROM retried);
