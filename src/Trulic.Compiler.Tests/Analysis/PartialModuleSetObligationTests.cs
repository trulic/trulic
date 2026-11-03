using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// What analysis says about the happy-path obligation over a partial module
/// set, the editor's mid-edit state (#302): TRULIC3001 only. The outcome
/// obligation (TRULIC3005) is judged after the rows ran, and a set that does
/// not analyze runs no row, so analysis never names an untaken outcome, over
/// a partial set or a whole one.
/// </summary>
public class PartialModuleSetObligationTests
{
    // `Flag -> Bit -> Boolean` with `Probe.Deep` withheld, so the subject's
    // Boolean typing is unanswerable and the counted match's closure is
    // undetermined — the LSP's mid-edit workspace, analysing what it holds.
    private static ModuleDecl Mid() =>
        TrulicParser.Parse("module Probe.Mid\n\nimport Probe.Deep { Bit }\n\ntype Flag: Bit\n");

    private const string CountedUndeterminedMatch =
        "{\n"
        + "  return match f {\n"
        + "    true => 1\n"
        + "    false => 2\n"
        + "    _ when p => 3\n"
        + "  };\n"
        + "}\n";

    private static List<Diagnostic> Analyze(string appSource) =>
        SemanticAnalyzer.Analyze([Mid(), TrulicParser.Parse(appSource)]).Diagnostics.ToList();

    /// <summary>
    /// Every diagnostic, rendered so the assertions compare whole SETS rather
    /// than probing for one code. The fixtures here withhold `Probe.Deep` on
    /// purpose, so they carry the partial closure's own errors — TRULIC2009 for
    /// the absent module and TRULIC2001 for the alias base it cannot reach —
    /// and a filtered assertion would let a NEW unrelated error hide among
    /// them.
    /// </summary>
    private static List<string> Rendered(IEnumerable<Diagnostic> diagnostics) =>
        diagnostics
            .Select(d => $"{d.Code} ({d.Location.Line},{d.Location.Column}) {d.Message}")
            .ToList();

    // The two errors every partial-closure fixture below is expected to carry.
    private const string AbsentModule = "TRULIC2009 (3,1) Module 'Probe.Deep' not found";
    private const string UnreachableBase = "TRULIC2001 (5,12) Type 'Bit' is not defined";

    [Fact]
    public void ZeroHappyPathRows_Reports_TRULIC3001_OverAPartialSet()
    {
        var diagnostics = Analyze(
            "module Probe.NoRows\n\nimport Probe.Mid { Flag }\n\n"
            + "pure Pick(f: Flag, p: Boolean): Integer\n"
            + CountedUndeterminedMatch);

        // The COMPLETE set: the closure's own two errors, and TRULIC3001
        // naming `Pick` at its declaration. A filtered existence check stays
        // green if the diagnostic loses the name, defaults its location to
        // (0,0), or arrives beside a new unrelated error — and this fixture
        // withholds a module on purpose, so that last one is not hypothetical.
        Assert.Equal(
            new[]
            {
                AbsentModule,
                UnreachableBase,
                "TRULIC3001 (5,1) Function 'Pick' has no happy-path verification",
            },
            Rendered(diagnostics));
    }

    [Fact]
    public void RowsPresent_OverAPartialSet_ReportOnlyTheClosuresOwnErrors()
    {
        var diagnostics = Analyze(
            "module Probe.WithRows\n\nimport Probe.Mid { Flag }\n\n"
            + "pure Pick(f: Flag, p: Boolean): Integer\n"
            + "  verify \"row 1\" {\n    (true, false) == 1\n  }\n"
            + CountedUndeterminedMatch);

        // The complete set: the closure's two errors and nothing else. One
        // row leaves two arms untaken, and analysis does not say so.
        Assert.Equal(new[] { AbsentModule, UnreachableBase }, Rendered(diagnostics));
    }

    /// <summary>
    /// The same over a whole set: one row of a nine-arm match is no analysis
    /// diagnostic. The run names the eight untaken arms
    /// (<c>OutcomeObligationTests.OneRowOfATwelveArmMatch_NamesTheElevenArmsNoRowTakes</c>).
    /// </summary>
    [Fact]
    public void OneRowOfAWideMatch_IsNoAnalysisDiagnostic()
    {
        var diagnostics = SemanticAnalyzer.Analyze(
            [TrulicParser.Parse(
            "module Probe.Determined\n\n"
            + "pure Pick(n: Integer, p: Boolean): Integer\n"
            + "  verify \"row 1\" {\n    (1, false) == 1\n  }\n"
            + "{\n"
            + "  return match n {\n"
            + "    1 => 1\n    2 => 2\n    _ when p => 3\n    _ when p => 4\n"
            + "    _ when p => 5\n    _ when p => 6\n    _ when p => 7\n"
            + "    _ when p => 8\n    _ => 9\n"
            + "  };\n"
            + "}\n")]).Diagnostics.ToList();

        Assert.Empty(Rendered(diagnostics));
    }
}
