namespace Herberger.Platform.Processing;

/// <summary>Where Workflow Core keeps its persisted state (research R7).</summary>
/// <remarks>
/// Workflow Core's PostgreSQL migrations are generated for the <c>wfc</c> schema. Any other name makes
/// EF Core 9 report pending model changes and refuse to start, so the library default is kept.
/// </remarks>
public static class WorkflowSchema
{
    public const string Name = "wfc";
}
