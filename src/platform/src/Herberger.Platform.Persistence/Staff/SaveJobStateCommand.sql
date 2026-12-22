WITH saved AS (
    UPDATE app.job
    SET state = @State, attempt_count = @AttemptCount, failure_reason = @FailureReason, version = version + 1
    WHERE id = @Id AND version = @ExpectedVersion
    RETURNING 1
)
SELECT EXISTS (SELECT 1 FROM saved);
