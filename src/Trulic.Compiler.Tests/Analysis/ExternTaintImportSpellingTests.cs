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

    private const string ExternAlpha = """
        extern module Alpha.Lib

        /// Hashes a value on the host.
        extern Sha(text: String): String
        """;

    private const string PlainBeta = """
        module Beta.Lib

        /// Doubles a number.
        pure Twice(n: Integer): Integer
          verify "doubles" {
            (2) == 4
          }
        {
          return n * 2;
        }
        """;

    /// <summary>
    /// TWO imports answer to one prefix. Every import contributes its module
    /// path's last segment, so <c>Alpha.Lib</c> and <c>Beta.Lib as W</c> both
    /// answer to <c>Lib</c>, and the prefix alone cannot say which is meant.
    /// The callee's SHORT NAME is what separates them, exactly as the symbol
    /// table separates them when it registers <c>Lib.Sha</c>.
    /// <para>
    /// Keyed by prefix alone and taking the last writer, the second import
    /// evicts the first and the edge disappears — a missed TRULIC3013 and a
    /// false <c>reachesExtern</c>, and the answer moves with the ORDER the
    /// imports are written. Both orders are cells here for that reason.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("extern-first", "import Alpha.Lib\nimport Beta.Lib as W")]
    [InlineData("extern-second", "import Beta.Lib as W\nimport Alpha.Lib")]
    public void ASharedPrefix_ResolvesByTheCalleesShortName(string order, string importLines)
    {
        var modules = new List<ModuleDecl>
        {
            TrulicParser.Parse(ExternAlpha),
            TrulicParser.Parse(PlainBeta),
            TrulicParser.Parse($$"""
                module Sp.App

                {{importLines}}

                /// Reaches the extern through a prefix two imports claim.
                pure Use(t: String): String
                  rejects ExternFault
                  verify "hashes" {
                    ("a") == "a"
                  }
                {
                  return Lib.Sha(t);
                }
                """),
        };

        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            $"{order}: expected a clean analysis, got:\n"
            + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var taint = ExternTaintAnalyzer.Analyze(modules);

        Assert.True(taint.ReachesExtern("Sp.App.Use"),
            $"{order}: only Alpha.Lib declares `Sha`, so `Lib.Sha` names it whichever import "
            + "is written first — a prefix-keyed map that takes the last writer loses the "
            + "edge, and the taint gate stops firing");
    }
}
