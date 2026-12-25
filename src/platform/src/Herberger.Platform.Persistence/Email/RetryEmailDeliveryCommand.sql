WITH target AS (
    SELECT id, status FROM app.email_delivery WHERE id = @Id
),
receipt AS (
    SELECT 1 FROM app.email_retry WHERE delivery_id = @Id AND id = @OperationId
),
retried AS (
    UPDATE app.email_delivery d
    SET status = 'queued', attempt_count = 0, next_attempt_at = @Now, last_error = NULL
    FROM target t
    WHERE d.id = t.id AND t.status = 'failed' AND NOT EXISTS (SELECT 1 FROM receipt)
    RETURNING d.id
),
superseded AS (
    UPDATE app.email_retry r SET superseded = true
    FROM retried d WHERE r.delivery_id = d.id AND NOT r.superseded
),
recorded AS (
    INSERT INTO app.email_retry (delivery_id, id)
    SELECT id, @OperationId FROM retried WHERE @OperationId::uuid IS NOT NULL
)
SELECT EXISTS (SELECT 1 FROM target) AS found,
       EXISTS (SELECT 1 FROM retried) OR EXISTS (SELECT 1 FROM receipt) AS retried;
