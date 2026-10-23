using Trulic.Compiler.Analysis.TypeSpellingPolicy;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The C# seam over <c>TypeSpellingPolicy.trulic</c>: whether a name is a
/// known foreign spelling of a built-in, the
/// <see cref="Diagnostics.DiagnosticCodes.ForeignTypeSpelling"/> message for
/// it, and the spelling <c>trulic compile fix</c> writes instead (ADR-0038).
/// </summary>
public static class ForeignTypeSpellings
{
    /// <summary>Whether <paramref name="name"/> spells a built-in the way
    /// another language does.</summary>
    public static bool IsForeign(string name) =>
        TypeSpellingPolicyFunctions.ForeignSpellingAdvice(name).Length > 0;

    /// <summary>The pointing error's message for a foreign spelling.</summary>
    public static string Message(string name) =>
        $"Type '{name}' is not a Trulic type; {TypeSpellingPolicyFunctions.ForeignSpellingAdvice(name)}";

    /// <summary>The spelling <c>trulic compile fix</c> writes in place of
    /// <paramref name="name"/>, or null when the fix is the author's.</summary>
    public static string? FixedSpelling(string name) =>
        TypeSpellingPolicyFunctions.FixedSpelling(name) is { Length: > 0 } fixedName ? fixedName : null;
}
