namespace Herberger.Platform.Persistence.MediaDeletions;

public sealed record MediaDeletionProgress(Guid Id, string Status, bool Discovering, int TotalObjects, int RemainingObjects);
