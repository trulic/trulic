using System.Text;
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
/// <para>
/// <see cref="DiagnosticCodes.MissingRejectionVerification"/> is NOT among
/// them, though it is one of that family. The line is not severity — TRULIC3001
/// and TRULIC3005 are errors too, and a snippet may still carry them. It is
/// what the snippet had to SAY to trip it. Those two fire on verification a
/// snippet simply does not show, which is what being a fragment means. This one
/// fires only on a snippet that declared a rejection contract and then did not
/// honour it — and that rule is the SUBJECT of the sections these snippets
/// illustrate, so a block violating it makes the prose around it false rather
/// than abbreviated. Its allowance is what let a documented rule declare a
/// rejection kind, demonstrate none, and ship under four documents saying such
/// a program does not build (#859).
/// </para>
/// </summary>
public static class DocSnippetChecker
{
    /// <summary>
    /// Diagnostics a documentation snippet may carry without being "untrue".
    /// These are contract-completeness obligations, not statements about whether
    /// a construct exists. Two of them (TRULIC3001, TRULIC3005) are errors that
    /// do fail a build; they are forgiven here because a snippet is a fragment,
    /// not because they are mild.
    /// </summary>
    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        DiagnosticCodes.MissingHappyPathVerification,       // TRULIC3001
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
        var (module, parseDiagnostics) = TrulicParser.TryParse(Prepare(code));
        if (module is null)
            return Fatal(parseDiagnostics);

        // Report parse and semantic diagnostics together (the toolchain's
        // `compile check` contract). When TryParse recovers, it returns a module
        // alongside the parse diagnostics; surfacing only the analysis pass would
        // silently drop a recovered parse error and let an untrue snippet through.
        var analysis = SemanticAnalyzer.Analyze([module]);
        return Fatal(parseDiagnostics.Concat(analysis.Diagnostics));
    }

    /// <summary>
    /// The source a snippet is compiled as: itself when it carries a module
    /// header, otherwise wrapped in a synthetic one so declaration-level
    /// examples parse. Public because every consumer of a doc snippet MUST use
    /// the same preparation — a gate that parses <c>snippet.Code</c> directly
    /// would throw on a headerless block instead of reporting it, and would
    /// disagree with <see cref="Check"/> about what the snippet even is.
    /// </summary>
    public static string Prepare(string code) =>
        HasModuleHeader(code) ? code : "module Docs.Snippet\n\n" + code;

    /// <summary>
    /// Every diagnostic the snippet produces, unfiltered. A block that
    /// DEMONSTRATES a refusal is asserted against this rather than against
    /// <see cref="Check"/>, whose whole job is to drop the codes a snippet may
    /// carry — a demonstration read through that filter would pass on a
    /// program the toolchain had stopped refusing.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Diagnose(string code)
    {
        var (module, parseDiagnostics) = TrulicParser.TryParse(Prepare(code));
        if (module is null)
            return parseDiagnostics.ToList();

        var analysis = SemanticAnalyzer.Analyze([module]);
        return parseDiagnostics.Concat(analysis.Diagnostics).ToList();
    }

    private static List<Diagnostic> Fatal(IEnumerable<Diagnostic> diagnostics) =>
        diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && !Allowed.Contains(d.Code))
            .ToList();

    private static bool HasModuleHeader(string code)
    {
        // A module header is the first declaration in a file, so the decision is
        // made on the first line of real code — after skipping leading blank lines
        // and comments (`//` line comments and `/* ... */` blocks, which may span
        // lines). Deciding at the first non-comment line, rather than scanning the
        // whole snippet, means a `module` word inside a comment interior (or on a
        // line after a real declaration) is never mistaken for the header — which
        // would drop the synthetic wrap and make a well-formed snippet fail.
        var inBlockComment = false;
        foreach (var raw in code.Split('\n'))
        {
            var line = StripComments(raw, ref inBlockComment).Trim();
            if (line.Length == 0)
                continue;
            return line.StartsWith("module ", StringComparison.Ordinal)
                || line.StartsWith("extern module ", StringComparison.Ordinal);
        }
        return false;
    }

    /// <summary>
    /// Returns <paramref name="line"/> with comment text removed, threading
    /// block-comment state across lines via <paramref name="inBlockComment"/>.
    /// Handles <c>//</c> line comments and <c>/* ... */</c> blocks (single-line,
    /// inline, or multi-line). String literals are not tracked — a header keyword
    /// buried in a string is not a realistic snippet opening.
    /// </summary>
    private static string StripComments(string line, ref bool inBlockComment)
    {
        var code = new StringBuilder(line.Length);
        var i = 0;
        while (i < line.Length)
        {
            if (inBlockComment)
            {
                var close = line.IndexOf("*/", i, StringComparison.Ordinal);
                if (close < 0)
                    return code.ToString(); // block comment runs to end of line
                inBlockComment = false;
                i = close + 2;
                continue;
            }

            if (i + 1 < line.Length && line[i] == '/' && line[i + 1] == '/')
                return code.ToString(); // line comment runs to end of line

            if (i + 1 < line.Length && line[i] == '/' && line[i + 1] == '*')
            {
                inBlockComment = true;
                i += 2;
                continue;
            }

            code.Append(line[i]);
            i++;
        }
        return code.ToString();
    }
}
