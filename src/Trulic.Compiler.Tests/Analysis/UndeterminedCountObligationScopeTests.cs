using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The undetermined-count decline gates the JUDGMENT that reads the count, not
/// every judgment `ObligationPolicy.JudgeHappyPaths` can return.
/// <para>
/// `JudgeHappyPaths` answers `MissingHappyPath` from <c>happyPaths == 0</c>
/// before it reads <c>required</c> at all, so that outcome is determined
/// however unresolvable the trace count is. Suppressing it alongside
/// `InsufficientTraces` silences "this function has no happy-path verification"
/// — the diagnostic most worth keeping in an editor holding a partial import
/// set, which is exactly the state that makes the count unresolvable.
/// </para>
/// <para>
/// The policy is still asked unconditionally: `happyPaths == 0` is its rule and
/// restating it in C# would fork the moment its first branch moved.
/// </para>
/// </summary>
public class UndeterminedCountObligationScopeTests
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
    public void ZeroHappyPathRows_StillReports_EvenWhenTheCountIsUndetermined()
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
    public void RowsPresent_AndTheCountUndetermined_LeavesTheCountDependentCheckSuppressed()
    {
        // The other direction, and the reason the decline exists: with rows
        // present the judgment turns entirely on `required`, which this module
        // set cannot answer. One row against a requirement computed over arms
        // codegen drops would be a TRULIC3005 the CLI does not produce.
        var diagnostics = Analyze(
            "module Probe.WithRows\n\nimport Probe.Mid { Flag }\n\n"
            + "pure Pick(f: Flag, p: Boolean): Integer\n"
            + "  verify \"row 1\" {\n    (true, false) == 1\n  }\n"
            + CountedUndeterminedMatch);

        // Complete set again, which is what makes this an "absent for the RIGHT
        // reason" assertion: the closure's two errors and NOTHING else. The row
        // present satisfies the zero-row obligation, so the silence is the
        // policy answering; the count-dependent judgment is the only thing the
        // guard suppressed.
        Assert.Equal(new[] { AbsentModule, UnreachableBase }, Rendered(diagnostics));
    }

    /// <summary>
    /// The anti-vacuity control. Without it, the suppression assertion above
    /// would be satisfied by an analyzer that never emits TRULIC3005 at all.
    /// <para>
    /// It cannot be the same shape with the chain resolved: resolving it
    /// CLOSES the match on the literal pair and drops the guarded arm, which
    /// lowers the requirement — the resolved twin is correctly silent, so it
    /// proves nothing about the harness. An Integer subject keeps every arm
    /// live and the requirement above one row.
    /// </para>
    /// </summary>
    [Fact]
    public void ADeterminedCountWithTooFewRows_StillFires()
    {
        // Analysed ALONE: `Mid()` itself imports the withheld module, so
        // including it would import this control's noise as well.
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

        // Nothing withheld here, so the complete set is the one diagnostic.
        Assert.Equal(
            new[]
            {
                "TRULIC3005 (3,1) Function 'Pick' requires 4 distinct happy-path execution "
                + "trace(s) (TCC-scaled) but has only 1 verify row(s); add row(s) exercising "
                + "different paths",
            },
            Rendered(diagnostics));
    }
}
