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
/// A call to a <c>contextual</c> callee carries the capability arguments its
/// emitted signature requires (#655, fixed in #602 review round 26).
/// <para>
/// <c>FunctionEmitter</c> appends one required parameter per declared capability
/// (ADR-0011), and the body call site emitted the written arguments alone — so
/// an ordinary call was C# with too few arguments (CS7036) on a program analysis
/// accepts. The manifest emitter has threaded capabilities since they existed,
/// which is what made the gap visible: two call paths reading one signature and
/// disagreeing about it.
/// </para>
/// <para>
/// Clean is the default. The two broken cells are asserted in BOTH directions —
/// each names the issue that explains it, so a change that fixes one fails here
/// rather than passing silently.
/// </para>
/// </summary>
public class ContextualCapabilityThreadingTests
{
    private const string Moment = "2026-01-01T00:00:00Z";
    private const string Cause = "11111111-1111-1111-1111-111111111111";

    private static string Prog(string calleeCaps, string callerCaps, string callerVerify, string call)
    {
        var calleeMoment = calleeCaps.Length > 0 ? $", moment: \"{Moment}\"" : "";
        return $$"""
            module App

            contextual Read(n: Integer): Boolean
              {{calleeCaps}}
              verify "reads" {
                (1{{calleeMoment}}) == true
                (0{{calleeMoment}}) == false
              }
            {
              return n > 0;
            }

            contextual Pick(n: Integer): Integer
              {{callerCaps}}
              verify "smoke" {
            {{callerVerify}}
              }
            {
              return match {{call}} {
                true => 1
                false => 2
              };
            }
            """;
    }

    private const string ShapeReceiver = """
        module App

        shape Settings {
          N: Integer

          example One {
            N: 1
          }
        }

        contextual Read(s: Settings): Boolean
          using [Moment]
          verify "reads" {
            (Settings.One, moment: "2026-01-01T00:00:00Z") == true
          }
        {
          return s.N > 0;
        }

        contextual Pick(s: Settings): Integer
          using [Moment]
          verify "smoke" {
            (Settings.One, moment: "2026-01-01T00:00:00Z") == 1
          }
        {
          return match s.Read() {
            true => 1
            false => 2
          };
        }
        """;

    /// <param name="Roslyn">
    /// The exact set of C# error codes the emit must produce. Empty is clean;
    /// a non-empty set is a defect asserted in both directions against the issue
    /// named beside it.
    /// </param>
    public sealed record Cell(string Source, string[] Roslyn, string Why);

    private static readonly Dictionary<string, Cell> Cells = new(StringComparer.Ordinal)
    {
        ["caller and callee declare the same capability"] = new(
            Prog("using [Moment]", "using [Moment]",
                $"    (1, moment: \"{Moment}\") == 1\n    (0, moment: \"{Moment}\") == 2",
                "Read(n)"),
            [], "the reported shape"),

        ["the caller declares more than the callee needs"] = new(
            Prog("using [Moment]", "using [Moment, CauseId]",
                $"    (1, moment: \"{Moment}\", causeId: \"{Cause}\") == 1\n"
                + $"    (0, moment: \"{Moment}\", causeId: \"{Cause}\") == 2",
                "Read(n)"),
            [], "only the callee's declared capabilities are passed, in its declared order"),

        ["the UFCS spelling, extension-eligible receiver"] = new(
            ShapeReceiver, [],
            "a contextual callee is not lowered — it emits as an extension method — so the call "
            + "arrives as a member access and needs the identical threading"),

        ["the callee declares no capabilities (control)"] = new(
            Prog("", "using [Moment]",
                $"    (1, moment: \"{Moment}\") == 1\n    (0, moment: \"{Moment}\") == 2",
                "Read(n)"),
            [], "nothing to thread; without this the grid could pass on a rule that threads always"),

        // BROKEN, deliberately. The caller has no `causeId` to pass, and nothing
        // reports that: capability subset checking across a call has no
        // diagnostic. Threading a name that is not in scope would turn CS7036
        // into CS0103, so the emitter declines and the program keeps its error.
        ["the caller lacks a capability the callee needs"] = new(
            Prog("using [Moment, CauseId]", "using [Moment]",
                $"    (1, moment: \"{Moment}\") == 1\n    (0, moment: \"{Moment}\") == 2",
                "Read(n)"),
            ["CS7036"], "#657 — no diagnostic exists for a capability the caller cannot supply"),

        // A primitive receiver is not eligible for the `this` modifier, so a
        // contextual callee over one emits as a plain static method — and the
        // lowering now asks the emitter that question instead of approximating
        // it with purity, so the UFCS spelling lowers here and stays a member
        // access over a shape receiver (#658). Both capability settings are
        // kept: they are what separated #658 from #655, and threading still has
        // to happen through the lowered call.
        ["the UFCS spelling, primitive receiver"] = new(
            Prog("using [Moment]", "using [Moment]",
                $"    (1, moment: \"{Moment}\") == 1\n    (0, moment: \"{Moment}\") == 2",
                "n.Read()"),
            [], "lowered to a plain static call, with the caller's capability threaded"),

        ["the UFCS spelling, primitive receiver, no capabilities"] = new(
            Prog("", "using [Moment]",
                $"    (1, moment: \"{Moment}\") == 1\n    (0, moment: \"{Moment}\") == 2",
                "n.Read()"),
            [], "lowered to a plain static call; nothing to thread"),
    };

    public static TheoryData<string> CellNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in Cells.Keys)
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(CellNames))]
    public void EveryCapabilityRelationEmitsItsDeclaredResult(string cellName)
    {
        var cell = Cells[cellName];
        var modules = new List<ModuleDecl> { TrulicParser.Parse(cell.Source) };

        var analysis = SemanticAnalyzer.Analyze(modules);
        var analysisErrors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(Array.Empty<string>(), analysisErrors);

        var emitted = CodeGenPipeline.EmitProject(modules, ["App.trulic"], config: null).ToList();

        var compilation = CSharpCompilation.Create(
            "CapabilityThreading_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        var codes = result.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(cell.Roslyn.OrderBy(c => c, StringComparer.Ordinal).ToArray(), codes);
    }

    /// <summary>
    /// Compiling is not the claim for a LOWERED call. `n.Read()` becomes
    /// `Read(n, moment)`, which puts the receiver into an argument list beside
    /// the threaded capability — an order or a drop that Roslyn cannot see,
    /// because every parameter after the receiver is a capability of a
    /// different type only by luck. So the primitive-receiver cell executes and
    /// checks both answers (#658).
    /// </summary>
    [Fact]
    public void TheLoweredPrimitiveReceiverCall_KeepsItsReceiverAndAnswersBothWays()
    {
        var modules = new List<ModuleDecl>
        {
            TrulicParser.Parse(Prog("using [Moment]", "using [Moment]",
                $"    (1, moment: \"{Moment}\") == 1\n    (0, moment: \"{Moment}\") == 2",
                "n.Read()")),
        };
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);

        var emitted = CodeGenPipeline.EmitProject(modules, ["App.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "CapabilityThreadingExec_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "lowered primitive-receiver UFCS call");
        var assembly = System.Reflection.Assembly.Load(pe.ToArray());

        var pick = assembly.GetType("App.AppFunctions")!.GetMethod(
            "Pick",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        Assert.NotNull(pick);

        var moment = DateTimeOffset.Parse(Moment, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(1L, pick!.Invoke(null, [1L, moment]));
        Assert.Equal(2L, pick.Invoke(null, [0L, moment]));
    }
}
