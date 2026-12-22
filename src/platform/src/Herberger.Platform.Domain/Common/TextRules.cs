namespace Herberger.Platform.Domain.Common;

/// <summary>Shared length rules from data-model.md.</summary>
public static class TextRules
{
    public static DomainError? RequireLength(string? value, int minimum, int maximum, string fieldLabel)
    {
        var length = value?.Trim().Length ?? 0;
        return length < minimum || length > maximum
            ? DomainError.Validation($"{fieldLabel} must be {minimum}–{maximum} characters long.")
            : null;
    }
}
