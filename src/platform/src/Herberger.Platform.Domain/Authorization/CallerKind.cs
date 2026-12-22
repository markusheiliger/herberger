namespace Herberger.Platform.Domain.Authorization;

/// <summary>data-model.md AccessDenial.caller_kind.</summary>
public enum CallerKind
{
    Anonymous,
    Member,
    Manager,
    Job,
}

/// <summary>data-model.md AccessDenial.reason.</summary>
public enum DenialReason
{
    Unauthenticated,
    Revoked,
    Forbidden,
    OutOfScope,
    Expired,
}
