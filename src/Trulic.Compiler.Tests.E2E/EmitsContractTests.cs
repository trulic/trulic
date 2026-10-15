using System.Collections;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// #378: the <c>emits</c> contract, pinned by round-trip execution — emit → compile
/// → run → inspect the resulting <c>DomainOutcome.Intents</c> list, never by
/// substring or non-emptiness. Three guarantees:
/// <list type="number">
/// <item>Ordering: intents appear in program-execution order (source order through
/// statements and the taken branch of a <c>match</c>/<c>if</c>).</item>
/// <item>No implicit dedup: every <c>emit</c> appends; two identical emits yield two
/// intents.</item>
/// <item>Reject ⇒ no events: a rejected operation returns <c>Result.Error</c> with no
/// intents. A failing <c>check</c> precondition returns before the body runs (no
/// <c>emit</c> executes); a body <c>reject</c> discards intents emitted before it.</item>
/// </list>
/// </summary>
public class EmitsContractTests
{
    // One fixture exercising all three guarantees. `Ev` carries a single Integer
    // field so each intent is identifiable by (variant name, N) after reflection;
    // `Choice` is a no-payload union used as a match subject.
    private const string ContractSource = """
        module Test.EmitContract

        union Ev {
          A(N: Integer)
          B(N: Integer)
          C(N: Integer)
        }

        union Choice {
          Left
          Right
        }

        error Halt {
          Stop
        }

        // Guarantee 1 (if): order threads sequential statements and the taken
        // `if` branch. Emitted in source order C, A, B — deliberately NOT sorted
        // by variant name or payload, so an emitter that sorted intents would
        // still fail. Expected [C(3), A(1), B(2)] when flag is true.
        pure OrderedIf(flag: Boolean): Integer
          verify "emits in program order through the taken if branch" {
            (true) == 0
          }
        {
          emit Ev.C { N: 3 };
          if (flag) {
            emit Ev.A { N: 1 };
          } else {
            emit Ev.A { N: 99 };
          }
          emit Ev.B { N: 2 };
          return 0;
        }

        // Guarantee 1 (match): order threads sequential statements and the taken
        // `match` arm. Same non-canonical C, A, B source order — [C(3), A(1), B(2)]
        // when pick is Left.
        pure OrderedMatch(pick: Choice): Integer
          verify "emits in program order through the taken match arm" {
            (Choice.Left) == 0
          }
        {
          emit Ev.C { N: 3 };
          match pick {
            Left => { emit Ev.A { N: 1 }; }
            _ => { emit Ev.A { N: 99 }; }
          };
          emit Ev.B { N: 2 };
          return 0;
        }

        // Guarantee 2: no implicit dedup — two identical emits appear verbatim as
        // two intents, [A(id), A(id)].
        pure Twice(id: Integer): Integer
          verify "identical emits are preserved, not collapsed" {
            (7) == 0
          }
        {
          emit Ev.A { N: id };
          emit Ev.A { N: id };
          return 0;
        }

        // Guarantee 3: a body-level `reject` reached after an `emit` discards the
        // prior events; the success path keeps them.
        pure RejectAfterEmit(shouldFail: Boolean): Integer
          rejects Halt
          verify "success keeps the emitted event" {
            (false) == 0 emits [ Ev.A { N: 1 } ]
          }
          verify "rejection discards the emitted event" {
            (true) rejects Halt.Stop
          }
        {
          emit Ev.A { N: 1 };
          if (shouldFail) {
            reject Halt.Stop;
          }
          return 0;
        }

        // Guarantee 3 (precondition): a failing `check` returns the error before
        // the body runs, so the `emit` never executes — the outcome carries no
        // intents (nothing to discard). A passing check runs the body and emits.
        pure CheckThenEmit(ok: Boolean): Integer
          rejects Halt
          check ok rejects Halt.Stop
          verify "passing check runs the body and emits" {
            (true) == 0 emits [ Ev.A { N: 1 } ]
          }
          verify "failing check rejects before the body emits" {
            (false) rejects Halt.Stop
          }
        {
          emit Ev.A { N: 1 };
          return 0;
        }
        """;

    [Fact]
    public void EmissionOrder_ThroughSequentialStatementsAndTakenIfBranch_IsExactSequence()
    {
        var (isError, intents) = Invoke("OrderedIf", true);

        Assert.False(isError);
        // Exact program-execution order: the leading C, the taken then-branch A,
        // then the trailing B — the untaken else-branch A(99) is absent. The
        // sequence is not sorted by name or payload, so a sorting emitter fails.
        Assert.Equal([("C", 3L), ("A", 1L), ("B", 2L)], intents);
    }

    [Fact]
    public void EmissionOrder_ThroughSequentialStatementsAndTakenMatchArm_IsExactSequence()
    {
        var (isError, intents) = Invoke("OrderedMatch", ChoiceVariant("Left"));

        Assert.False(isError);
        Assert.Equal([("C", 3L), ("A", 1L), ("B", 2L)], intents);
    }

    [Fact]
    public void IdenticalEmits_AreNotDeduplicated()
    {
        var (isError, intents) = Invoke("Twice", 7L);

        Assert.False(isError);
        // Exactly two intents, both the same content, in order — no collapse.
        Assert.Equal([("A", 7L), ("A", 7L)], intents);
    }

    [Fact]
    public void SuccessfulOperation_KeepsEventsEmittedBeforeReturn()
    {
        var (isError, intents) = Invoke("RejectAfterEmit", false);

        Assert.False(isError);
        Assert.Equal([("A", 1L)], intents);
    }

    [Fact]
    public void RejectedOperation_DiscardsEventsEmittedBeforeTheReject()
    {
        var (isError, intents) = Invoke("RejectAfterEmit", true);

        // Reject ⇒ Result.Error, and the intent list carried to the host is empty:
        // the A(1) emitted before the reject never reaches the outcome.
        Assert.True(isError);
        Assert.Empty(intents);
    }

    [Fact]
    public void PassingCheckPrecondition_RunsTheBodyAndEmits()
    {
        var (isError, intents) = Invoke("CheckThenEmit", true);

        Assert.False(isError);
        Assert.Equal([("A", 1L)], intents);
    }

    [Fact]
    public void FailingCheckPrecondition_ReturnsErrorBeforeTheBodyEmits()
    {
        var (isError, intents) = Invoke("CheckThenEmit", false);

        // A failing `check` returns the error before the body runs; the body's
        // `emit` never executes, so the outcome carries no intents.
        Assert.True(isError);
        Assert.Empty(intents);
    }

    // -------------------------------------------------------------------------

    private static readonly Assembly SharedAssembly = LoadAssembly(ContractSource);

    private static (bool IsError, List<(string Variant, long N)> Intents) Invoke(
        string method, object arg)
    {
        var functions = SharedAssembly.GetType("Test.EmitContract.EmitContractFunctions");
        Assert.NotNull(functions);
        var m = functions!.GetMethod(method, BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(m);
        return Unwrap(m!.Invoke(null, [arg]));
    }

    private static object ChoiceVariant(string name)
    {
        var choice = SharedAssembly.GetType("Test.EmitContract.Choice");
        Assert.NotNull(choice);
        return choice!.GetField(name, BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
    }

    // Peels the outcome wrapper: a rejecting function returns
    // Result<DomainOutcome<T>, E> (discriminated by the IsOk property); a
    // non-rejecting emitter returns DomainOutcome<T> directly. Returns the error
    // flag and the ordered (variant name, N) projection of the intent bag.
    private static (bool, List<(string, long)>) Unwrap(object? result)
    {
        Assert.NotNull(result);
        var type = result!.GetType();

        object outcome;
        var isOk = type.GetProperty("IsOk");
        if (isOk is not null)
        {
            if (!(bool)isOk.GetValue(result)!)
                return (true, []);
            outcome = type.GetProperty("Value")!.GetValue(result)!;
        }
        else
        {
            outcome = result;
        }

        var intents = (IEnumerable)outcome.GetType().GetProperty("Intents")!.GetValue(outcome)!;
        var projected = new List<(string, long)>();
        foreach (var intent in intents)
        {
            var name = intent.GetType().Name;
            var n = (long)intent.GetType().GetProperty("N")!.GetValue(intent)!;
            projected.Add((name, n));
        }
        return (false, projected);
    }

    private static Assembly LoadAssembly(string source)
    {
        var module = TrulicParser.Parse(source);
        var analysisErrors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "EmitContract_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = CompilationCache.Emit(compilation, peStream);
        Assert.True(emitResult.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        return Assembly.Load(peStream.ToArray());
    }
}
