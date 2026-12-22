using Herberger.Platform.Api.Problems;
using Herberger.Platform.Domain.Common;

namespace Herberger.Platform.Api.Management;

/// <summary>Collects per-field validation messages into a <c>validation-failed</c> problem.</summary>
public static class FieldErrors
{
    /// <summary>Returns the problem when any field has an error, otherwise null.</summary>
    public static IResult? From(params (string Field, DomainError? Error)[] checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var errors = checks.Where(c => c.Error is not null).ToDictionary(c => c.Field, c => new[] { c.Error!.Message });
        return errors.Count == 0 ? null : ProblemMapping.Validation(errors);
    }

    public static IResult ForField(string field, string message) =>
        ProblemMapping.Validation(new Dictionary<string, string[]> { [field] = [message] });
}
