using System;
using System.Linq;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification;

/// <summary>Where the documentation of a diagnostic code is, for the running version.</summary>
public static class DiagnosticLinks
{
    private const string Repository = "https://github.com/trulic/trulic/blob/";

    public static Uri For(string code) => For(code, TrulicVersion.Current);

    /// <summary>A release has the tag <c>v1.2.3</c>. A build between releases has no tag of
    /// its own, so its links go to <c>main</c>.</summary>
    internal static Uri For(string code, string version)
    {
        ArgumentNullException.ThrowIfNull(code);
        var released = version.All(c => char.IsAsciiDigit(c) || c == '.') && version != "0.0.0";
        var page = DiagnosticExplanations.Codes.Contains(code)
            ? $"docs/explanations/{code}.md"
            : $"docs/diagnostic-codes.md#{code.ToLowerInvariant()}";
        return new Uri($"{Repository}{(released ? "v" + version : "main")}/{page}");
    }
}
