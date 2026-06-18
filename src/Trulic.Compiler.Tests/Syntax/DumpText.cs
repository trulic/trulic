namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// Shared text helpers for the structural-dump goldens (token stream, AST).
/// Centralizing the escaping keeps the two dumps byte-identical so a fixture
/// renders the same whichever golden reads it.
/// </summary>
internal static class DumpText
{
    /// <summary>
    /// Renders <paramref name="s"/> as a double-quoted literal with backslash,
    /// quote, newline, carriage-return, and tab escaped — so a dropped or extra
    /// control character shows up verbatim in the golden diff.
    /// </summary>
    public static string Quote(string s)
    {
        var escaped = s
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal);
        return $"\"{escaped}\"";
    }
}
