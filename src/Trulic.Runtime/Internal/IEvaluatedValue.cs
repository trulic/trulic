namespace Trulic.Runtime.Internal;

/// <summary>
/// A value the Core-IR evaluator in Trulic.Compiler builds for a declared type (ADR-0049). No CLR type of its own
/// names the declaration, so the value states the names the emitted C# type would have: the runtime reads them where
/// it otherwise reads <c>GetType().Name</c> or <c>GetType().FullName</c>.
/// </summary>
internal interface IEvaluatedValue
{
    /// <summary>The simple name the emitted C# type of the value has, such as the case name of a union case.</summary>
    string HostTypeName { get; }

    /// <summary>The full name the emitted C# type of the value has, such as <c>Ns.Errors+Variants+Bad</c>.</summary>
    string HostTypeFullName { get; }
}

/// <summary>The type names a value reports, through <see cref="IEvaluatedValue"/> when the evaluator built it.</summary>
internal static class HostTypeNames
{
    internal static string? NameOf(object? value) =>
        value is IEvaluatedValue evaluated ? evaluated.HostTypeName : value?.GetType().Name;

    internal static string? FullNameOf(object? value) =>
        value is IEvaluatedValue evaluated ? evaluated.HostTypeFullName : value?.GetType().FullName;
}
