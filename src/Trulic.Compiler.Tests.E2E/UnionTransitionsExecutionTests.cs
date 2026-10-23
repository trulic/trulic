using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A union's own <c>transitions</c> block (#744), compiled through Roslyn and
/// RUN: the creation entry, the arrows, <c>=&gt; unchanged</c>, the block's own
/// <c>NotAllowed(State, Command)</c> refusal and the generated
/// <c>IsTerminal</c>. The verify rows run through the emitted manifest, so a
/// row that writes a bare state on both sides is a measured verdict.
/// </summary>
public class UnionTransitionsExecutionTests
{
    private const string Source = """
        module Probe.UnionMachine

        union PostStatus {
          Draft
          Review
          Published
          Archived

          transitions {
            Write: init => Draft
            Submit: Draft => Review
            Approve: Review => Published
            Archive: [Draft, Review, Published] => Archived
            Touch: [Draft, Review] => unchanged

            never Published => Draft
            never ever Archived => Published

            verify "the review path" {
              Submit(Draft) == PostStatus.Review
              Approve(Review) == Published
              Touch(Review) == Review
            }

            verify "refusals" {
              Approve(Draft) rejects NotAllowed
              Touch(Archived) rejects NotAllowed
            }
          }
        }
        """;

    [Fact]
    public void TheEntries_RunAsDeclared()
    {
        var assembly = Compile(Source);
        var status = assembly.GetType("Probe.UnionMachine.PostStatus")!;
        var transitions = assembly.GetType("Probe.UnionMachine.PostStatusTransitions")!;
        object State(string name) => status.GetField(name, BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        object Call(string entry, params object[] args) =>
            transitions.GetMethod(entry, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, args)!;
        static object Property(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value)!;

        // The creation entry takes no state.
        var written = Call("Write");
        Assert.True((bool)Property(written, "IsOk"));
        Assert.Equal(State("Draft"), Property(written, "Value"));

        var submitted = Call("Submit", State("Draft"));
        Assert.Equal(State("Review"), Property(submitted, "Value"));

        // `=> unchanged` accepts the command and keeps the state.
        var touched = Call("Touch", State("Review"));
        Assert.True((bool)Property(touched, "IsOk"));
        Assert.Equal(State("Review"), Property(touched, "Value"));

        // A state the transition lists no arrow from is the block's own refusal.
        var refused = Call("Approve", State("Draft"));
        Assert.False((bool)Property(refused, "IsOk"));
        var refusal = Property(refused, "Error");
        Assert.True((bool)Property(refusal, "IsNotAllowed"));
        Assert.Equal("NotAllowed(Draft, Approve)", refusal.ToString());
        Assert.Equal(
            typeof(TransitionRejection<,>).MakeGenericType(status, typeof(NoRejection)),
            refusal.GetType().BaseType);

        // Archived is entered and never left; Published is left by Archive.
        Assert.Equal(
            [false, false, false, true],
            new[] { "Draft", "Review", "Published", "Archived" }
                .Select(name => (bool)Call("IsTerminal", State(name))));
    }

    [Fact]
    public void TheVerifyRows_RunAndHold_AndAWrongRowFails()
    {
        Assert.Equal(
            [
                ("the review path", true), ("the review path", true), ("the review path", true),
                ("refusals", true), ("refusals", true),
            ],
            RunRows(Source));

        // The same block with one wrong expectation: the row runs and fails,
        // so a passing row above is a verdict and not a row that never ran.
        var wrong = Source.Replace("Approve(Review) == Published", "Approve(Review) == Archived", StringComparison.Ordinal);
        Assert.Equal(
            [
                ("the review path", true), ("the review path", false), ("the review path", true),
                ("refusals", true), ("refusals", true),
            ],
            RunRows(wrong));
    }

    [Fact]
    public void AGenericUnionsEntries_CompileAndRun_WithTheInstantiationTheHostNames()
    {
        // A creation entry of a generic union takes no state, so nothing in
        // its arguments fixes `T`: the entry is a generic method and the host
        // names the instantiation. A verify row names it only through a value that pins `T`
        // (TRULIC2145 otherwise; see AGenericUnionsRows_WhoseValuesPinT_RunAtThatInstantiation).
        var assembly = Compile("""
            module Probe.GenericMachine

            union Box<T> {
              Empty
              Full(V: T)

              transitions {
                Make: init => Empty
                Fill(v: T): Empty => Full(v)
              }
            }
            """);
        var transitions = assembly.GetType("Probe.GenericMachine.BoxTransitions")!;
        static object Property(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value)!;
        object Call(string entry, params object[] args) =>
            transitions.GetMethod(entry, BindingFlags.Public | BindingFlags.Static)!
                .MakeGenericMethod(typeof(long)).Invoke(null, args)!;

        var made = Call("Make");
        Assert.True((bool)Property(made, "IsOk"));
        var empty = Property(made, "Value");
        Assert.Equal("Box`1", empty.GetType().BaseType!.GetGenericTypeDefinition().Name);

        var filled = Call("Fill", empty, 7L);
        Assert.True((bool)Property(filled, "IsOk"));
        Assert.Equal(7L, Property(Property(filled, "Value"), "V"));
    }

    [Fact]
    public void AGenericUnionsRows_WhoseValuesPinT_RunAtThatInstantiation()
    {
        // #744 C5 (option A): `1` at `v: T` pins `T = Integer`, so the row
        // calls `BoxTransitions.Fill<long>(Box<long>.Empty, 1)` and compares
        // with `Box<long>.Full(1)`. A wrong expectation fails, so the passes
        // are verdicts.
        const string generic = """
            module Probe.GenericRows

            union Box<T> {
              Empty
              Full(V: T)

              transitions {
                Make: init => Empty
                Fill(v: T): Empty => Full(v)

                verify "fill" {
                  Fill(Empty, 1) is Full(1)
                  Fill(Box.Empty, 2) == Box.Full(2)
                  Fill(Full(3), 4) rejects NotAllowed
                }
              }
            }
            """;
        Assert.Equal([("fill", true), ("fill", true), ("fill", true)], RunRows(generic));
        Assert.Equal(
            [("fill", false), ("fill", true), ("fill", true)],
            RunRows(generic.Replace("Fill(Empty, 1) is Full(1)", "Fill(Empty, 1) is Full(5)", StringComparison.Ordinal)));
    }

    private static List<(string Block, bool Passed)> RunRows(string source)
    {
        var assembly = Compile(source);
        return EmittedManifest.EntriesIn(assembly)
            .Select(entry =>
            {
                var context = new RecordingRunContext();
                entry.Run(context);
                return (entry.Block, context.Outcome == VerifyOutcome.Pass);
            })
            .ToList();
    }

    private static Assembly Compile(string source)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["Probe.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "UnionTransitions_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "union transitions");
        return Assembly.Load(pe.ToArray());
    }
}
