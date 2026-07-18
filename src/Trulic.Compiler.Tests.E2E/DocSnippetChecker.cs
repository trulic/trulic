using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Runs the <c>compile check</c> pipeline (parse + semantic analysis, no verify
/// execution) over a single documentation snippet and reports the diagnostics
/// that make an example untruthful — i.e. syntax the language does not accept
/// or references that do not resolve.
///
/// It deliberately ignores the "this example is incomplete" diagnostics that a
/// documentation snippet legitimately triggers but that say nothing about
/// whether the demonstrated construct is implemented: the verification-obligation
/// family (a snippet need not carry a full verify suite) and the formatting
/// check (snippets are hand-laid-out for the page, not `compile format` output).
/// </summary>
public static class DocSnippetChecker
{
    /// <summary>
    /// Diagnostics a documentation snippet may carry without being "untrue".
    /// These are contract-completeness obligations, not statements about whether
    /// a construct exists.
    /// </summary>
    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        DiagnosticCodes.MissingHappyPathVerification,       // TRULIC3001
        DiagnosticCodes.MissingRejectionVerification,       // TRULIC3002
        DiagnosticCodes.DeadContractMember,                 // TRULIC3003
        DiagnosticCodes.InsufficientHappyPathDistinctTraces, // TRULIC3005
        DiagnosticCodes.FulfillsWithoutVerify,              // TRULIC2025
        DiagnosticCodes.FileNotFormatted,                   // TRULIC9001
    };

    /// <summary>
    /// Returns the fatal diagnostics for a snippet. A snippet with no module
    /// header is wrapped in a synthetic one so declaration-level examples parse;
    /// expression/statement fragments that cannot stand alone will fail to parse
    /// and must opt out with an <c>ignore</c> flag.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Check(string code)
    {
        var source = HasModuleHeader(code) ? code : "module Docs.Snippet\n\n" + code;

        var (module, parseDiagnostics) = TrulicParser.TryParse(source);
        if (module is null)
            return Fatal(parseDiagnostics);

        var analysis = SemanticAnalyzer.Analyze([module]);
        return Fatal(analysis.Diagnostics);
    }

    private static List<Diagnostic> Fatal(IEnumerable<Diagnostic> diagnostics) =>
        diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && !Allowed.Contains(d.Code))
            .ToList();

    private static bool HasModuleHeader(string code)
    {
        foreach (var raw in code.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                continue;
            return line.StartsWith("module ", StringComparison.Ordinal)
                || line.StartsWith("extern module ", StringComparison.Ordinal);
        }
        return false;
    }
}
