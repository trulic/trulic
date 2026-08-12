using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Extern taint follows a call through EVERY spelling of its import.
/// <para>
/// The taint gate emits refusals — <c>TRULIC3013</c> on a <c>proof</c> over an
/// extern-reaching function, and the <c>reachesExtern</c> flag the docs carry —
/// so a call edge the graph misses is a MISSED REFUSAL. That is the direction
/// AGENTS.md says needs the over-approximate input, and it is why the call
/// graph reads the import-spelling owner instead of treating an <c>as</c> alias
/// as replacing the module path's last segment (#714 review).
/// </para>
/// </summary>
public class ExternTaintImportSpellingTests
{
    private const string ExternLib = """
        extern module Sp.Lib

        /// Hashes a value on the host.
        extern Sha(text: String): String
        """;

    /// <summary>Every documented spelling of one ALIASED import, each on its own
    /// call. The alias adds a spelling; it does not remove the other two.</summary>
    private const string Consumer = """
        module Sp.App

        import Sp.Lib as Vendor

        /// Reaches the extern through the written alias.
        pure ViaAlias(t: String): String
          rejects ExternFault
          verify "hashes" {
            ("a") == "a"
          }
        {
          return Vendor.Sha(t);
        }

        /// Reaches the extern through the full module path.
        pure ViaFullPath(t: String): String
          rejects ExternFault
          verify "hashes" {
            ("a") == "a"
          }
        {
          return Sp.Lib.Sha(t);
        }

        /// Reaches the extern through the module path's last segment.
        pure ViaLastSegment(t: String): String
          rejects ExternFault
          verify "hashes" {
            ("a") == "a"
          }
        {
          return Lib.Sha(t);
        }
        """;

    [Theory]
    [InlineData("alias", "ViaAlias")]
    [InlineData("full-path", "ViaFullPath")]
    [InlineData("last-segment", "ViaLastSegment")]
    public void EverySpellingOfAnImport_CarriesExternTaint(string spelling, string function)
    {
        var modules = new List<ModuleDecl>
        {
            TrulicParser.Parse(ExternLib),
            TrulicParser.Parse(Consumer),
        };

        // The premise: these are programs the analyzer accepts, so a missing
        // edge is a silent hole rather than a program nobody can write.
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            $"{spelling}: expected a clean analysis, got:\n"
            + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var taint = ExternTaintAnalyzer.Analyze(modules);

        Assert.True(taint.ReachesExtern("Sp.App." + function),
            $"{spelling}: `{function}` calls an extern through a documented spelling of its "
            + "import, so the taint gate must see the edge — a missing edge is a missed "
            + "TRULIC3013 and a docs flag that reads clean");
    }

    /// <summary>The extern claimant. It declares <c>Run</c> and a union, so a
    /// selective import can admit one without the other.</summary>
    private const string ExternAlpha = """
        extern module Alpha.Lib

        /// A union a selective import can take instead.
        union Other {
          A
          B
        }

        /// Runs on the host.
        extern Run(n: Integer): Integer
        """;

    /// <summary>The safe claimant, declaring the same short name in Trulic.</summary>
    private const string PlainBeta = """
        module Beta.Lib

        /// A union a selective import can take instead.
        union Spare {
          C
          D
        }

        /// Runs in Trulic.
        pure Run(n: Integer): Integer
          verify "runs" {
            (2) == 2
          }
        {
          return n;
        }
        """;

    /// <summary>How one import admits the called name: not at all, by naming it,
    /// or by carrying no list.</summary>
    private static readonly (string Axis, string? Selected)[] Admissions =
    [
        ("hides-it", "Other"),
        ("names-it", "Run"),
        ("unfiltered", null),
    ];

    private static string ImportLine(string path, string alias, string? selected, string spare) =>
        $"import {path} as {alias}"
        + (selected is null ? "" : " { " + (selected == "Other" ? spare : selected) + " }");

    /// <summary>
    /// Two imports claim the prefix <c>Lib</c>, and the axes that decide which
    /// one a call names are crossed here: the ORDER the imports are written, and
    /// what EACH import admits.
    /// <para>
    /// The oracle comes from the language rule, not from the analyzer: a call
    /// names an import only when that import admits the name. So exactly one
    /// admitting claimant is a resolvable call, and the taint answer is whether
    /// that claimant is the extern. Two admitting claimants make the qualified
    /// spelling a duplicate, which the symbol table refuses upstream, and no
    /// admitting claimant leaves the name unresolvable.
    /// </para>
    /// <para>
    /// Order is crossed because a map keyed on the prefix alone answers with
    /// whichever import was written last, and admission is crossed because a
    /// chooser that asks only which module DECLARES the name answers for an
    /// import that never brought it in.
    /// </para>
    /// </summary>
    public static IEnumerable<object[]> ClaimantCells()
    {
        foreach (var (externAxis, externSelected) in Admissions)
            foreach (var (safeAxis, safeSelected) in Admissions)
                foreach (var order in new[] { "extern-first", "extern-second" })
                    yield return [externAxis, externSelected!, safeAxis, safeSelected!, order];
    }

    [Theory]
    [MemberData(nameof(ClaimantCells))]
    public void ASharedPrefix_ResolvesByWhatEachImportAdmits(
        string externAxis, string externSelected, string safeAxis, string safeSelected,
        string order)
    {
        var cell = $"extern-{externAxis}/safe-{safeAxis}/{order}";
        var externLine = ImportLine(
            "Alpha.Lib", "C", string.IsNullOrEmpty(externSelected) ? null : externSelected, "Other");
        var safeLine = ImportLine(
            "Beta.Lib", "W", string.IsNullOrEmpty(safeSelected) ? null : safeSelected, "Spare");
        var imports = order == "extern-first"
            ? externLine + "\n" + safeLine
            : safeLine + "\n" + externLine;

        var modules = new List<ModuleDecl>
        {
            TrulicParser.Parse(ExternAlpha),
            TrulicParser.Parse(PlainBeta),
            TrulicParser.Parse($$"""
                module Sp.App

                {{imports}}

                /// Calls through a prefix two imports claim.
                pure Use(n: Integer): Integer
                  rejects ExternFault
                  verify "uses" {
                    (2) == 2
                  }
                {
                  return Lib.Run(n);
                }
                """),
        };

        var externAdmits = externAxis != "hides-it";
        var safeAdmits = safeAxis != "hides-it";
        var admitting = (externAdmits ? 1 : 0) + (safeAdmits ? 1 : 0);

        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        if (admitting == 2)
        {
            Assert.True(errors.Count > 0,
                $"{cell}: both imports admit `Run`, so the qualified spelling is a duplicate "
                + "and analysis must refuse it");
            return;
        }

        // NO import admits `Run`, so the call names nothing. Analysis is silent
        // on that — a pre-existing gap in the undefined-reference rule for a
        // qualified head, measured identical before #714 — so the claim this
        // grid can make is the taint one: no import brings a callee, so there is
        // no edge, in either order.
        if (admitting == 0)
        {
            Assert.False(ExternTaintAnalyzer.Analyze(modules).ReachesExtern("Sp.App.Use"),
                $"{cell}: no import admits `Run`, so there is no callee to reach and the "
                + "answer must not depend on which import was written first");
            return;
        }

        Assert.True(errors.Count == 0,
            $"{cell}: exactly one import admits `Run`, so this is a legal program:\n"
            + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var taint = ExternTaintAnalyzer.Analyze(modules);
        Assert.True(taint.ReachesExtern("Sp.App.Use") == externAdmits,
            $"{cell}: the call names the only import that admits `Run`, so the taint answer "
            + $"is {externAdmits} whichever import is written first — a chooser that reads "
            + "the global short-name index instead of the import's list answers for an "
            + "import that never brought the name in");
    }
}
