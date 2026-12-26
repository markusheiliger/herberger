SELECT job_id FROM app.withdrawal_wakeup
WHERE not_before <= @now ORDER BY not_before, job_id
LIMIT @limit FOR UPDATE SKIP LOCKED
