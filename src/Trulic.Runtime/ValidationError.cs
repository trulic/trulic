namespace Trulic.Runtime;

public record ValidationError(string Path, string Message, string Code);

public static class ValidationResult
{
    public static Result<T, IReadOnlyList<ValidationError>> Ok<T>(T value) =>
        Result.Ok<T, IReadOnlyList<ValidationError>>(value);

    public static Result<T, IReadOnlyList<ValidationError>> Error<T>(params ValidationError[] errors) =>
        Result.Error<T, IReadOnlyList<ValidationError>>(errors);
}
