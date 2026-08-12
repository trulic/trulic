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
}
