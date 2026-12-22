namespace Herberger.Platform.Domain.Common;

/// <summary>The outcome of a domain operation: success, or a <see cref="DomainError"/>.</summary>
public readonly record struct Result(DomainError? Error)
{
    public bool IsSuccess => Error is null;

    public static Result Success() => default;

    public static Result Failure(DomainError error) => new(error);

    public static Result<T> Success<T>(T value) => new(value, null);

    public static Result<T> Failure<T>(DomainError error) => new(default, error);
}

/// <summary>The outcome of a domain operation that produces a value.</summary>
public readonly record struct Result<T>(T? Value, DomainError? Error)
{
    public bool IsSuccess => Error is null;
}
