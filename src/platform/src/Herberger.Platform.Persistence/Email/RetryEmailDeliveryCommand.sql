WITH target AS (
    SELECT id, status FROM app.email_delivery WHERE id = @Id FOR UPDATE
),
retried AS (
    UPDATE app.email_delivery d
    SET status = 'queued', attempt_count = 0, next_attempt_at = @Now, last_error = NULL
    FROM target t
    WHERE d.id = t.id AND t.status = 'failed'
    RETURNING d.id
)
SELECT EXISTS (SELECT 1 FROM target) AS found, EXISTS (SELECT 1 FROM retried) AS retried;
