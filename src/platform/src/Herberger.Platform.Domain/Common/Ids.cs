namespace Herberger.Platform.Domain.Common;

/// <summary>Creates the UUIDv7 primary keys used by every table (data-model.md conventions).</summary>
public static class Ids
{
    public static Guid New(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        return Guid.CreateVersion7(time.GetUtcNow());
    }
}
