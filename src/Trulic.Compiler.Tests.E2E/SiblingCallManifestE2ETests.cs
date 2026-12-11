using System.Reflection;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Round-trip proof for #663: a verify row that calls a SIBLING function of
/// the same module in its input or expected expression must compile in the
/// emitted manifest and execute. The manifest lowers rows into a static class
/// of its own, so a bare sibling call (<c>Bump(4)</c>) named nothing there —
/// the row analysed clean and then failed the host compile (TRULIC0001 at
/// verify time). The fix qualifies the call into the emitted functions class,
/// guarded the #593 way: only when the head positively names a module-level
/// function and no binding in scope at that position shares the name.
/// <para>
/// Every fixture here is executed, not merely compiled: each row must report
/// the outcome its values demand, so a mis-qualification that silently
/// re-bound a reference (#616's failure mode) would flip a result, not just
/// build.
/// </para>
/// </summary>
public class SiblingCallManifestE2ETests
{
    [Fact]
    public void Row_CallingASiblingOnTheExpectedSide_CompilesRunsAndPasses()
    {
        // The #663 repro shape: Twice(3) = Bump(Bump(3)) = 5, and the expected
        // side computes Bump(4) = 5 through the same sibling.
        var entries = CompileManifest("""
            module Probe.SiblingExpected

            pure Bump(n: Integer): Integer
              verify "bumped" {
                (3) == 4
              }
            {
              return n + 1;
            }

            pure Twice(n: Integer): Integer
              verify "twice" {
                (3) == Bump(4)
              }
            {
              return Bump(Bump(n));
            }
            """);

        Assert.Equal(2, entries.Count);
        AssertAllPass(entries);
    }

    [Fact]
    public void Row_CallingASiblingInTheInput_CompilesRunsAndPasses()
    {
        // Input side: Bump(2) = 3 feeds Twice, so Twice(Bump(2)) = 5.
        var entries = CompileManifest("""
            module Probe.SiblingInput

            pure Bump(n: Integer): Integer
              verify "bumped" {
                (3) == 4
              }
            {
              return n + 1;
            }

            pure Twice(n: Integer): Integer
              verify "twice" {
                (Bump(2)) == 5
              }
            {
              return Bump(Bump(n));
            }
            """);

        Assert.Equal(2, entries.Count);
        AssertAllPass(entries);
    }

    [Fact]
    public void SiblingCall_NestedInArithmeticAndConstructFields_QualifiesEverywhere()
    {
        // The call sits under a BinaryExpr on the expected side and under a
        // construct field on the input side — the manifest must qualify nested
        // positions, not only a top-level call.
        var entries = CompileManifest("""
            module Probe.SiblingNested

            shape Box {
              Level: Integer
            }

            pure Bump(n: Integer): Integer
              verify "bumped" {
                (3) == 4
              }
            {
              return n + 1;
            }

            pure Level(b: Box): Integer
              verify "levels" {
                (Box { Level: Bump(1) }) == Bump(0) + 1
              }
            {
              return b.Level;
            }
            """);

        Assert.Equal(2, entries.Count);
        AssertAllPass(entries);
    }

    [Fact]
    public void SiblingCall_InATransitionVerifyRowArgument_CompilesRunsAndPasses()
    {
        // Transition rows lower through a different emit path
        // (EmitTransitionRunBody); the argument positions get the same rewrite.
        var entries = CompileManifest("""
            module Probe.SiblingTransition

            union Gate {
              Closed
              Open
            }

            pure Wide(n: Integer): Integer
              verify "widens" {
                (1) == 2
              }
            {
              return n + 1;
            }

            shape Door {
              State: Gate
              Width: Integer

              example Shut {
                State: Gate.Closed
                Width: 0
              }

              transitions on State {
                OpenUp(width: Integer) {
                  Closed => Open
                    with { Width: width }
                }

                verify "opens" {
                  OpenUp(Door.Shut, Wide(2)) is { State: Gate.Open, Width: 3 }
                }
              }
            }
            """);

        Assert.Equal(2, entries.Count);
        AssertAllPass(entries);
    }

    [Fact]
    public void SiblingCall_InAPatternExpectationFieldValue_CompilesRunsAndPasses()
    {
        // `is { Field: Sibling(...) }` — the pattern-item FIELD value goes
        // through expectation coercion, not the predicate rewrite that already
        // qualified bare calls, so it needs the same treatment.
        var entries = CompileManifest("""
            module Probe.SiblingPatternField

            shape Box {
              Level: Integer
            }

            pure Bump(n: Integer): Integer
              verify "bumped" {
                (3) == 4
              }
            {
              return n + 1;
            }

            pure Wrap(n: Integer): Box
              verify "wraps" {
                (4) is { Level: Bump(3) }
              }
            {
              return Box { Level: n };
            }
            """);

        Assert.Equal(2, entries.Count);
        AssertAllPass(entries);
    }

    [Fact]
    public void SiblingCall_InARejectsPayload_CompilesRunsAndPasses()
    {
        // `rejects Err.Bad(Sibling(...))` — a rejects payload is a value
        // position, so it needs the qualifier the other value positions get.
        // The row's HEAD is a variant name and must NOT take it.
        var entries = CompileManifest("""
            module Probe.SiblingRejectsPayload

            error RouteError {
              Bad(Code: Integer)
            }

            pure Bump(n: Integer): Integer
              verify "bumped" {
                (3) == 4
              }
            {
              return n + 1;
            }

            pure Route(n: Integer): Integer
              rejects RouteError
              check n >= 0 rejects RouteError.Bad(n)
              verify "route" {
                (0) == 0
                (-1) rejects RouteError.Bad(Bump(-2))
              }
            {
              return Bump(n) - 1;
            }
            """);

        Assert.Equal(3, entries.Count);
        AssertAllPass(entries);
    }

    [Fact]
    public void SiblingCall_NestedInARejectsPayloadSharingAVariantName_CompilesAndRuns()
    {
        // The variant-name decline is for the rejection HEAD. Inside the
        // payload the member meaning is spent, so a nested call whose name a
        // variant also carries takes the qualifier — the row then reports a
        // verdict instead of costing the module its build.
        var entries = CompileManifest("""
            module Probe.SiblingRejectsCollision

            error Err {
              Bump(X: Integer)
            }

            pure Bump(n: Integer): Integer
              verify "bump" {
                (1) == 2
              }
            {
              return n + 1;
            }

            pure F(n: Integer): Integer
              rejects Err
              verify "rows" {
                (1) == 1
                (11) rejects Bump(Bump(7))
              }
            {
              if (n > 10) {
                reject Err.Bump { X: 8 };
              }
              return n;
            }
            """);

        Assert.Equal(3, entries.Count);
        AssertAllPass(entries);
    }

    // -----------------------------------------------------------------------
    // Silence corpus: a binding spelled like a sibling must decline the
    // rewrite — the reference belongs to the binding, and qualifying it would
    // silently re-bind it (#616's failure mode). A value name starts
    // lowercase (#1241, D16), so the binding is the sibling's spelling less
    // its case, read beside a call of the sibling. Each fixture runs and its
    // rows report the outcome the BINDING's value demands.
    // -----------------------------------------------------------------------

    [Fact]
    public void MatchArmBinding_NamedLikeASibling_IsNotReboundByTheRewrite()
    {
        // The arm binding `bump` is the payload (7) and `Bump` is the
        // sibling, so the arm reads 8: the manifest qualifies the call and
        // leaves the binding, where a rebound binding would not produce 8.
        var entries = CompileManifest("""
            module Probe.SiblingArmShadow

            union Cell {
              Holds(Value: Integer)
              Empty
            }

            pure Bump(n: Integer): Integer
              verify "bumped" {
                (3) == 4
              }
            {
              return n + 1;
            }

            pure Same(n: Integer): Integer
              verify "same" {
                (match Cell.Holds(7) {
                  Holds(bump) => Bump(bump)
                  _ => 0
                }) == 8
              }
            {
              return n;
            }
            """);

        Assert.Equal(2, entries.Count);
        AssertAllPass(entries);
    }

    // -----------------------------------------------------------------------

    private static void AssertAllPass(IReadOnlyList<VerifyEntry> entries)
    {
        var failures = new List<string>();
        foreach (var entry in entries)
        {
            var ctx = new RecordingRunContext();
            entry.Run(ctx);
            if (ctx.Outcome != Outcome.Pass)
                failures.Add($"{entry.Name}: {ctx.Outcome} (actual={ctx.Actual}, expected={ctx.Expected}, message={ctx.Message})");
        }
        Assert.True(failures.Count == 0,
            "Verify rows did not all pass:\n" + string.Join("\n", failures));
    }

    private static IReadOnlyList<VerifyEntry> CompileManifest(string source)
    {
        var module = TrulicParser.Parse(source);

        var analysisErrors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module)
            .Concat(ManifestEmitter.Emit(module))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "SiblingCall_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted,
            "Sibling-call verify row emitted C# that does not compile");
        peStream.Seek(0, SeekOrigin.Begin);
        var assembly = Assembly.Load(peStream.ToArray());

        var manifestType = assembly.GetTypes()
            .Single(t => t.Name == "__TrulicVerificationManifest");
        var field = manifestType.GetField("VerifyEntries", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(field);
        return (IReadOnlyList<VerifyEntry>)field!.GetValue(null)!;
    }

    private enum Outcome { None, Pass, Fail, Unverified, Refused }

    private sealed class RecordingRunContext : IVerificationRunContext
    {
        public Outcome Outcome { get; private set; } = Outcome.None;
        public string? Actual { get; private set; }
        public string? Expected { get; private set; }
        public string? Message { get; private set; }

        public DateTimeOffset Now => DateTimeOffset.UnixEpoch;
        public Guid CauseId => Guid.Empty;
        public Trulic.Runtime.Collation Collation => Trulic.Runtime.Collation.Ordinal;
        public ulong Seed => 0;
        public CancellationToken CancellationToken => default;
        public bool CapturesBindings => false;

        public void Pass() => Outcome = Outcome.Pass;

        public void Fail(string actual, string expected, string? message = null)
        {
            Outcome = Outcome.Fail;
            Actual = actual;
            Expected = expected;
            Message = message;
        }

        public void Unverified(string reason) { Outcome = Outcome.Unverified; Message = reason; }
        public void Refused(string reason) { Outcome = Outcome.Refused; Message = reason; }
        public void RecordBranch(int branchId, int outcomeId) { }
        public void RecordBinding(int bindingId, string name, string renderedValue, bool pii) { }
        public int EnterCall(string function, int checks, object?[] arguments, string[] capabilityNames, object?[] capabilities) => -1;
        public void ExitCall(int call, int stage, int line, CallExit exit, object? value) { }
    }
}
