WITH active AS (
    SELECT id FROM app.analysis
    WHERE id = @AnalysisId AND stage NOT IN ('completed', 'failed', 'withdrawn')
    FOR NO KEY UPDATE
), created AS (
    INSERT INTO app.job (id, analysis_id, kind, required_cpu_cores, required_memory_mib, requires_gpu, state, created_at)
    SELECT @Id, active.id, @Kind, @RequiredCpuCores, @RequiredMemoryMib, @RequiresGpu, 'available', @Now
    FROM active
    ON CONFLICT (analysis_id, kind) DO NOTHING
    RETURNING id
)
SELECT id FROM created
UNION ALL
SELECT j.id FROM app.job j JOIN active ON active.id = j.analysis_id WHERE j.kind = @Kind
LIMIT 1;
