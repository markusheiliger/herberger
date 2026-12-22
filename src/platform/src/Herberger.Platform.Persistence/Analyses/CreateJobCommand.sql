WITH created AS (
    INSERT INTO app.job (id, analysis_id, kind, required_cpu_cores, required_memory_mib, requires_gpu, state, created_at)
    VALUES (@Id, @AnalysisId, @Kind, @RequiredCpuCores, @RequiredMemoryMib, @RequiresGpu, 'available', @Now)
    ON CONFLICT (analysis_id, kind) DO NOTHING
    RETURNING id
)
SELECT id FROM created
UNION ALL
SELECT id FROM app.job WHERE analysis_id = @AnalysisId AND kind = @Kind
LIMIT 1;
