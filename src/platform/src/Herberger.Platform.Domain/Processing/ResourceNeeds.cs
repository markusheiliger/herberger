using Herberger.Platform.Domain.Common;

namespace Herberger.Platform.Domain.Processing;

/// <summary>
/// The resources a job declares (data-model.md Job.required_cpu_cores, Job.required_memory_mib, Job.requires_gpu).
/// Managers use them to decide whether they can run the job (FR-028a).
/// </summary>
public sealed record ResourceNeeds(decimal CpuCores, int MemoryMib, bool RequiresGpu)
{
    public static DomainError? Validate(decimal cpuCores, int memoryMib) =>
        cpuCores <= 0 || memoryMib <= 0
            ? DomainError.Validation("Declare more than zero CPU cores and memory.")
            : null;

    /// <summary>Whether a Manager offering at most these resources can run the job; a null limit means no limit.</summary>
    public bool FitsWithin(decimal? maxCpuCores, int? maxMemoryMib, bool? gpuAvailable) =>
        (maxCpuCores is null || CpuCores <= maxCpuCores)
        && (maxMemoryMib is null || MemoryMib <= maxMemoryMib)
        && (gpuAvailable != false || !RequiresGpu);
}
