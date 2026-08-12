using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The core invariant — if <c>compile check</c> passes, the emitted C# compiles
/// AND the predicate it carries still decides — over <c>verify</c> predicates
/// (#339, #338).
/// <para>
/// The gap this closes is which emitter the assertion runs against.
/// <see cref="CodeGenCompilationTests"/> compiles <c>CSharpEmitter.Emit</c>, which
/// does not produce the verification manifest, so a predicate that lowers to
/// uncompilable C# was invisible to it. Every cell here goes through
/// <see cref="CodeGenPipeline.EmitProject"/>, which does.
/// </para>
/// <para>
/// Each cell is run twice: once over a program the predicate HOLDS on, which
/// must report Pass, and once over the same program with the predicate's value
/// moved off, which must report Fail. Compiling alone certifies nothing about
/// lowering — a manifest that emits a bare <c>ctx.Pass()</c> for every row
/// compiles, and passes. The falsified half is what fails when the predicate
/// never reaches the emitted text.
/// </para>
/// <para>
/// The axes are the two #338 records as sampled rather than covered: the verify
/// CONTEXT a predicate sits in, and the shape of the predicate itself. They are
/// crossed, so a new context or a new predicate form meets every existing value
/// of the other axis on arrival instead of being measured alone — the failure
/// #602 rounds 10 and 11 each repeated. Clean is the default: a cell that is not
/// clean must be listed against the issue explaining it.
/// </para>
/// <para>
/// Subject KIND is crossed against predicate form too
/// (<see cref="ASubjectKind_LowersEveryPredicateForm"/>), so a defect needing
/// both — a trait-specific member path, say — cannot pass by the trait cell only
/// ever carrying an equality. A shape subject is not a value of that axis: the
/// function-context cells above already carry one, and
/// <see cref="TheTwoGrids_ShareNoFixture"/> holds the two grids apart.
/// </para>
/// <para>
/// Sub-cube NOT covered, named rather than dropped silently: subject kind is
/// crossed only within the FUNCTION context, because a trait and a
/// <c>Result</c> success type are not expressible as a transition host or a
/// projection state, so those cells have no program to write.
/// </para>
/// </summary>
public class VerifyPredicateEmitGridTests
{
    public enum PredicateForm
    {
        /// <summary>A field bound to a literal — the common cell every fixture had.</summary>
        Equality,

        /// <summary>A comparison chain, desugaring to a conjunction (§6.3.1).</summary>
        ComparisonChain,

        /// <summary>A dotted path off a subject field, which must root on the subject.</summary>
        MemberPath,

        /// <summary>
        /// A UFCS call on a subject field, as a bare boolean about the subject.
        /// The shape that shipped as an unrooted `Amount` / a UFCS call left on a
        /// primitive receiver in PR #334.
        /// </summary>
        UfcsBareBoolean,
    }

    public enum VerifyContext
    {
        Function,
        Transition,
        Projection,
    }

    public enum SubjectKind
    {
        Entity,
        Trait,

        /// <summary>
        /// A rejecting function: the row's members must root on the SUCCESS type,
        /// not on the `Result` wrapper (#338).
        /// </summary>
        ResultSuccessType,
    }

    public static TheoryData<VerifyContext, PredicateForm> ContextByForm()
    {
        var data = new TheoryData<VerifyContext, PredicateForm>();
        foreach (var context in Enum.GetValues<VerifyContext>())
            foreach (var form in Enum.GetValues<PredicateForm>())
                data.Add(context, form);
        return data;
    }

    [Theory]
    [MemberData(nameof(ContextByForm))]
    public void APredicate_LowersAndStillDecides_InEveryVerifyContext(
        VerifyContext context, PredicateForm form)
    {
        AssertPredicateDecides(FixtureFor(context), form);
    }

    public static TheoryData<SubjectKind, PredicateForm> SubjectByForm()
    {
        var data = new TheoryData<SubjectKind, PredicateForm>();
        foreach (var kind in Enum.GetValues<SubjectKind>())
            foreach (var form in Enum.GetValues<PredicateForm>())
                data.Add(kind, form);
        return data;
    }

    [Theory]
    [MemberData(nameof(SubjectByForm))]
    public void ASubjectKind_LowersEveryPredicateForm(SubjectKind kind, PredicateForm form)
    {
        // Crossed rather than sampled. Fixing one axis while varying the other
        // lets a defect that needs BOTH through — a trait-specific member path,
        // say, when the trait cell only ever carried an equality. Every kind
        // declares the same two members, so the cells differ only in what
        // declares them.
        AssertPredicateDecides(FixtureFor(kind), form);
    }

    [Fact]
    public void EveryPredicateForm_InOneRow_LowersTogether()
    {
        // The forms above are lowered one per row. A row carrying all of them at
        // once is the composition the per-form cells cannot see: the binder
        // threading a member path and a UFCS receiver in the same `is { }` block.
        var forms = Enum.GetValues<PredicateForm>();
        var separator = Environment.NewLine + "      ";

        AssertRowsDecide(
            FunctionModule(string.Join(separator, forms.Select(f => Predicate(f, holds: true)))),
            FunctionModule(string.Join(separator, forms.Select(f => Predicate(f, holds: false)))));
    }

    [Fact]
    public void TheTwoGrids_ShareNoFixture()
    {
        // The context grid's FUNCTION cell is a shape subject, so a `Shape` value
        // on the subject axis would re-run the identical program four times and
        // read as coverage. Derived from the fixtures themselves rather than
        // stated, so the duplicate cannot return unnoticed.
        var contexts = Enum.GetValues<VerifyContext>()
            .Select(c => FixtureFor(c)("Total: 5,"))
            .ToList();
        var subjects = Enum.GetValues<SubjectKind>()
            .Select(k => FixtureFor(k)("Total: 5,"))
            .ToList();

        var shared = contexts.Intersect(subjects, StringComparer.Ordinal).ToList();
        Assert.True(shared.Count == 0,
            "A subject-axis cell builds the same program as a context-axis cell, so "
            + "those cells measure nothing new:\n" + string.Join("\n---\n", shared));
    }

    private static Func<string, string> FixtureFor(VerifyContext context) => context switch
    {
        VerifyContext.Function => FunctionModule,
        VerifyContext.Transition => TransitionModule,
        VerifyContext.Projection => ProjectionModule,
        _ => throw new ArgumentOutOfRangeException(nameof(context)),
    };

    private static Func<string, string> FixtureFor(SubjectKind kind) => kind switch
    {
        SubjectKind.Entity => EntitySubjectModule,
        SubjectKind.Trait => TraitSubjectModule,
        SubjectKind.ResultSuccessType => RejectingModule,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    // Every fixture states Total = 5 and Lines = [1, 2], so one falsified value
    // moves each form off the subject without changing the program's shape.
    private static string Predicate(PredicateForm form, bool holds) => form switch
    {
        PredicateForm.Equality => holds ? "Total: 5," : "Total: 6,",
        PredicateForm.ComparisonChain =>
            holds ? "Total: > 1 && < 100," : "Total: > 6 && < 100,",
        PredicateForm.MemberPath => holds ? "Lines.length: 2," : "Lines.length: 3,",
        PredicateForm.UfcsBareBoolean =>
            holds ? "Lines.contains(1)," : "Lines.contains(99),",
        _ => throw new ArgumentOutOfRangeException(nameof(form)),
    };

    private static string FunctionModule(string predicate) => $$"""
        module Vpg.Fn

        shape Thing {
          Total: Integer
          Lines: List<Integer>

          example Ex {
            Total: 5
            Lines: [1, 2]
          }
        }

        pure Echo(t: Thing): Thing
          verify "a predicate in a function verify" {
            (Thing.Ex) is {
              {{predicate}}
            }
          }
        {
          return t;
        }
        """;

    private static string TransitionModule(string predicate) => $$"""
        module Vpg.Tr

        union Stage {
          Open
          Closed
        }

        entity Gate {
          Id: Integer
          Stage: Stage
          Total: Integer
          Lines: List<Integer>

          example Ready {
            Id: 1
            Stage: Stage.Open
            Total: 5
            Lines: [1, 2]
          }

          transitions on Stage {
            Shut() {
              Open => Closed
              Closed => Closed
            }

            verify "a predicate in a transition verify" {
              Shut(Gate.Ready) is {
                {{predicate}}
              }
            }
          }
        }
        """;

    private static string ProjectionModule(string predicate) => $$"""
        module Vpg.Pr

        union Ev {
          Bumped(By: Integer)
        }

        shape Counter {
          Total: Integer
          Lines: List<Integer>
        }

        projection Counter handles Ev {
          init {
            Total: 0,
            Lines: [],
          }

          when Bumped(evt) {
            return state with {
              Total: state.Total + evt.By,
              Lines: [1, 2],
            };
          }

          verify "a predicate in a projection verify" {
            [
              Ev.Bumped { By: 5 },
            ] is {
              {{predicate}}
            }
          }
        }
        """;

    private static string EntitySubjectModule(string predicate) => $$"""
        module Vpg.Ent

        entity Account {
          Id: Integer
          Total: Integer
          Lines: List<Integer>

          example Ex {
            Id: 1
            Total: 5
            Lines: [1, 2]
          }
        }

        pure EchoAccount(a: Account): Account
          verify "an entity subject" {
            (Account.Ex) is {
              {{predicate}}
            }
          }
        {
          return a;
        }
        """;

    private static string TraitSubjectModule(string predicate) => $$"""
        module Vpg.Tra

        trait Totalled {
          Total: Integer
          Lines: List<Integer>
        }

        shape Bill : Totalled {
          Total: Integer
          Lines: List<Integer>

          example Ex {
            Total: 5
            Lines: [1, 2]
          }
        }

        pure EchoTotalled(t: Totalled): Totalled
          verify "a trait subject" {
            (Bill.Ex) is {
              {{predicate}}
            }
          }
        {
          return t;
        }
        """;

    private static string RejectingModule(string predicate) => $$"""
        module Vpg.Rej

        error BillError {
          TooSmall(Why: String)
        }

        shape Invoice {
          Total: Integer
          Lines: List<Integer>

          example Small {
            Total: 1
            Lines: [1, 2]
          }

          example Large {
            Total: 5
            Lines: [1, 2]
          }
        }

        pure Bill(inv: Invoice): Invoice
          rejects BillError
          check inv.Total >= 5 rejects BillError.TooSmall("too small")
          verify "a rejecting function's rows root on the success type" {
            (Invoice.Large) is {
              {{predicate}}
            }
            (Invoice.Small) rejects BillError.TooSmall("too small")
          }
        {
          return inv;
        }
        """;

    private static void AssertPredicateDecides(Func<string, string> fixture, PredicateForm form) =>
        AssertRowsDecide(
            fixture(Predicate(form, holds: true)),
            fixture(Predicate(form, holds: false)));

    /// <summary>
    /// The cell's two halves. <paramref name="holding"/> must report Pass on
    /// every row, which is the emit-and-compile claim plus the claim that the
    /// lowered predicate agrees with the program. <paramref name="falsified"/>
    /// differs only in the value the predicate names, so a row must go red — and
    /// none does when the predicate was never lowered.
    /// </summary>
    private static void AssertRowsDecide(string holding, string falsified)
    {
        var passing = RunVerifyRows(holding);
        var wrong = passing.Where(r => r.Outcome != VerifyOutcome.Pass).ToList();
        Assert.True(wrong.Count == 0,
            "A verify row over a program its predicate holds on did not pass:\n"
            + string.Join(Environment.NewLine, wrong.Select(r => $"  {r.Name}: {r.Context}")));

        var falsifiedRows = RunVerifyRows(falsified);
        Assert.Contains(falsifiedRows, r => r.Outcome == VerifyOutcome.Fail);
    }

    private sealed record RowResult(string Name, VerifyOutcome Outcome, RecordingRunContext Context);

    // Analysis-clean is the premise, not a side assertion: the claim under test
    // is about a program `compile check` ACCEPTS, so a fixture that fails
    // analysis would make the Roslyn result meaningless.
    private static List<RowResult> RunVerifyRows(string source)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);

        var analysisErrors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors, so the emit claim is vacuous:\n"
            + string.Join(Environment.NewLine,
                analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        // Emit the ANALYSED modules, which is what `EmitProject` documents as its
        // input. Identity derivation (ADR-0014, phase -1) rewrites a module's
        // Name in folder mode, so emitting the pre-analysis AST would let this
        // gate drift from the real pipeline. These fixtures all declare their
        // module name, making it a pass-through today — the point is that the
        // gate must not depend on that staying true.
        var emitted = CodeGenPipeline
            .EmitProject(analysis.Modules, ["Probe.trulic"], config: null)
            .ToList();

        var compilation = CSharpCompilation.Create(
            "VerifyPredicateGrid_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        var roslynErrors = result.Diagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(roslynErrors.Count == 0,
            "compile check passed and the emitted project does not compile:\n"
            + string.Join(Environment.NewLine,
                roslynErrors.Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}")));

        var entries = EmittedManifest.EntriesIn(Assembly.Load(peStream.ToArray()));
        Assert.True(entries.Count > 0,
            "The emitted manifest carries no verify row, so no predicate was lowered.");

        return entries.Select(entry =>
        {
            var ctx = new RecordingRunContext();
            entry.Run(ctx);
            return new RowResult(entry.Name, ctx.Outcome, ctx);
        }).ToList();
    }
}
