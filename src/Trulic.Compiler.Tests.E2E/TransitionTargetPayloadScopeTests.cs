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
/// <c>CodeRootKind.TransitionTarget</c>. Two owners walked every arrow position
/// EXCEPT that one: <c>UndefinedReferenceAnalyzer.AnalyzeStructure</c>, so an
/// argument naming nothing reached the host compiler as a raw CS0103
/// (<c>probes/979-transition-target-payload-unresolved</c>), and
/// <c>UfcsRewriter.RewriteTransitionArrow</c>, so a field or a function reached
/// it the same way (<c>probes/994-transition-target-payload-bare-field</c>).
/// <para>
/// The grids cross the SHAPES a payload carries rather than the one reported
/// name. A refused cell reports the same TRULIC2002 the analyzer reports for
/// that name anywhere else; an admitted cell passes the check AND compiles; and
/// the executing cells run the transition, because a payload that reaches the
/// emitted method and drops its value would satisfy both grids.
/// </para>
/// <para>
/// The grids are HAND-KEPT, and nothing crosses them against an owner. The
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
          Timed(At: Instant)
        }

        error Bad {
          Nope
        }

        pure Describe(text: String): String
          verify "echoes its input" {
            ("a") == "a"
          }
        {
          return text;
        }

        pure Summarize(o: Order): String
          verify "reads the host it takes" {
            (Order.Open) == "note"
          }
        {
          return o.Note;
        }

        shape Order {
          Status: St
          Note: String

          example Open {
            Status: St.Draft
            Note: "note"
          }

          example Blocked {
            Status: St.Draft
            Note: "zz"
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
    /// argument, a dotted name's head, a binder's arm body, a table row's
    /// result, and the same argument under a qualified target spelling.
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
                    Timed(t) => reason
                  })
            """,
        ["a name in a table row result"] = """
            Cancelled(table (reason) {
                    ("x") => reasn
                    (_) => reason
                  })
            """,
        ["a name under a qualified target"] = "St.Cancelled(reasn)",
        ["a name in a case's record literal"] = "Cancelled { Reason: reasn }",
        ["a name in a qualified record literal"] = "St.Cancelled { Reason: reasn }",
        // The receiver is not a value. `self.Field` is a read the emitter
        // lowers; `self` alone has no slot with a type for it, and the emitted
        // `St.Cancelled(self)` is CS1503 rather than a program.
        ["the bare receiver"] = "Cancelled(self)",
        // Under the qualified spelling the narrowing rule's variant door read
        // the receiver as the host and refused it at the field a second time
        // (TRULIC2147); a payload is judged once, by one door, for both
        // spellings (#744; Codex 4408041126 sweep).
        ["the bare receiver under a qualified target"] = "St.Cancelled(self)",
        // A path off the receiver names a member of the HOST — a field, or a
        // function the UFCS spelling lowers. A transition parameter is neither,
        // and the entry method's `self` is the host, so it is CS1061
        // (`probes/994-transition-self-path-names-a-parameter`).
        ["a path off the receiver that no member answers"] = "Cancelled(self.reason)",
    };

    /// <summary>
    /// The payload shapes that must pass the check AND compile. Each names
    /// something the arrow binds — a parameter of the transition, a field of the
    /// host under either spelling, a capability of the block, a function of the
    /// module — or a literal, which names nothing at all.
    /// </summary>
    private static readonly Dictionary<string, string> Admitted = new(StringComparer.Ordinal)
    {
        ["a transition parameter"] = "Cancelled(reason)",
        ["a field of the host"] = "Cancelled(Note)",
        ["the host through self"] = "Cancelled(self.Note)",
        ["a host-first function on the receiver"] = "Cancelled(self.Summarize())",
        ["a function of the module"] = "Cancelled(Describe(reason))",
        ["a capability of the block"] = "Timed(Moment)",
        ["a literal"] = """Cancelled("fixed")""",
        ["a field as a binder's subject"] = """
            Cancelled(match Status {
                    Draft => Note
                    Cancelled(r) => r
                    Timed(t) => reason
                  })
            """,
        ["a qualified target"] = "St.Cancelled(reason)",
        ["a case's record literal"] = "Cancelled { Reason: reason }",
        ["a qualified record literal"] = "St.Cancelled { Reason: Note }",
    };

    public static TheoryData<string> RefusedShapes() => Names(Refused);

    public static TheoryData<string> AdmittedShapes() => Names(Admitted);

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

    /// <summary>
    /// The call form and a case's record literal carry a payload, which is
    /// why the walk reads the call arguments and the literal's field values
    /// and nothing else. A target of any other shape carries none: a bare name
    /// and a dotted name enter their variant with no arguments, and every
    /// remaining shape is one the graph owner cannot place, so it never
    /// reaches the emitter. The record literal joined the target grammar with
    /// #744 (local review N5: <c>compile fix</c> writes it for a two-field
    /// positional target), and the walk followed it; this cell is the one
    /// that failed when it joined. A list literal is still no target.
    /// </summary>
    [Fact]
    public void ATargetOfNoCasesShape_IsRefusedByTheGraphOwner()
    {
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", Module("[reason]"))]);

        Assert.Equal("rejected", outcome.Status);
        Assert.Equal([DiagnosticCodes.UnrecognizedTransitionTarget], outcome.DiagnosticCodes);
    }

    /// <summary>
    /// The run is the property, because a payload that reaches the emitted entry
    /// method and drops its value satisfies both grids above. The cells are the
    /// four spellings of a NAMED value — a parameter, a field bare, the same
    /// field through the receiver, and a call — each asserting which value the
    /// new state holds. The remaining admitted cells are covered as compile-and-
    /// check only: a literal names nothing, and a capability, a qualified target
    /// and a binder over a field carry a value these four already pin.
    /// </summary>
    [Theory]
    [InlineData("a transition parameter", "Cancelled(reason)", "\"late\"")]
    [InlineData("a field of the host", "Cancelled(Note)", "\"note\"")]
    [InlineData("the host through self", "Cancelled(self.Note)", "\"note\"")]
    [InlineData("a function of the module", "Cancelled(Describe(reason))", "\"late\"")]
    [InlineData("a host-first function on the receiver", "Cancelled(self.Summarize())", "\"note\"")]
    [InlineData("a case's record literal", "Cancelled { Reason: reason }", "\"late\"")]
    [InlineData("a qualified record literal", "St.Cancelled { Reason: Note }", "\"note\"")]
    public void Payload_CarriesItsValueIntoTheNewState(string shape, string target, string expected)
    {
        Assert.NotEmpty(shape);
        var entries = CompileManifest(Module(
            target,
            $$"""
                    verify "the payload reaches the new state" {
                      Cancel(Order.Open, "late") is { Status: St.Cancelled({{expected}}) }
                    }
            """));

        var row = entries.Single(e => e.Block == "the payload reaches the new state");
        var context = new RecordingRunContext();
        row.Run(context);

        Assert.Equal(VerifyOutcome.Pass, context.Outcome);
    }

    /// <summary>
    /// The same call in the other two arrow positions, run rather than
    /// classified: a guard that reads the host through a host-first function,
    /// and a <c>with</c> update that writes what one returns.
    /// </summary>
    [Fact]
    public void HostFirstFunctionOnTheReceiver_RunsInTheGuardAndTheUpdate()
    {
        var entries = CompileManifest(Module(
            """
            Cancelled(reason)
                    check self.Summarize() != "zz" rejects Bad.Nope
                    with { Note: self.Summarize() }
            """,
            """
                    verify "the guard and the update both read the host" {
                      Cancel(Order.Open, "late") is { Note: "note" }
                      Cancel(Order.Blocked, "late") rejects Bad.Nope
                    }
            """));

        var rows = entries
            .Where(e => e.Block == "the guard and the update both read the host")
            .ToList();
        Assert.Equal(2, rows.Count);

        foreach (var row in rows)
        {
            var context = new RecordingRunContext();
            row.Run(context);
            Assert.Equal(VerifyOutcome.Pass, context.Outcome);
        }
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
