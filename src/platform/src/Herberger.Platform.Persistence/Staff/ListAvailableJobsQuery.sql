SELECT id, analysis_id, kind, required_cpu_cores, required_memory_mib, requires_gpu, state, attempt_count, max_attempts, failure_reason, created_at, version
FROM app.job
WHERE state = 'available' AND attempt_count < max_attempts
  AND EXISTS (SELECT 1 FROM app.analysis WHERE id = analysis_id AND stage <> 'withdrawn')
  AND (@Kind::text IS NULL OR kind = @Kind)
  AND (@MaxCpuCores::numeric IS NULL OR required_cpu_cores <= @MaxCpuCores)
  AND (@MaxMemoryMib::integer IS NULL OR required_memory_mib <= @MaxMemoryMib)
  AND (@GpuAvailable::boolean IS NULL OR @GpuAvailable OR NOT requires_gpu)
  AND (@AfterCreatedAt::timestamptz IS NULL OR (created_at, id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY created_at, id
LIMIT @Limit;
