using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The silence corpus for #600's bare-name refusal in a LOWERED non-executable
/// root: a <c>verify</c> row, an <c>example</c> value and a <c>@Tag(…)</c>
/// argument now take the whole undefined-reference walk, not only its
/// qualified-head half.
/// <para>
/// TRULIC2002 is a non-overridable band-2 error, so a false positive leaves the
/// author no way out. The in-tree corpus is no evidence here: it holds code
/// written while these positions were unchecked. These modules are the
/// evidence, one per form a row, an example or a tag argument may legally
/// reference. Predicate fields follow
/// <see cref="Trulic.Compiler.Analysis.Binding.SubjectMemberBindings.FieldNames"/>;
/// enclosing function parameters do not bind in a row.
/// </para>
/// <para>
/// Analysis-clean alone would not do: a name admitted for the wrong reason
/// still fails the host compiler, which is the defect #600 reports. The same
/// modules are compiled through Roslyn, manifest included.
/// </para>
/// <para>
/// TWO forms are deliberately absent, because this corpus asserts an
/// emit-compile and neither emits today. A BARE variant value in a row or an
/// example value (<c>(Green) == Green</c>) is analysis-clean and CS0103 — and it
/// is CS0103 in a function BODY too, so it is not a lowered-position defect and
/// not this rule's; it is recorded in the plan's deferral list. A subject
/// <c>it(…)</c> in a row is #651, whose probe is
/// <c>probes/602-it-subject-in-verify-row</c>. A <c>table</c> in a row is absent
/// for a different reason: a <c>table</c> takes input VARIABLES, and a row has
/// no scope to name one from.
/// </para>
/// </summary>
public class LoweredRootReferenceSilenceTests
{
    /// <summary>A sibling function, in a row's input and in its expectation.
    /// <c>SiblingCallQualifier</c> lowers the call into the emitted functions
    /// class, so the name is legal in the row.</summary>
    private const string SiblingCall = """
        module Lowered.SiblingCall

        /// Doubles a number.
        pure Twice(n: Integer): Integer
          verify "twice" {
            (2) == 4
          }
        {
          return n * 2;
        }

        /// Adds one to a number.
        pure Bump(n: Integer): Integer
          verify "a sibling call in an input and in an expectation" {
            (Twice(2)) == Twice(2) + 1
          }
        {
          return n + 1;
        }
        """;

    private const string CallLib = """
        module Lowered.Lib

        /// Trebles a number.
        pure Treble(n: Integer): Integer
          verify "treble" {
            (2) == 6
          }
        {
          return n * 3;
        }
        """;

    /// <summary>An imported function in a row. The symbol table resolves it for
    /// every position, and the manifest carries a <c>using</c> for the declaring
    /// module.</summary>
    private const string ImportedCall = """
        module Lowered.ImportedCall

        import Lowered.Lib

        /// Passes a number through.
        pure Echo(n: Integer): Integer
          verify "an imported call in a row input" {
            (Treble(1)) == 3
          }
        {
          return n;
        }
        """;

    /// <summary>The interior binders of a row: a lambda parameter and a
    /// match-arm payload binding. Each is bound INSIDE the row, so the walk must
    /// thread it rather than read the root scope alone. A decision-table row
    /// binding is absent because a <c>table</c> takes input VARIABLES, and a row
    /// has no scope to name one from.</summary>
    private const string InteriorBinders = """
        module Lowered.InteriorBinders

        /// A box that may hold a number.
        union Box {
          Held(N: Integer)
          Nil
        }

        /// Counts the positive entries of a list.
        pure Positives(xs: List<Integer>): Integer
          verify "a lambda parameter in a row input" {
            ([1, -2, 3].filter(x => x > 0)) == [1, 3]
          }
        {
          return xs.filter(x => x > 0).length;
        }

        /// Reads the number a box holds.
        pure Read(b: Box): Integer
          verify "an arm payload binding in a row expectation" {
            (Box.Held(4)) == match Box.Held(4) {
              Box.Held(n) => n
              Box.Nil => 0
            }
          }
        {
          return match b {
            Box.Held(n) => n
            Box.Nil => 0
          };
        }

        """;

    /// <summary>Bare subject members in an <c>is { … }</c> expectation.
    /// <c>ManifestEmitter.RootSubjectMembers</c> roots each one at the subject
    /// variable, so a bare <c>Total</c> names a field of the result.</summary>
    private const string SubjectMembers = """
        module Lowered.SubjectMembers

        /// An order with a total.
        shape Order {
          Total: Integer
          Items: List<Integer>

          example Small {
            Total: 3
            Items: [1, 2]
          }
        }

        /// Passes an order through.
        pure Pass(o: Order): Order
          verify "bare subject members in a predicate" {
            (Order.Small) is {
              Items.length: 2,
              Total: > 1,
              Items.contains(1),
            }
          }
        {
          return o;
        }
        """;

    /// <summary>A transitions block's row: the head names a transition ENTRY
    /// rather than a function, and the receiver is an example reference.</summary>
    private const string TransitionRow = """
        module Lowered.TransitionRow

        /// The state of a document.
        union St {
          Draft
          Cancelled(Reason: String)
        }

        /// A document with a state.
        shape Doc {
          Status: St

          example Open {
            Status: St.Draft
          }

          transitions on Status {
            Cancel(reason: String) {
              Draft => Cancelled(reason)
            }

            Reopen() {
              Cancelled => Draft
            }

            verify "the entry head and an example reference" {
              Cancel(Doc.Open, "late") is { Status: St.Cancelled("late") }
            }
          }
        }
        """;

    /// <summary>An <c>example</c> value carrying a <c>match</c> over a variant,
    /// and a field tag with an argument. Both are lowered — the value into a
    /// static initializer, the tag into a C# attribute argument — and neither has
    /// a scope of its own. A tag argument's only legal value is a literal
    /// (TRULIC2063 restricts a tag field to a host attribute type), so the form
    /// this corpus can show there is the literal.</summary>
    private const string ExampleAndTagValues = """
        module Lowered.ExampleAndTagValues

        /// How bright a lamp is.
        union Light {
          Red
          Green
        }

        tag Owner {
          Team: String
        }

        /// A lamp with a colour and a level.
        shape Lamp {
          @Owner(Team: "Lighting")
          Colour: Light

          Level: Integer

          example Lit {
            Colour: Light.Green
            Level: match Light.Green {
              Light.Red => 0
              Light.Green => 1
            }
          }
        }
        """;

    /// <summary>A contextual capability, supplied by name in a row
    /// (<c>moment: "…"</c>). The path is a capability label rather than a value,
    /// and <c>ManifestEmitter.CapabilityArgumentName</c> turns it into the
    /// emitted argument name, so only the VALUE is a reference.</summary>
    private const string CapabilityArgument = """
        module Lowered.CapabilityArgument

        /// Answers whether a number is positive.
        contextual Fresh(n: Integer): Boolean
          using [Moment]
          verify "a capability supplied by name in a row" {
            (1, moment: "2026-01-01T00:00:00Z") == true
            (0, moment: "2026-01-01T00:00:00Z") == false
          }
        {
          return n > 0;
        }
        """;

    /// <summary>A PROJECTION verify row: its input is a list of events and its
    /// expectation names fields of the folded state. A third specification
    /// owner, and the same walk.</summary>
    private const string ProjectionRow = """
        module Lowered.ProjectionRow

        /// An event.
        union Ev {
          Tick
        }

        /// A tick counter.
        shape Counter {
          Count: Integer
        }

        projection Counter handles Ev {
          init {
            Count: 0,
          }

          when Tick(e) {
            return state with { Count: state.Count + 1 };
          }

          verify "an event list and a folded field" {
            [Ev.Tick, Ev.Tick] is { Count: 2 }
          }
        }
        """;

    /// <summary>An ENTITY transition row. A shape and an entity are two
    /// declaration kinds and one row shape, so both reach the walk.</summary>
    private const string EntityTransitionRow = """
        module Lowered.EntityTransitionRow

        /// The state of a door.
        union DoorState {
          Open
          Shut
        }

        /// A door with a state.
        entity Door {
          Id: Uuid
          Status: DoorState

          example Start {
            Id: "11111111-1111-1111-1111-111111111111"
            Status: DoorState.Open
          }

          transitions on Status {
            Close() {
              Open => Shut
            }

            Reopen() {
              Shut => Open
            }

            verify "the entry head and an example reference" {
              Close(Door.Start) is { Status: DoorState.Shut }
            }
          }
        }
        """;

    /// <summary>A claim row: its names come from the <c>forall</c> bindings and,
    /// for a proof, the enclosing parameters. No emitter lowers a claim, so the
    /// bare-name walk must stay off it — the scope here is the solver's, not the
    /// host compiler's.</summary>
    private const string ClaimRows = """
        module Lowered.ClaimRows

        /// Adds two numbers.
        pure Add(a: Integer, b: Integer): Integer
          verify "concrete case" {
            (1, 2) == 3
          }
          verify "addition commutes" forall (x: Integer, y: Integer)
            where x >= 0 && x <= 100 && y >= 0 && y <= 100 {
            (x, y) == Add(y, x)
          }
        {
          return a + b;
        }
        """;

    private static IReadOnlyList<ModuleDecl> Corpus() =>
    [
        TrulicParser.Parse(SiblingCall),
        TrulicParser.Parse(CallLib),
        TrulicParser.Parse(ImportedCall),
        TrulicParser.Parse(InteriorBinders),
        TrulicParser.Parse(SubjectMembers),
        TrulicParser.Parse(TransitionRow),
        TrulicParser.Parse(ExampleAndTagValues),
        TrulicParser.Parse(CapabilityArgument),
        TrulicParser.Parse(ProjectionRow),
        TrulicParser.Parse(EntityTransitionRow),
        TrulicParser.Parse(ClaimRows),
        TrulicParser.Parse("""
            module Lowered.FieldScope
            type Label: String
            type Marked: Label
            type Day: Date
            type MarkedDay: Day
            shape Holder {
              V: Marked
            }
            shape Calendar {
              Value: MarkedDay
            }
            shape Box<T> {
              Value: T
            }
            pure Make(V: String): Holder
              verify "the predicate reads the subject field" {
                ("a") is { V.contains("a") }
              }
            { return Holder { V: Marked(V) }; }
            pure MakeDay(): Calendar
              verify "the field path reads through the alias" {
                () is { Value.Year: 2026 }
              }
            { return Calendar { Value: Date("2026-01-01") }; }
            pure MakeBox(): Box<Marked>
              verify "the generic field keeps its closed alias type" {
                () is { Value.contains("a") }
              }
            { return Box<Marked> { Value: Marked("a") }; }
            pure MakeDayBox(): Box<MarkedDay>
              verify "the generic field path keeps its closed alias type" {
                () is { Value.Year: 2026 }
              }
            { return Box<MarkedDay> { Value: Date("2026-01-01") }; }
            """),
    ];

    [Fact]
    public void LegalNamesInLoweredRoots_ProduceNoDiagnostics()
    {
        var diagnostics = SemanticAnalyzer.Analyze(Corpus()).Diagnostics
            .Where(d => d.Code != DiagnosticCodes.FileNotFormatted)
            .ToList();

        Assert.True(diagnostics.Count == 0,
            "The lowered-root silence corpus must analyse clean, at every severity:\n"
            + string.Join(Environment.NewLine, diagnostics.Select(
                d => $"  {d.Code} ({d.Location.Line},{d.Location.Column}) {d.Severity}: {d.Message}")));
    }

    [Fact]
    public void LegalNamesInLoweredRoots_EmitCompilableCSharp()
    {
        var modules = Corpus();
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze(modules).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);

        var emitted = new List<(string HintName, string SourceText)>();
        foreach (var module in modules)
        {
            emitted.AddRange(CSharpEmitter.Emit(module, modules));
            emitted.AddRange(ManifestEmitter.Emit(module, modules));
        }
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "LoweredRootSilence_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            RoslynReferences.NrtStrictOptions);

        RoslynCompilationAssert.NoErrors(
            compilation, emitted,
            "A legal name in a lowered root emitted C# the host compiler rejected");
    }

    [Fact]
    public void AliasTypedPredicateFields_ExecuteInWholeAndColonBoundForms()
    {
        var module = Assert.Single(Corpus(), candidate => candidate.Name == "Lowered.FieldScope");
        var emitted = CSharpEmitter.Emit(module, [module])
            .Concat(ManifestEmitter.Emit(module, [module]))
            .ToList();
        var compilation = CSharpCompilation.Create(
            "LoweredFieldScope_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, stream, emitted, "alias-typed predicate fields");
        var loadContext = new System.Runtime.Loader.AssemblyLoadContext("LoweredFieldScope", isCollectible: true);
        try
        {
            stream.Position = 0;
            var assembly = loadContext.LoadFromStream(stream);
            var entries = Assert.IsAssignableFrom<IReadOnlyList<VerifyEntry>>(
                assembly.GetType("Lowered.FieldScope.Verification.__TrulicVerificationManifest")!
                    .GetField("VerifyEntries")!.GetValue(null));
            Assert.Equal(4, entries.Count);
            foreach (var entry in entries)
            {
                var run = new RecordingRunContext();
                entry.Run(run);
                Assert.Equal(VerifyOutcome.Pass, run.Outcome);
            }
        }
        finally
        {
            loadContext.Unload();
        }
    }

    /// <summary>
    /// The turnstile: #600 comment 1's repro is refused in Trulic vocabulary
    /// instead of reaching Roslyn as a raw CS0103. Run through the same pipeline
    /// as the silence corpus, so the two cannot drift.
    /// </summary>
    [Fact]
    public void UndefinedCallInAVerifyInput_IsRefusedBeforeEmit()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Lowered.Undefined

            /// Returns the number of entries in a list.
            pure Count(xs: List<Integer>): Integer
              verify "a lambda-taking intrinsic in a verify input" {
                (filter([1, -2, 3], x => x > 0)) == 2
              }
            {
              return xs.length;
            }
            """)]).Diagnostics;

        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("'filter'", error.Message);
    }

    /// <summary>
    /// The example-value half of the turnstile: a bare name nothing binds is
    /// refused there too, and the location points at the example value rather
    /// than at the shape.
    /// </summary>
    [Fact]
    public void UndefinedNameInAnExampleValue_IsRefusedBeforeEmit()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Lowered.UndefinedExample

            /// A holder of a number.
            shape Holder {
              Size: Integer

              example Ex {
                Size: zzzUndefinedExampleValue
              }
            }
            """)]).Diagnostics;

        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("'zzzUndefinedExampleValue'", error.Message);
    }
}
