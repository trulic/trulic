using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The emitted shape of a call is a property of the DECLARATION it resolves to,
/// never of the name it is spelled with (#602 review round 26).
/// <para>
/// The callee-emits index was keyed by simple name and ORed across the project,
/// so one emitting <c>Read</c> anywhere marked every <c>Read</c> as emitting. A
/// module calling its own non-emitting <c>Read(): Boolean</c> was then told the
/// call returns <c>DomainOutcome&lt;Boolean&gt;</c>; its exhaustive
/// <c>true</c>/<c>false</c> match went unannotated, the emitter appended the
/// wildcard fallback, and the local <c>Read</c> still emitted as bare
/// <c>bool</c> — so the fallback was unreachable and Roslyn refused the switch
/// with CS8510, on an analysis-clean program.
/// </para>
/// <para>
/// The instrument is emit → Roslyn and nothing else. The arm COUNT that pins
/// rounds 20 and 23 cannot see this one: the defect is the emitter APPENDING an
/// arm the source never wrote, which no property of the source match moves. And
/// the annotation alone would not separate a correct decline from this wrong
/// one, because on a callee whose emitted type really is <c>bool</c> a decline
/// costs the same unreachable fallback a wrong positive does. That is the point
/// of this round: "might emit" is not a safe answer here, so nothing weaker than
/// the right answer will do.
/// </para>
/// <para>
/// The axis is the SCOPE RELATION between the callee the call resolves to and
/// the same-named emitting collider — the dimension the simple-name key erased.
/// Clean is the default; the one non-clean cell is the ambiguous program, which
/// analysis rejects before emit.
/// </para>
/// </summary>
public class CalleeEmitsOwnershipTests
{
    private const string EmittingLib = """
        module Lib

        union Ev {
          Happened
        }

        pure Read(n: Integer): Boolean
          verify "lib read" {
            (1) == true
          }
        {
          emit Ev.Happened;
          return n > 0;
        }
        """;

    private const string PlainMid = """
        module Mid

        pure Read(n: Integer): Boolean
          verify "mid read" {
            (1) == true
          }
        {
          return n > 0;
        }
        """;

    private const string OwnPlainRead = """
        pure Read(n: Integer): Boolean
          verify "app read" {
            (1) == true
          }
        {
          return n > 0;
        }
        """;

    /// <summary>
    /// The caller. Its `match` has NO wildcard, so the emitted switch compiles
    /// only when the subject is known to be `bool` — which is exactly the
    /// question the callee-emits index answers.
    /// </summary>
    private static string Caller(string imports, string ownRead) => $$"""
        module App
        {{imports}}
        {{ownRead}}
        pure Pick(n: Integer): Integer
          verify "pick" {
            (1) == 1
            (0) == 2
          }
        {
          return match Read(n) {
            true => 1
            false => 2
          };
        }
        """;

    /// <param name="Sources">Module sources, in emit order.</param>
    /// <param name="ReadSignatures">
    /// The emitted signature of every <c>Read</c>, sorted — asserted as an exact
    /// set, so a fix that made the caller compile by WRAPPING the local
    /// <c>Read</c> too would fail rather than pass. Which module owns which is
    /// pinned by the Roslyn compile below: the caller's own match is exhausted
    /// by its two arms, so wrapping the callee it resolves to fails CS0029 and
    /// leaving it unannotated fails CS8510.
    /// </param>
    public sealed record Cell(
        string[] Sources,
        string[] Paths,
        string[] AnalysisErrors,
        string[] ReadSignatures);

    private static readonly Dictionary<string, Cell> Cells = new(StringComparer.Ordinal)
    {
        // The reported shape: the collider is in a module the caller cannot even
        // name. Nothing about `App` mentions `Lib`, and `Lib` still changed what
        // `App.Pick` was told about `App.Read`.
        ["collider in an unimported module"] = new(
            [EmittingLib, Caller("", OwnPlainRead)],
            ["Lib.trulic", "App.trulic"],
            [],
            ["public static DomainOutcome<bool> Read(long n)", "public static bool Read(long n)"]),

        // Imported, but the type list hides the function — round 24's rule
        // applied to this index: visibility is by the import's FILTER, not by
        // module name.
        ["collider hidden behind an import filter"] = new(
            [EmittingLib, Caller("import Lib { Ev }", OwnPlainRead)],
            ["Lib.trulic", "App.trulic"],
            [],
            ["public static DomainOutcome<bool> Read(long n)", "public static bool Read(long n)"]),

        // The selected callee is itself IMPORTED. The owner that has to be read
        // is not the calling module, so a fix that special-cased "the module's
        // own functions" would leave this cell broken.
        ["the resolved callee is imported"] = new(
            [EmittingLib, PlainMid, Caller("import Mid { Read }", "")],
            ["Lib.trulic", "Mid.trulic", "App.trulic"],
            [],
            ["public static DomainOutcome<bool> Read(long n)", "public static bool Read(long n)"]),

        // No collider at all. Without this the grid would pass on a resolver
        // that had stopped answering the question entirely.
        ["no collider (control)"] = new(
            [Caller("", OwnPlainRead)],
            ["App.trulic"],
            [],
            ["public static bool Read(long n)"]),

        // The one arrangement where two same-named functions are BOTH visible.
        // It is not a legal program — analysis rejects it as ambiguous — which
        // is what keeps `IntentInferrer`'s own simple-name index from ever
        // having to separate them. Pinned rather than assumed: if TRULIC2003
        // stopped firing here, that index would need the same split this round
        // gave the callee-emits one.
        ["both visible — rejected as ambiguous"] = new(
            [EmittingLib, Caller("import Lib", OwnPlainRead)],
            ["Lib.trulic", "App.trulic"],
            ["TRULIC2003"],
            []),
    };

    public static TheoryData<string> Relations()
    {
        var data = new TheoryData<string>();
        foreach (var name in Cells.Keys)
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(Relations))]
    public void OneEmittingFunctionNeverChangesASameNamedOne(string relation)
    {
        var cell = Cells[relation];
        var modules = cell.Sources.Select(TrulicParser.Parse).ToList();

        var analysis = SemanticAnalyzer.Analyze(modules);
        var codes = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(cell.AnalysisErrors.OrderBy(c => c, StringComparer.Ordinal).ToArray(), codes);

        if (cell.AnalysisErrors.Length > 0)
            return; // A program the pipeline refuses is never emitted.

        var emitted = CodeGenPipeline.EmitProject(modules, cell.Paths, config: null).ToList();

        var signatures = emitted
            .SelectMany(e => e.SourceText.Split('\n'))
            .Where(l => l.Contains(" Read(", StringComparison.Ordinal)
                && l.Contains("static", StringComparison.Ordinal))
            .Select(l => l.Trim())
            .OrderBy(l => l, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            cell.ReadSignatures.OrderBy(l => l, StringComparer.Ordinal).ToArray(),
            signatures);

        var compilation = CSharpCompilation.Create(
            "CalleeEmitsOwnership_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        var errors = result.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Id} {d.Location}: {d.GetMessage()}")
            .ToArray();

        Assert.True(result.Success,
            $"'{relation}' is legal Trulic whose `match` is exhausted by its own two arms. A "
            + "same-named function elsewhere must not make the emitter append a fallback the "
            + "callee's emitted `bool` cannot reach:\n" + string.Join(Environment.NewLine, errors));
    }
}
