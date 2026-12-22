WITH advanced AS (
    UPDATE app.analysis
    SET stage = @Stage,
        failure_reason = @FailureReason,
        stage_changed_at = CASE WHEN stage = @Stage THEN stage_changed_at ELSE @Now END
    WHERE id = @Id AND stage = ANY(@From)
    RETURNING 1
)
SELECT EXISTS (SELECT 1 FROM advanced);
