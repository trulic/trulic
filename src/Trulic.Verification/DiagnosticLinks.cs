using System;
using System.Linq;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification;

/// <summary>Where the documentation of a diagnostic code is, for the running version.</summary>
public static class DiagnosticLinks
{
    public static Uri For(string code) => For(code, TrulicVersion.Current);

    internal static Uri For(string code, string version)
    {
        ArgumentNullException.ThrowIfNull(code);
        return DocumentationLinks.For(
            DiagnosticExplanations.Codes.Contains(code)
                ? $"docs/explanations/{code}.md"
                : $"docs/diagnostic-codes.md#{code.ToLowerInvariant()}",
            version);
    }
}
