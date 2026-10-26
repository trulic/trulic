using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Guarded arrows (#744), compiled through Roslyn and RUN. The arrows of one
/// transition are read top down and the first whose source matches and whose
/// <c>when</c> holds is taken; a listed source whose guards all fail takes
/// <c>otherwise rejects</c>, and only an unlisted source is
/// <c>NotAllowed</c>. A creation transition's guards choose its start state.
/// </summary>
public class GuardedArrowsExecutionTests
{
    private const string Source = """
        module Probe.Guarded

        union FailureReason {
          Transient
          Permanent
        }

        error JobError {
          TooLow
          GaveUp
        }

        union Deletion {
          NotAttempted
          Candidate
          Deleted
          Failed
          Manual

          transitions {
            Submit(priority: Integer) {
              init => Candidate when priority > 5
              init => NotAttempted when priority > 0
              otherwise rejects JobError.TooLow
            }
            Review: NotAttempted => Candidate
            Fail(reason: FailureReason, attempts: Integer) {
              Candidate => Manual when reason == Permanent || attempts >= 3
              Candidate => Failed
            }
            Retry(attempts: Integer) {
              Failed => Candidate when attempts < 3
              Failed => Manual when attempts < 5
              otherwise rejects JobError.GaveUp
            }
            Succeed: Candidate => Deleted

            verify "submit" {
              Submit(9) == Candidate
              Submit(1) == NotAttempted
              Submit(0) rejects JobError.TooLow
            }
            verify "fail" {
              Fail(Candidate, Permanent, 1) == Manual
              Fail(Candidate, Transient, 3) == Manual
              Fail(Candidate, Transient, 2) == Failed
              Fail(Deleted, Transient, 2) rejects NotAllowed
            }
            verify "retry" {
              Retry(Failed, 1) == Candidate
              Retry(Failed, 4) == Manual
              Retry(Failed, 5) rejects JobError.GaveUp
              Retry(Candidate, 1) rejects NotAllowed
            }
          }
        }
        """;

    [Fact]
    public void TheFirstArrowWhoseGuardHolds_IsTaken()
    {
        var run = new Machine(Compile(Source));

        Assert.Equal(run.State("Manual"), run.Ok("Fail", run.State("Candidate"), run.Reason("Permanent"), 1L));
        Assert.Equal(run.State("Manual"), run.Ok("Fail", run.State("Candidate"), run.Reason("Transient"), 3L));
        Assert.Equal(run.State("Failed"), run.Ok("Fail", run.State("Candidate"), run.Reason("Transient"), 2L));
    }

    [Fact]
    public void AListedSourceWhoseGuardsAllFail_TakesOtherwise_AndAnUnlistedSourceIsNotAllowed()
    {
        var run = new Machine(Compile(Source));

        Assert.Equal(run.State("Candidate"), run.Ok("Retry", run.State("Failed"), 1L));
        Assert.Equal(run.State("Manual"), run.Ok("Retry", run.State("Failed"), 4L));

        var gaveUp = run.Error("Retry", run.State("Failed"), 5L);
        Assert.False((bool)Machine.Property(gaveUp, "IsNotAllowed"));
        Assert.Equal("GaveUp", Machine.Property(gaveUp, "Error").GetType().Name);

        var unlisted = run.Error("Retry", run.State("Candidate"), 1L);
        Assert.True((bool)Machine.Property(unlisted, "IsNotAllowed"));
        Assert.Equal("NotAllowed(Candidate, Retry)", unlisted.ToString());
    }

    [Fact]
    public void ACreationChain_ChoosesTheStartState_AndRejectsWhenNoGuardHolds()
    {
        var run = new Machine(Compile(Source));

        Assert.Equal(run.State("Candidate"), run.Ok("Submit", 9L));
        Assert.Equal(run.State("NotAttempted"), run.Ok("Submit", 1L));
        var tooLow = run.Error("Submit", 0L);
        Assert.Equal("TooLow", Machine.Property(tooLow, "Error").GetType().Name);
    }

    [Fact]
    public void TheVerifyRows_RunAndHold_AndAWrongRowFails()
    {
        var rows = RunRows(Source);
        Assert.Equal(11, rows.Count);
        Assert.All(rows, row => Assert.True(row.Passed, row.Block));

        // Swap the order of the Fail chain: the unguarded arrow is taken first,
        // so the rows that expect Manual fail. A passing row is a verdict.
        var reordered = Source.Replace(
            """
                  Candidate => Manual when reason == Permanent || attempts >= 3
                  Candidate => Failed
            """,
            """
                  Candidate => Failed
                  Candidate => Manual when reason == Permanent || attempts >= 3
            """,
            StringComparison.Ordinal);
        Assert.NotEqual(Source, reordered);
        Assert.Equal(
            [false, false, true, true],
            RunRows(reordered).Where(row => row.Block == "fail").Select(row => row.Passed));
    }

    [Fact]
    public void AFieldMachinesGuard_ReadsTheFieldsAndTheParameters()
    {
        var assembly = Compile("""
            module Probe.GuardedShape

            union Phase {
              Open
              Closed
              Escalated
            }

            shape Ticket {
              Status: Phase
              Count: Integer

              example Low {
                Status: Phase.Open
                Count: 1
              }

              transitions on Status {
                verify "bump" {
                  Bump(Ticket.Low, 3) is { Status: Escalated, Count: 4 }
                  Bump(Ticket.Low, 1) is { Status: Open, Count: 2 }
                }

                Bump(n: Integer) {
                  Open => Escalated when Count + n > 3
                    with { Count: Count + n }
                  Open => unchanged
                    with { Count: Count + n }
                }
                Close: Open => Closed
              }
            }
            """);
        var ticket = assembly.GetType("Probe.GuardedShape.Ticket")!;
        var phase = assembly.GetType("Probe.GuardedShape.Phase")!;
        var transitions = assembly.GetType("Probe.GuardedShape.TicketTransitions")!;
        object Open(long count) => Activator.CreateInstance(ticket, phase.GetField("Open")!.GetValue(null), count)!;
        object Bump(object t, long n) => Machine.Property(
            transitions.GetMethod("Bump", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [t, n])!, "Value");

        var escalated = Bump(Open(2), 2);
        Assert.Equal(phase.GetField("Escalated")!.GetValue(null), Machine.Property(escalated, "Status"));
        Assert.Equal(4L, Machine.Property(escalated, "Count"));

        var kept = Bump(Open(1), 1);
        Assert.Equal(phase.GetField("Open")!.GetValue(null), Machine.Property(kept, "Status"));
        Assert.Equal(2L, Machine.Property(kept, "Count"));
    }

    private sealed class Machine(Assembly assembly)
    {
        private readonly Type _status = assembly.GetType("Probe.Guarded.Deletion")!;
        private readonly Type _reason = assembly.GetType("Probe.Guarded.FailureReason")!;
        private readonly Type _transitions = assembly.GetType("Probe.Guarded.DeletionTransitions")!;

        public object State(string name) => _status.GetField(name, BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

        public object Reason(string name) => _reason.GetField(name, BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

        public object Ok(string entry, params object[] args)
        {
            var result = Call(entry, args);
            Assert.True((bool)Property(result, "IsOk"), $"{entry} did not succeed");
            return Property(result, "Value");
        }

        public object Error(string entry, params object[] args)
        {
            var result = Call(entry, args);
            Assert.False((bool)Property(result, "IsOk"), $"{entry} succeeded");
            return Property(result, "Error");
        }

        private object Call(string entry, object[] args) =>
            _transitions.GetMethod(entry, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, args)!;

        public static object Property(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value)!;
    }

    private static List<(string Block, bool Passed)> RunRows(string source)
    {
        var assembly = Compile(source, allowErrors: true);
        return EmittedManifest.EntriesIn(assembly)
            .Select(entry =>
            {
                var context = new RecordingRunContext();
                entry.Run(context);
                return (entry.Block, context.Outcome == VerifyOutcome.Pass);
            })
            .ToList();
    }

    private static Assembly Compile(string source, bool allowErrors = false)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(allowErrors || errors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["Probe.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "GuardedArrows_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "guarded arrows");
        return Assembly.Load(pe.ToArray());
    }
}
