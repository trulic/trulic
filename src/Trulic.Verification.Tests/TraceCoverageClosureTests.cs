using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// #602 review round 6: <see cref="TraceCoverageChecker.Check"/> computes the
/// required-trace count over the AST the emitter lowered, which means resolving
/// each module's imports. When that resolution CANNOT be completed it must
/// report nothing rather than a number computed from arms codegen removes.
/// <para>
/// Driven directly, with a synthetic result set that is non-empty by
/// construction. The LSP-level test for the same rule is not
/// mutation-discriminating — a broken import chain also stops the coordinator
/// producing verified rows, so <c>Check</c> returns early on an empty result
/// set and the diagnostic is absent whichever predicate is in force. Supplying
/// the results here removes that mask, so the predicate is the only thing the
/// assertions can be measuring.
/// </para>
/// </summary>
public class TraceCoverageClosureTests
{
    // Nine arms and two verify rows. With the subject's Boolean-ness resolved,
    // the `true`/`false` pair closes the match, the seven guarded arms are
    // dropped, and the requirement is small. UNRESOLVED, every arm counts and
    // the requirement climbs to 4 — more than the two distinct traces the
    // emitted program can produce.
    private const string NineArmBody = """
          verify "row 1" {
            (true, false) == 1
          }
          verify "row 2" {
            (false, false) == 2
          }
        {
          return match n {
            true => 1
            false => 2
            _ when p => 3
            _ when p => 4
            _ when p => 5
            _ when p => 6
            _ when p => 7
            _ when p => 8
            _ when p => 9
          };
        }
        """;

    private static Compiler.Ast.ModuleDecl Deep() =>
        TrulicParser.Parse("module Probe.Deep\n\ntype Bit: Boolean\n");

    private static Compiler.Ast.ModuleDecl Mid() =>
        TrulicParser.Parse("module Probe.Mid\n\nimport Probe.Deep { Bit }\n\ntype Flag: Bit\n");

    private static Compiler.Ast.ModuleDecl App() =>
        TrulicParser.Parse(
            "module Probe.App\n\nimport Probe.Mid { Flag }\n\n"
            + "pure Pick(n: Flag, p: Boolean): Integer\n" + NineArmBody + "\n");

    /// <summary>
    /// Two Verified rows on <c>Probe.App.Pick</c> with DISTINCT trace hashes —
    /// so the checker sees two distinct traces, and any requirement above two
    /// is one the emitted program cannot satisfy.
    /// </summary>
    private static IReadOnlyList<VerificationResult> TwoDistinctRows(string target) =>
    [
        new VerificationResult("row 1", "app.trulic", 5, 3, VerificationState.Verified,
            TraceHashes: [1UL], TargetFunction: target),
        new VerificationResult("row 2", "app.trulic", 8, 3, VerificationState.Verified,
            TraceHashes: [2UL], TargetFunction: target),
    ];

    /// <summary>
    /// Four executed rows carrying only TWO distinct trace hashes — the shape
    /// the post-execution check exists for: enough rows to satisfy the
    /// pre-execution count, but they all funnel through two paths.
    /// <para>
    /// A fixture with fewer verify rows than its live arms require is refused by
    /// semantic analysis, and <c>VerifyRunner</c> aborts before any verify phase
    /// runs — so a test feeding one to this checker exercises a state production
    /// cannot reach. <see cref="AssertAnalysisClean"/> is what stops that
    /// happening again.
    /// </para>
    /// </summary>
    private static IReadOnlyList<VerificationResult> FourRowsTwoDistinctTraces(string target) =>
    [
        new VerificationResult("row 1", "app.trulic", 5, 3, VerificationState.Verified,
            TraceHashes: [1UL], TargetFunction: target),
        new VerificationResult("row 2", "app.trulic", 8, 3, VerificationState.Verified,
            TraceHashes: [2UL], TargetFunction: target),
        new VerificationResult("row 3", "app.trulic", 11, 3, VerificationState.Verified,
            TraceHashes: [1UL], TargetFunction: target),
        new VerificationResult("row 4", "app.trulic", 14, 3, VerificationState.Verified,
            TraceHashes: [2UL], TargetFunction: target),
    ];

    /// <summary>
    /// Asserts the fixture is one the production pipeline would actually reach.
    /// Used by every fully-resolvable fixture here; the deliberately-partial
    /// ones model the LSP's mid-edit workspace, which reaches this checker
    /// without going through <c>VerifyRunner</c>, and say so at their call site.
    /// </summary>
    private static void AssertAnalysisClean(params Compiler.Ast.ModuleDecl[] modules)
    {
        var errors = Compiler.Analysis.SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0,
            "Fixture is not analysis-clean, so VerifyRunner would abort before this checker ran:\n  "
            + string.Join("\n  ", errors));
    }

    /// <summary>
    /// Every diagnostic this checker returned, rendered so the assertions
    /// compare whole SETS. `Check` reports only TRULIC3005, so an assertion
    /// that probes for that code alone cannot tell "reported once, correctly"
    /// from "reported twice" or "reported against the wrong declaration" — and
    /// the duplicate-module case below turns on exactly that distinction.
    /// </summary>
    private static List<string> Rendered(
        IReadOnlyList<(string File, Compiler.Diagnostics.Diagnostic Diagnostic)> diagnostics) =>
        diagnostics
            .Select(d => $"{d.Diagnostic.Code} ({d.Diagnostic.Location.Line},"
                         + $"{d.Diagnostic.Location.Column})")
            .OrderBy(x => x, System.StringComparer.Ordinal)
            .ToList();

    [Fact]
    public void IncompleteClosureTwoLevelsDown_ReportsNothing()
    {
        // `Probe.App`'s DIRECT import is present, so a one-level predicate calls
        // it resolvable — but `Probe.Mid` is itself missing `Probe.Deep`, the
        // chain `Flag -> Bit -> Boolean` cannot be walked, and the requirement
        // is computed over all nine arms. This is the assertion the fixed point
        // has to earn: reverting it to one level makes this fire.
        var diagnostics = TraceCoverageChecker.Check(
            [Mid(), App()],
            TwoDistinctRows("Probe.App.Pick"));

        // NOTHING at all, not merely no TRULIC3005: this checker reports only
        // that code, so an empty set is the complete statement of the decline.
        Assert.Empty(Rendered(diagnostics));
    }

    [Fact]
    public void CompleteClosure_ResolvesTheChain_AndReportsNothing()
    {
        // The whole chain present: the pair closes the match, seven arms are
        // dropped, and two distinct traces are enough. Silent for the RIGHT
        // reason — contrast the control below, which shares the shape and does
        // report.
        var diagnostics = TraceCoverageChecker.Check(
            [Deep(), Mid(), App()],
            TwoDistinctRows("Probe.App.Pick"));

        // NOTHING at all, not merely no TRULIC3005: this checker reports only
        // that code, so an empty set is the complete statement of the decline.
        Assert.Empty(Rendered(diagnostics));
    }

    [Fact]
    public void DuplicateModuleName_ReportsOncePerFunction_AndTakesTheFirst()
    {
        // The LSP passes every tracked document, so a workspace holding two
        // files that declare the same module — mid-edit, or genuinely
        // duplicated — reaches this checker. First-wins is
        // `ImportGraphAnalyzer`'s and `UfcsRewriter.BuildModuleLookup`'s rule,
        // so the checker must answer "which duplicate is the real module?" the
        // same way they do, in all THREE places that ask: the index, the
        // rewrite, and the resolvability predicate.
        //
        // One fixture, three mutations. Each must be detected, and each is
        // detected by a DIFFERENT observable, so a fixture that stops carrying
        // one of them still passes the other two — re-run all three whenever
        // this fixture changes, not only the one the edit is about:
        //
        //   * iterate the input list when rewriting -> both copies walked, TWO
        //     diagnostics for one FQN. Needs both copies to owe a diagnostic,
        //     so both carry the nine-arm body.
        //   * LAST-wins in the index -> the wrong copy is evaluated. Caught by
        //     the reported LINE, not by the count: the second copy declares its
        //     function two lines further down, so taking it moves the
        //     diagnostic even though one is still produced.
        //   * iterate the input list in the fixed-point loop -> the discarded
        //     copy's missing import removes the SHARED name from `resolvable`
        //     and the canonical copy is skipped, producing NONE.
        var first = TrulicParser.Parse(
            "module Probe.Dup\n\n"
            + "pure Pick(n: Integer, p: Boolean): Integer\n"
            + "  verify \"row 1\" {\n    (1, false) == 1\n  }\n"
            + "  verify \"row 2\" {\n    (2, false) == 2\n  }\n"
            + "{\n" + IntegerNineArmMatch + "}\n");
        // Same module name; imports a module that is NOT in the set, and
        // declares its function lower down the file.
        var second = TrulicParser.Parse(
            "module Probe.Dup\n\n"
            + "import Probe.Absent { Marker }\n\n"
            + "pure Pick(n: Integer, p: Boolean): Integer\n"
            + "  verify \"row 1\" {\n    (1, false) == 1\n  }\n"
            + "  verify \"row 2\" {\n    (2, false) == 2\n  }\n"
            + "{\n" + IntegerNineArmMatch + "}\n");

        var diagnostics = TraceCoverageChecker.Check(
            [first, second],
            TwoDistinctRows("Probe.Dup.Pick"));

        // Exactly one, at line 3 — the FIRST copy's function; the second
        // declares it at line 5. The whole set, so the "iterate the input list"
        // mutation (two diagnostics for one FQN) fails here on the COUNT rather
        // than slipping past a filtered single.
        Assert.Equal(new[] { "TRULIC3005 (3,1)" }, Rendered(diagnostics));
    }

    /// <summary>Nine arms over an Integer subject: nothing closes the match, so
    /// every arm stays live and the requirement genuinely exceeds two traces.</summary>
    private const string IntegerNineArmMatch = """
          return match n {
            1 => 1
            2 => 2
            _ when p => 3
            _ when p => 4
            _ when p => 5
            _ when p => 6
            _ when p => 7
            _ when p => 8
            _ => 9
          };
        """;

    [Fact]
    public void AbsentImportIrrelevantToTheRequirement_StillReports()
    {
        // The other half of the decline, and the one a membership predicate
        // cannot express. `Probe.Isolated` sits behind the SAME broken chain as
        // `IncompleteClosureTwoLevelsDown_ReportsNothing` — `Probe.Mid` is
        // missing `Probe.Deep` — but its requirement does not depend on the
        // chain: the subject is an Integer and the match is closed by an
        // unguarded `_`, so the arm set is the same whatever `Flag` resolves to.
        //
        // A predicate that asks "is every module in this one's import closure
        // present" answers "no" and skips the function, reporting nothing about
        // a shortfall it could have computed exactly. Asking instead whether the
        // arm-derived count is DETERMINED separates the two: the sibling test
        // above still declines (its subject's Boolean typing is genuinely
        // unanswerable), and this one reports.
        var isolated = TrulicParser.Parse(
            "module Probe.Isolated\n\nimport Probe.Mid { Flag }\n\n"
            + "pure Pick(n: Integer, p: Boolean): Integer\n"
            + "  verify \"row 1\" {\n    (1, false) == 1\n  }\n"
            + "  verify \"row 2\" {\n    (2, false) == 2\n  }\n"
            + "{\n" + IntegerNineArmMatch + "}\n");

        var diagnostics = TraceCoverageChecker.Check(
            [Mid(), isolated],
            TwoDistinctRows("Probe.Isolated.Pick"));

        Assert.Equal(new[] { "TRULIC3005 (5,1)" }, Rendered(diagnostics));
    }

    [Fact]
    public void UndeterminedClosureInADeadArm_StillReports()
    {
        // The width of the decline, at pipeline altitude. `Probe.Mid` is again
        // missing `Probe.Deep`, so `Flag` is unresolvable and the `true`/`false`
        // pair below is an undetermined Boolean closure — but it sits in an arm
        // the unguarded `_` above it already killed, which `LiveArms` drops and
        // the count therefore never reads. The requirement is exactly
        // computable, so the shortfall must still be reported.
        //
        // Deliberately partial, like its siblings above: this models the LSP's
        // mid-edit workspace, which reaches this checker without going through
        // `VerifyRunner`.
        var app = TrulicParser.Parse(
            "module Probe.DeadArm\n\nimport Probe.Mid { Flag }\n\n"
            + "pure Pick(n: Integer, p: Boolean, f: Flag): Integer\n"
            + "  verify \"row 1\" {\n    (1, false, true) == 1\n  }\n"
            + "  verify \"row 2\" {\n    (2, false, true) == 2\n  }\n"
            + "  verify \"row 3\" {\n    (3, true, true) == 3\n  }\n"
            + "  verify \"row 4\" {\n    (4, true, true) == 3\n  }\n"
            + "{\n"
            + "  return match n {\n"
            + "    1 => 1\n    2 => 2\n    _ when p => 3\n    _ when p => 4\n"
            + "    _ when p => 5\n    _ when p => 6\n    _ when p => 7\n"
            + "    _ when p => 8\n    _ => 9\n"
            + "    99 => match f {\n      true => 1\n      false => 2\n    }\n"
            + "  };\n"
            + "}\n");

        var diagnostics = TraceCoverageChecker.Check(
            [Mid(), app],
            FourRowsTwoDistinctTraces("Probe.DeadArm.Pick"));

        Assert.Equal(new[] { "TRULIC3005 (5,1)" }, Rendered(diagnostics));
    }

    [Fact]
    public void ResolvableModuleWithARealShortfall_StillReports()
    {
        // The anti-vacuity control. Same nine-arm shape, no imports at all, and
        // an INTEGER subject so nothing closes the match and every arm stays
        // live. The module is fully resolvable, so the checker must answer — and
        // the answer is a genuine shortfall. Without this, the two assertions
        // above could both be satisfied by a checker that never reports
        // anything.
        var module = TrulicParser.Parse(
            "module Probe.Local\n\n"
            + "pure Pick(n: Integer, p: Boolean): Integer\n"
            + "  verify \"row 1\" {\n    (1, false) == 1\n  }\n"
            + "  verify \"row 2\" {\n    (2, false) == 2\n  }\n"
            + "  verify \"row 3\" {\n    (3, true) == 3\n  }\n"
            + "  verify \"row 4\" {\n    (4, true) == 3\n  }\n"
            + "{\n"
            + "  return match n {\n"
            + "    1 => 1\n"
            + "    2 => 2\n"
            + "    _ when p => 3\n"
            + "    _ when p => 4\n"
            + "    _ when p => 5\n"
            + "    _ when p => 6\n"
            + "    _ when p => 7\n"
            + "    _ when p => 8\n"
            + "    _ => 9\n"
            + "  };\n"
            + "}\n");

        AssertAnalysisClean(module);

        var diagnostics = TraceCoverageChecker.Check(
            [module],
            FourRowsTwoDistinctTraces("Probe.Local.Pick"));

        Assert.Equal(new[] { "TRULIC3005 (3,1)" }, Rendered(diagnostics));
    }
}
