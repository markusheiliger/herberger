SELECT id, analysis_id, kind, required_cpu_cores, required_memory_mib, requires_gpu, state, attempt_count, max_attempts, failure_reason, created_at, version
FROM app.job
WHERE id = @Id
FOR UPDATE;
