namespace ErpPos.SharedKernel;

/// <summary>A business error with a stable code (for translation) and a message.</summary>
public sealed record BusinessError(string Code, string Message);

/// <summary>Outcome of a use case: success, or a business error shown to the user.</summary>
public class Result
{
    protected Result(BusinessError? error) => Error = error;

    public BusinessError? Error { get; }

    public bool IsSuccess => Error is null;

    public static Result Success() => new(null);

    public static Result Failure(string code, string message) => new(new BusinessError(code, message));

    public static Result<T> Ok<T>(T value) => new(value, null);

    public static Result<T> Failure<T>(string code, string message) =>
        new(default, new BusinessError(code, message));
}

public sealed class Result<T> : Result
{
    private readonly T? _value;

    internal Result(T? value, BusinessError? error)
        : base(error) => _value = value;

    public T Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException($"No value: {Error!.Code}");
}
