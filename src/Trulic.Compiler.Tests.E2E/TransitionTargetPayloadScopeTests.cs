using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A transition arrow's target payload is executable code. The emitter lowers it
/// into the entry method beside the guards and the <c>with</c> updates, and
/// <c>Binding.CodeRootEnumerator</c> roots it as
/// <c>CodeRootKind.TransitionTarget</c>, but
/// <c>UndefinedReferenceAnalyzer.AnalyzeStructure</c> walked every arrow position
/// EXCEPT that one, so an argument naming nothing passed <c>compile check</c> and
/// reached the host compiler as a raw CS0103
/// (<c>probes/979-transition-target-payload-unresolved</c>).
/// <para>
/// The grid crosses the SHAPES a payload carries rather than the one reported
/// name. A refused cell reports the same TRULIC2002 the analyzer reports for
/// that name anywhere else; an admitted cell passes the check AND compiles.
/// A third grid holds what crossing the mechanism found: the arrow's REWRITE
/// skips the target too, so a field or a function in a payload passes the check
/// and still fails Roslyn. Those cells assert the violation rather than hide it,
/// and they go red when the rewrite owner answers.
/// </para>
/// <para>
/// The three grids are HAND-KEPT, and nothing crosses them against an owner. The
/// target grammar is <c>ParsePostfixExpr</c>, and no owner enumerates the
/// expression forms under it, so a payload shape missing from these grids is a
/// shape this gate does not judge: the walk could stop reaching it with every
/// cell here still green. A review that finds such a shape lands it in
/// <c>probes/</c>, which is the corpus that does answer a membership question.
/// </para>
/// </summary>
public class TransitionTargetPayloadScopeTests
{
    private static string Module(string target, string extra = "") => $$"""
        module Probe.TargetPayload

        union St {
          Draft
          Cancelled(Reason: String)
        }

        pure Describe(text: String): String
          verify "echoes its input" {
            ("a") == "a"
          }
        {
          return text;
        }

        shape Order {
          Status: St
          Note: String

          example Open {
            Status: St.Draft
            Note: "note"
          }

          transitions on Status {
            using [Moment]
            Cancel(reason: String) {
              Draft => {{target}}
            }
        {{extra}}
          }
        }
        """;

    /// <summary>
    /// The payload shapes the walk must refuse. Each names nothing at all, and
    /// each sits one form deeper than the last: a bare argument, a nested call's
    /// argument, a dotted name's head, a binder's arm body, and the same argument
    /// under a qualified target spelling.
    /// </summary>
    private static readonly Dictionary<string, string> Refused = new(StringComparer.Ordinal)
    {
        ["a bare name"] = "Cancelled(reasn)",
        ["an unknown function"] = "Cancelled(Describ(reason))",
        ["a name under a known call"] = "Cancelled(Describe(reasn))",
        ["a dotted name's head"] = "Cancelled(Nonsense.Label)",
        ["a name in a match arm body"] = """
            Cancelled(match Status {
                    Draft => reasn
                    Cancelled(r) => r
                  })
            """,
        ["a name under a qualified target"] = "St.Cancelled(reasn)",
    };

    /// <summary>
    /// The payload shapes that must pass the check AND compile. Each names
    /// something the emitted entry method holds without help: a parameter of the
    /// transition, or a literal, which names nothing at all.
    /// </summary>
    private static readonly Dictionary<string, string> Admitted = new(StringComparer.Ordinal)
    {
        ["a transition parameter"] = "Cancelled(reason)",
        ["a literal"] = """Cancelled("fixed")""",
        ["a qualified target"] = "St.Cancelled(reason)",
    };

    /// <summary>
    /// The payload shapes the check admits and the host compiler still refuses.
    /// Every one names something the arrow's REWRITE supplies — a field of the
    /// host, which becomes <c>self.&lt;field&gt;</c>, or a function of the
    /// module, which becomes a qualified call. <c>UfcsRewriter</c> runs that
    /// rewrite over an arrow's checks and its <c>with</c> updates and skips
    /// <c>arrow.TargetVariant</c>, so the name reaches Roslyn verbatim.
    /// <para>
    /// The walk admits them because a field and a function ARE the author's
    /// vocabulary for every other arrow position; refusing them here would put
    /// the emitter's gap into the language. The refusal belongs to the rewrite
    /// owner, and <c>probes/994-transition-target-payload-bare-field</c> records
    /// the measurement until that owner answers. A cell that goes red is the
    /// signal to move it up to <see cref="Admitted"/>.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, string> RewriteResidue = new(StringComparer.Ordinal)
    {
        ["a field of the host"] = "Cancelled(Note)",
        ["a function of the module"] = "Cancelled(Describe(reason))",
        ["a field as a binder's subject"] = """
            Cancelled(match Status {
                    Draft => reason
                    Cancelled(r) => r
                  })
            """,
    };

    public static TheoryData<string> RefusedShapes() => Names(Refused);

    public static TheoryData<string> AdmittedShapes() => Names(Admitted);

    public static TheoryData<string> ResidueShapes() => Names(RewriteResidue);

    private static TheoryData<string> Names(Dictionary<string, string> cells)
    {
        var data = new TheoryData<string>();
        foreach (var name in cells.Keys)
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(RefusedShapes))]
    public void UnresolvablePayload_IsRefusedInTrulic(string shape)
    {
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", Module(Refused[shape]))]);

        Assert.Equal("rejected", outcome.Status);
        Assert.Equal([DiagnosticCodes.UndefinedSymbol], outcome.DiagnosticCodes);
    }

    [Theory]
    [MemberData(nameof(AdmittedShapes))]
    public void BoundPayload_PassesTheCheckAndCompiles(string shape)
    {
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", Module(Admitted[shape]))]);

        Assert.Equal("clean", outcome.Status);
    }

    [Theory]
    [MemberData(nameof(ResidueShapes))]
    public void RewrittenPayload_PassesTheCheckAndStillFailsTheHostCompiler(string shape)
    {
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", Module(RewriteResidue[shape]))]);

        Assert.Equal("invariant-violation", outcome.Status);
        Assert.Equal(["CS0103"], outcome.DiagnosticCodes);
    }

    /// <summary>
    /// Only the call form carries a payload, which is why the walk reads the call
    /// arguments and nothing else. The graph owner refuses every other shape a
    /// target parses as, so a braced payload never reaches the emitter. This cell
    /// fails the moment the target grammar widens, which is when the walk must
    /// follow it.
    /// </summary>
    [Fact]
    public void BracedTargetPayload_IsRefusedByTheGraphOwner()
    {
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", Module("Cancelled { Reason: reasn }"))]);

        Assert.Equal("rejected", outcome.Status);
        Assert.Equal([DiagnosticCodes.UnrecognizedTransitionTarget], outcome.DiagnosticCodes);
    }

    /// <summary>
    /// The run is the property: a payload that names the transition's parameter
    /// must reach the emitted entry method and carry the value into the new
    /// state. The refusal cells above are only half the claim without it.
    /// </summary>
    [Fact]
    public void FixedPayload_CarriesItsValueIntoTheNewState()
    {
        var entries = CompileManifest(Module(
            "Cancelled(reason)",
            """
                    verify "cancel carries the reason" {
                      Cancel(Order.Open, "late") is { Status: St.Cancelled("late") }
                    }
            """));

        var row = entries.Single(e => e.Block == "cancel carries the reason");
        var context = new RecordingRunContext();
        row.Run(context);

        Assert.Equal(VerifyOutcome.Pass, context.Outcome);
    }

    private static IReadOnlyList<VerifyEntry> CompileManifest(string source)
    {
        var module = TrulicParser.Parse(source);

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Semantic analysis reported errors:\n"
            + string.Join(Environment.NewLine, errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject([module], ["Cell.trulic"], config: null).ToList();

        var compilation = CSharpCompilation.Create(
            "TransitionTargetPayload_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted,
            "A transition target payload emitted C# that does not compile");
        return EmittedManifest.EntriesIn(Assembly.Load(pe.ToArray()));
    }
}
