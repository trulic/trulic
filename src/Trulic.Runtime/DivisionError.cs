namespace Trulic.Runtime;

/// <summary>
/// Built-in error raised by division operations. The compiler recognises it
/// in <c>rejects</c> clauses without an explicit <c>error</c> declaration, so
/// generated code resolves it from this runtime type.
/// </summary>
public sealed record DivisionError(string Message)
{
    /// <summary>The divisor was zero.</summary>
    public static readonly DivisionError DivideByZero = new("Division by zero");
}
