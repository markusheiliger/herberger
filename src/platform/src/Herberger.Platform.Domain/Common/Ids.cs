namespace Herberger.Platform.Domain.Common;

/// <summary>Creates UUIDv7 IDs for Platform-generated identifiers (data-model.md conventions).</summary>
public static class Ids
{
    public static Guid New(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        return Guid.CreateVersion7(time.GetUtcNow());
    }
}
