WITH claimed AS (
    UPDATE app.job
    SET state = 'claimed', attempt_count = @AttemptNumber, version = version + 1
    WHERE id = @JobId AND version = @ExpectedVersion AND state = 'available'
    RETURNING id
), attempt AS (
    INSERT INTO app.job_attempt (id, job_id, attempt_number, manager_id, credential_hash, claimed_at)
    SELECT @AttemptId, id, @AttemptNumber, @ManagerId, @CredentialHash, @Now FROM claimed
    RETURNING 1
)
SELECT EXISTS (SELECT 1 FROM attempt);
