WITH active AS (
    SELECT an.id
    FROM app.analysis an
    WHERE an.id = @AnalysisId AND an.stage IN ('waiting', 'detecting', 'rendering')
    FOR NO KEY UPDATE
), created AS (
    INSERT INTO app.job (id, analysis_id, kind, required_cpu_cores, required_memory_mib, requires_gpu, state, created_at)
    SELECT @Id, id, @Kind, @RequiredCpuCores, @RequiredMemoryMib, @RequiresGpu, 'available', @Now
    FROM active
    ON CONFLICT (analysis_id, kind) DO NOTHING
    RETURNING id
)
SELECT id FROM created
UNION ALL
SELECT j.id FROM app.job j JOIN active an ON an.id = j.analysis_id WHERE j.kind = @Kind
LIMIT 1;
