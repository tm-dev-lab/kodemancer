using System.Diagnostics.CodeAnalysis;

namespace Kodemancer.Core.Models;

/// <summary>
/// Factories for <see cref="Result{T, TError}"/>. Use them when an implicit conversion does not apply:
/// C# never applies user-defined conversions from interface types, so a value typed as an interface
/// (for example <c>IReadOnlyList&lt;string&gt;</c>) needs <c>Result.Ok&lt;T, TError&gt;(value)</c>.
/// </summary>
public static class Result
{
    public static Result<T, TError> Ok<T, TError>(T value)
        where TError : class => new(value);

    public static Result<T, TError> Fail<T, TError>(TError error)
        where TError : class => new(error);
}

/// <summary>
/// Success value or typed error, used instead of exceptions for expected failures (AGENTS.md).
/// Values convert implicitly: <c>Result&lt;int, ProviderError&gt; r = 5;</c>; when T or TError is an
/// interface, use <see cref="Result.Ok{T, TError}"/> and <see cref="Result.Fail{T, TError}"/>.
/// A default instance is neither: it is not a success and has no error.
/// </summary>
public readonly struct Result<T, TError> : IEquatable<Result<T, TError>>
    where TError : class
{
    private readonly T? _value;
    private readonly TError? _error;

    internal Result(T value)
    {
        _value = value;
        _error = null;
        IsSuccess = true;
    }

    internal Result(TError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        _value = default;
        _error = error;
        IsSuccess = false;
    }

    public bool IsSuccess { get; }

    public T Value => IsSuccess ? _value! : throw new InvalidOperationException("Result is a failure.");

    public TError Error => _error ?? throw new InvalidOperationException("Result has no error.");

    public static implicit operator Result<T, TError>(T value) => new(value);

    public static implicit operator Result<T, TError>(TError error) => new(error);

    public bool TryGetValue([MaybeNullWhen(false)] out T value)
    {
        value = IsSuccess ? _value! : default;
        return IsSuccess;
    }

    public TOut Match<TOut>(Func<T, TOut> onSuccess, Func<TError, TOut> onFailure)
    {
        ArgumentNullException.ThrowIfNull(onSuccess);
        ArgumentNullException.ThrowIfNull(onFailure);
        return IsSuccess ? onSuccess(_value!) : onFailure(Error);
    }

    public Result<TOut, TError> Map<TOut>(Func<T, TOut> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return IsSuccess ? Result.Ok<TOut, TError>(map(_value!)) : Result.Fail<TOut, TError>(Error);
    }

    public bool Equals(Result<T, TError> other) =>
        IsSuccess == other.IsSuccess
        && EqualityComparer<T?>.Default.Equals(_value, other._value)
        && EqualityComparer<TError?>.Default.Equals(_error, other._error);

    public override bool Equals(object? obj) => obj is Result<T, TError> other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(IsSuccess, _value, _error);

    public static bool operator ==(Result<T, TError> left, Result<T, TError> right) => left.Equals(right);

    public static bool operator !=(Result<T, TError> left, Result<T, TError> right) => !left.Equals(right);

    public override string ToString() => IsSuccess ? $"Ok({_value})" : $"Error({_error})";
}
