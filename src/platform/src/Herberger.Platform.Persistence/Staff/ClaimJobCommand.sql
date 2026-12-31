WITH claimed AS (
    UPDATE app.job
    SET state = 'claimed', attempt_count = @AttemptNumber, version = version + 1
    WHERE id = @JobId AND version = @ExpectedVersion AND state = 'available'
      AND EXISTS (SELECT 1 FROM app.staff_manager WHERE id = @ManagerId AND status = 'active' FOR SHARE)
      AND EXISTS (SELECT 1 FROM app.analysis WHERE id = app.job.analysis_id AND stage <> 'withdrawn')
    RETURNING id
), attempt AS (
    INSERT INTO app.job_attempt (id, job_id, attempt_number, manager_id, credential_hash, claimed_at)
    SELECT @AttemptId, id, @AttemptNumber, @ManagerId, @CredentialHash, @Now FROM claimed
    RETURNING id, trace_id
), recorded AS (
    INSERT INTO app.job_attempt_event (attempt_id, kind, occurred_at)
    SELECT id, 'claimed', @Now FROM attempt
)
SELECT trace_id FROM attempt;
