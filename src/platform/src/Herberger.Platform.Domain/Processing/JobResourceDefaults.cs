namespace Herberger.Platform.Domain.Processing;

/// <summary>
/// The resource needs declared on new jobs, per kind (FR-028a), from <c>Herberger:Jobs</c>. The defaults suit a
/// CPU-only contributor machine; no GPU setup is qualified as supported, so no job requires one by default.
/// </summary>
public sealed class JobResourceDefaults
{
    public JobKindResources Detection { get; set; } = new() { CpuCores = 4, MemoryMib = 8192 };

    public JobKindResources Render { get; set; } = new() { CpuCores = 2, MemoryMib = 4096 };

    public ResourceNeeds For(JobKind kind)
    {
        var resources = kind == JobKind.Detection ? Detection : Render;
        return new ResourceNeeds(resources.CpuCores, resources.MemoryMib, resources.RequiresGpu);
    }
}

public sealed class JobKindResources
{
    public decimal CpuCores { get; set; }

    public int MemoryMib { get; set; }

    public bool RequiresGpu { get; set; }
}
