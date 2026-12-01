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
/// The taint gate emits refusals — <c>TRULIC3013</c> on a <c>verify … forall</c> claim over an
/// extern-reaching function, and the <c>reachesExtern</c> flag the docs carry —
/// so a call edge the graph misses is a MISSED REFUSAL. That is the direction
/// AGENTS.md says needs the over-approximate input, and it is why the call
/// graph reads the import-spelling owner instead of treating an <c>as</c> alias
/// as replacing the module path's last segment.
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

    // =====================================================================
    // The claimant cross.
    //
    // A prefix may be claimed by several imports, and which one a call names
    // decides whether the taint gate fires. Every dimension of that resolution
    // is an axis here, derived rather than listed:
    //
    //   MODULE          which claimants are present, including one that admits
    //                   the name without declaring it
    //   ADMISSION       per module: unfiltered, admits the name, hides it, or
    //                   TWICE with different lists (the union)
    //   CLAIMANT COUNT  falls out of which modules are present, so the
    //                   one-claimant case is a cell rather than a shortcut
    //   ORDER           every permutation of the import lines
    //
    // The oracle is the language rule, not the analyzer: a call names an
    // import only if that import ADMITS the name, and only a module that
    // DECLARES it can answer. Exactly one such claimant is a resolvable call;
    // two make the qualified spelling a duplicate the symbol table refuses;
    // none leaves nothing to call.
    // =====================================================================

    /// <summary>Declares <c>Run</c> as an extern, plus a union a list can take
    /// instead.</summary>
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

    /// <summary>Declares the same short name in Trulic.</summary>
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

    /// <summary>
    /// Claims the prefix and declares NO <c>Run</c>. An unfiltered import of it
    /// ADMITS every name, including one it does not have — which is the only
    /// way to reach "admits but does not declare", and the case the declaring
    /// half of the conjunction exists for.
    /// </summary>
    private const string DecoyGamma = """
        module Deco.Lib

        /// A union a selective import can take instead.
        union Mark {
          E
          F
        }

        /// Something other than Run.
        pure Decorate(n: Integer): Integer
          verify "decorates" {
            (2) == 2
          }
        {
          return n;
        }
        """;

    private sealed record Claimant(string Path, string Spare, bool DeclaresRun);

    private static readonly Claimant Alpha = new("Alpha.Lib", "Other", DeclaresRun: true);
    private static readonly Claimant Beta = new("Beta.Lib", "Spare", DeclaresRun: true);
    private static readonly Claimant Deco = new("Deco.Lib", "Mark", DeclaresRun: false);

    /// <summary>How one module is imported. <c>null</c> is absent; the rest are
    /// the import lines that module contributes.</summary>
    private static IEnumerable<(string Axis, string[]? Lists)> Admissions(Claimant c)
    {
        yield return ("absent", null);
        yield return ("unfiltered", []);
        if (c.DeclaresRun)
            yield return ("admits", ["Run"]);
        yield return ("hides", [c.Spare]);
        if (c.DeclaresRun)
            yield return ("twice-hides-then-admits", [c.Spare, "Run"]);
    }

    /// <summary>Whether the module's imports, taken together, admit
    /// <c>Run</c> — an unfiltered import admits everything, and two imports
    /// admit the union of their lists.</summary>
    private static bool AdmitsRun(string[]? lists) =>
        lists is not null
        && (lists.Length == 0 || lists.Any(l => l.Length == 0 || l == "Run"));

    /// <summary>The alias Beta's imports carry, when the cell aliases them. An
    /// alias ADDS a spelling, so the shared last segment must keep claiming the
    /// import either way — which is the property this axis pins.</summary>
    private const string BetaAlias = "W";

    private static IEnumerable<string> LinesFor(Claimant c, string[]? lists, bool aliased)
    {
        if (lists is null) yield break;
        var head = $"import {c.Path}" + (aliased ? $" as {BetaAlias}" : "");
        if (lists.Length == 0)
        {
            yield return head;
            yield break;
        }
        foreach (var l in lists)
            yield return $"{head} {{ {l} }}";
    }

    private static IEnumerable<IReadOnlyList<T>> Permutations<T>(IReadOnlyList<T> items)
    {
        if (items.Count <= 1) { yield return items; yield break; }
        for (var i = 0; i < items.Count; i++)
        {
            var rest = items.Where((_, j) => j != i).ToList();
            foreach (var tail in Permutations(rest))
                yield return new[] { items[i] }.Concat(tail).ToList();
        }
    }

    public static IEnumerable<object[]> ClaimantCells()
    {
        foreach (var (alphaAxis, alphaLists) in Admissions(Alpha))
            foreach (var (betaAxis, betaLists) in Admissions(Beta))
                foreach (var (decoAxis, decoLists) in Admissions(Deco))
                    foreach (var betaAliased in new[] { false, true })
                    {
                        if (betaAliased && betaLists is null) continue;
                        var lines = LinesFor(Alpha, alphaLists, aliased: false)
                            .Concat(LinesFor(Beta, betaLists, betaAliased))
                            .Concat(LinesFor(Deco, decoLists, aliased: false))
                            .ToList();
                        if (lines.Count == 0) continue;

                        // The prefixes this program can write: the last segment
                        // every import shares, plus Beta's alias when it has one.
                        // The alias names ONE import, so it is the spelling that
                        // separates claimants rather than pooling them.
                        var spellings = betaAliased
                            ? new[] { "Lib", BetaAlias }
                            : ["Lib"];

                        // Every ordering while that is small; the widest shapes
                        // take the two that bracket them, since the defect this
                        // crosses was always first-written-wins.
                        var orders = lines.Count <= 3
                            ? Permutations(lines).ToList()
                            : [lines, lines.AsEnumerable().Reverse().ToList()];
                        foreach (var spelling in spellings)
                            for (var i = 0; i < orders.Count; i++)
                                yield return
                                [
                                    alphaAxis, betaAxis, decoAxis, betaAliased, spelling, i,
                                    string.Join("\n", orders[i]),
                                ];
                    }
    }

    [Theory]
    [MemberData(nameof(ClaimantCells))]
    public void AClaimantIsChosenByWhatItAdmitsAndDeclares(
        string alphaAxis, string betaAxis, string decoAxis, bool betaAliased, string spelling,
        int order, string imports)
    {
        var cell = $"alpha-{alphaAxis}/beta-{betaAxis}/deco-{decoAxis}/"
            + $"{(betaAliased ? "beta-aliased" : "no-alias")}/{spelling}/order-{order}";

        var alphaLists = Admissions(Alpha).Single(a => a.Axis == alphaAxis).Lists;
        var betaLists = Admissions(Beta).Single(a => a.Axis == betaAxis).Lists;
        // Admission is what the BARE namespace sees, so two admitting imports
        // collide whatever prefix the call is written with.
        var admitting = new List<Claimant>();
        if (AdmitsRun(alphaLists)) admitting.Add(Alpha);
        if (AdmitsRun(betaLists)) admitting.Add(Beta);

        // Which of them the CALL names is the spelling's question: the shared
        // last segment is claimed by every import, Beta's alias by Beta alone.
        var sharedPrefix = spelling == "Lib";
        var answerable = admitting.Where(m => sharedPrefix || m == Beta).ToList();

        var rejects = answerable is [var claimant] && claimant == Alpha ? "rejects ExternFault" : "";

        var modules = new List<ModuleDecl>
        {
            TrulicParser.Parse(ExternAlpha),
            TrulicParser.Parse(PlainBeta),
            TrulicParser.Parse(DecoyGamma),
            TrulicParser.Parse($$"""
                module Sp.App

                {{imports}}

                /// Calls through a prefix the imports may share.
                pure Use(n: Integer): Integer
                  {{rejects}}
                  verify "uses" {
                    (2) == 2
                  }
                {
                  return {{spelling}}.Run(n);
                }
                """),
        };

        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        if (admitting.Count >= 2)
        {
            Assert.True(errors.Count > 0,
                $"{cell}: two imports admit `Run`, so each visible name has two sources and "
                + "analysis must refuse it");
            return;
        }

        var taint = ExternTaintAnalyzer.Analyze(modules);
        var reaches = taint.ReachesExtern("Sp.App.Use");

        if (answerable.Count == 0)
        {
            // Nothing admits `Run`, so there is no callee. Analysis is silent on
            // that and the emitted C# fails with CS0103 — recorded against #719's
            // cause and measured identical before #714. What this grid claims is
            // the taint answer: no callee, no edge, in every order.
            Assert.False(reaches,
                $"{cell}: no import admits `Run`, so there is nothing to reach and the "
                + "answer must not move with import order");
            return;
        }

        Assert.True(errors.Count == 0,
            $"{cell}: exactly one import admits `Run`, so this is a legal program:\n"
            + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var expected = answerable[0] == Alpha;
        Assert.True(reaches == expected,
            $"{cell}: the call names the one import that admits AND declares `Run`, so the "
            + $"taint answer is {expected} in every order. A chooser that skips the admission "
            + "test answers for an import that never brought the name in; one that skips the "
            + "declaring test answers for Deco.Lib, which admits every name and has no `Run`");
    }
}
