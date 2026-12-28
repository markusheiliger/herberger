namespace Herberger.Platform.Domain.Processing;

/// <summary>
/// The resources a job declares (data-model.md Job.required_cpu_cores, Job.required_memory_mib, Job.requires_gpu).
/// Managers use them to decide whether they can run the job (FR-028a).
/// </summary>
public sealed record ResourceNeeds(decimal CpuCores, int MemoryMib, bool RequiresGpu)
{
    public static bool IsValid(decimal cpuCores, int memoryMib) => cpuCores > 0 && memoryMib > 0;
}
