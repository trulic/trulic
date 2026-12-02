using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The core invariant — if analysis passes, the emitted C# compiles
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
/// Each cell runs over a program the predicate HOLDS on, which must report
/// Pass, and then once for each way to move the predicate off the subject,
/// which must report Fail. Compiling alone certifies nothing about lowering — a
/// manifest that emits a bare <c>ctx.Pass()</c> for every row compiles, and
/// passes. The falsified halves are what fail when the predicate never reaches
/// the emitted text.
/// </para>
/// <para>
/// The falsification set is DERIVED from the predicate's own conjunct spine:
/// one for each leaf of its <c>&amp;&amp;</c> / <c>||</c> chain, checked by
/// <see cref="EveryConjunctOfAPredicate_HasAFalsificationOfItsOwn"/>. A count
/// written beside the values is the same hand-listed shape one step out — while
/// the comparison chain moved its lower bound alone, dropping the upper bound of
/// every <c>&amp;&amp;</c> in every verify predicate left the whole suite green,
/// and a three-term chain against two falsifications did it again.
/// </para>
/// <para>
/// Disjunction is NOT an axis value here, and the grid does not cover it. A
/// blanket right-drop over <c>||</c> is caught, but by
/// <c>PatternTemplatesTests</c>, not by this grid. Adding falsifications cannot
/// fix that: this framework varies only the failing half, and pinning <c>b</c>
/// in <c>a || b</c> needs a HOLDING program where <c>a</c> is false. The
/// practical risk is low because <c>||</c> lowers through the same
/// <c>EmitBinary</c> as <c>&amp;&amp;</c>.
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
/// <see cref="EveryCell_DeclaresADifferentProgram"/> holds the two grids apart.
/// </para>
/// <para>
/// Sub-cube NOT covered, named rather than dropped silently: subject kind is
/// crossed only within the FUNCTION context, because a trait and a
/// <c>Result</c> success type are not expressible as a transition host or a
/// read model's record, so those cells have no program to write.
/// </para>
/// <para>
/// Alias rows accept whole-value <c>==</c> and <c>rejects</c> expectations.
/// They cannot express the predicate-pattern forms or predicate-node fixtures
/// this grid crosses. <see cref="AliasVerifyContext_RefusesEveryPredicateForm"/>
/// pins that omitted sub-cube at the analysis boundary.
/// </para>
/// <para>
/// Every emitted expression-node kind is crossed with the six expressible
/// context/subject fixtures. <c>ItExpr</c> is lowered before expression emission,
/// so its separate row executes the function spelling that can contain it.
/// </para>
/// </summary>
public class VerifyPredicateEmitGridTests
{
    [Fact]
    public void ResultField_WinsOverSameNamedEnclosingParameter()
    {
        var rows = RunVerifyRows("""
            module Probe.ParameterCollision

            shape Account {
              Priority: Integer
            }

            pure Build(priority: Integer): Account
              verify "result field" {
                (1) is { Priority: > 0 }
              }
            {
              return Account { Priority: priority };
            }
            """);

        var row = Assert.Single(rows);
        Assert.Equal(VerifyOutcome.Pass, row.Outcome);
    }

    /// <summary>
    /// The forms a verify row's predicate can take.
    /// </summary>
    [AxisWithNoOwner(
        "no owner answers which predicate SPELLINGS are worth crossing. The compiler has one "
        + "expression grammar and every form below parses through it, so an owner asked for the "
        + "population would hand back every expression kind the language has rather than the four "
        + "shapes a verify row is written in. These four are a reading of the defects: each one "
        + "shipped broken once, and the class doc names which")]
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

    /// <summary>
    /// Where a verify row can be written. The values are the fixture
    /// vocabulary — each carries program text no owner can supply — and the
    /// MEMBERSHIP comes from
    /// <c>ExpressionRootEnumerator.SpecificationRoots</c>, the compiler's one
    /// answer to which declaration kinds carry a specification block.
    /// </summary>
    [AxisClosedAgainst(
        "Trulic.Compiler.Analysis.Binding.ExpressionRootEnumerator.SpecificationRoots",
        nameof(TheVerifyContexts_AreTheDeclarationKindsTheSpecificationOwnerCarries))]
    public enum VerifyContext
    {
        Function,
        Alias,
        Transition,
        FactRow,
    }

    /// <summary>
    /// Which declaration kind each context is written on. The seam between the
    /// compiler's vocabulary and this grid's, and the only hand-written part:
    /// its keys are crossed against the owner and its values against the enum,
    /// in both directions, so neither side can move alone.
    /// </summary>
    /// <remarks>
    /// A shape, an entity and a union all reach a verify row through a
    /// transition, so they are one context here and three declaration kinds
    /// there. That folding
    /// is the reason the table exists rather than the enum being derived
    /// outright.
    /// </remarks>
    private static readonly IReadOnlyDictionary<string, VerifyContext> ContextOfDeclarationKind =
        new Dictionary<string, VerifyContext>(StringComparer.Ordinal)
        {
            ["FunctionDecl"] = VerifyContext.Function,
            ["TypeAliasDecl"] = VerifyContext.Alias,
            ["ShapeDecl"] = VerifyContext.Transition,
            ["EntityDecl"] = VerifyContext.Transition,
            // A union's own transitions block (#744): its row subject is a bare
            // state, which has no fields for a predicate form to read, so the
            // forms are crossed on the shape host. The union rows (`==` a state,
            // `rejects NotAllowed`) run in UnionTransitionsExecutionTests.
            ["UnionDecl"] = VerifyContext.Transition,
        };

    /// <summary>
    /// Row forms a declaration kind above writes beside its own. A shape's,
    /// an entity's or a union's block also takes a row of facts (#744), a
    /// sequence its <c>Replay</c> folds, lowered by its own row emitter; it was
    /// a projection's row before the projection was retired (D5).
    /// </summary>
    private static readonly VerifyContext[] SecondRowForms = [VerifyContext.FactRow];

    /// <summary>
    /// Every declaration kind the specification owner carries a block for is a
    /// context this grid crosses, and every context is one it carries.
    /// </summary>
    /// <remarks>
    /// <c>ExpressionRootEnumerator</c> is internal to the compiler and this
    /// assembly is not a friend, so the owner is resolved by name from the
    /// compiler's metadata and its dispatch is read out of the IL. Reading IL
    /// needs no accessibility, and a rename fails loudly here rather than
    /// shrinking the derived set to nothing. AGENTS.md names that method as the
    /// place a new specification-block owner gets its case; this is where a new
    /// one reaches the grid.
    /// </remarks>
    [Fact]
    public void TheVerifyContexts_AreTheDeclarationKindsTheSpecificationOwnerCarries()
    {
        var owner = typeof(TrulicParser).Assembly
            .GetType("Trulic.Compiler.Analysis.Binding.ExpressionRootEnumerator")
            ?? throw new InvalidOperationException(
                "Trulic.Compiler.Analysis.Binding.ExpressionRootEnumerator not found — "
                + "the derived axis has no subject.");

        var dispatched = IlProbe
            .DispatchedAstTypes(IlProbe.IteratorMoveNext(owner, "SpecificationRoots"))
            .Select(type => type.Name)
            .Where(name => name.EndsWith("Decl", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(dispatched);

        var unmapped = dispatched
            .Where(name => !ContextOfDeclarationKind.ContainsKey(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            unmapped.Count == 0,
            "The specification owner carries a block for declaration kind(s) this grid does not "
                + "cross: " + string.Join(", ", unmapped)
                + ". Add the kind to ContextOfDeclarationKind, and a VerifyContext for it if "
                + "its rows are written differently.");

        var stale = ContextOfDeclarationKind.Keys
            .Where(name => !dispatched.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            stale.Count == 0,
            "This grid maps declaration kind(s) the specification owner no longer carries a "
                + "block for: " + string.Join(", ", stale));

        Assert.Equal(
            Enum.GetValues<VerifyContext>().OrderBy(context => context).ToList(),
            ContextOfDeclarationKind.Values.Concat(SecondRowForms).Distinct().OrderBy(context => context).ToList());
    }

    /// <summary>
    /// What a verify row's members root on.
    /// </summary>
    [AxisWithNoOwner(
        "the language has no declaration kind for `what a row's members root on` — an entity, a "
        + "trait and a rejecting function's success type are three arrangements of the same "
        + "declaration kinds, so the compiler's own vocabulary cannot be asked for this set. The "
        + "sub-cube these values do NOT cross is named in the class doc rather than left to a "
        + "reader to notice")]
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
        {
            if (context == VerifyContext.Alias) continue;
            foreach (var form in Enum.GetValues<PredicateForm>())
                data.Add(context, form);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(ContextByForm))]
    public void APredicate_LowersAndStillDecides_InEveryVerifyContext(
        VerifyContext context, PredicateForm form)
    {
        AssertPredicateDecides(FixtureFor(context), form);
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public void AliasVerifyContext_RefusesEveryPredicateForm(PredicateForm form)
    {
        var module = TrulicParser.Parse(AliasModule(Holding(form)));

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();

        Assert.Contains(errors, d => d.Message.Contains(
            "supports only `==` and `rejects`", StringComparison.Ordinal));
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

    private sealed record NodeKindPredicate(
        string Holding, string Falsified, bool CarriesSubject = true);

    /// <summary>
    /// One deciding predicate for every node kind that
    /// <see cref="ExpressionEmitter.CanEmit"/> admits. The population comes
    /// from the emitter in <see cref="EveryEmittableExpressionNodeKind_HasADecidingManifestCase"/>;
    /// this table supplies only the legal source spelling and its opposite.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, NodeKindPredicate> NodeKindPredicates =
        new Dictionary<string, NodeKindPredicate>(StringComparer.Ordinal)
        {
            ["LiteralExpr"] = new("Total: 5,", "Total: 6,", CarriesSubject: false),
            ["IdentifierExpr"] = new("true && Total == 5,", "true && Total == 6,"),
            ["QualifiedIdentifierExpr"] = new(
                "true && Lines.Length == 2,", "true && Lines.Length == 3,"),
            ["BinaryExpr"] = new("true && Total == 5,", "true && Total == 6,"),
            ["UnaryExpr"] = new("!(Total != 5),", "!(Total != 6),"),
            ["CallExpr"] = new("Lines.contains(1),", "Lines.contains(99),"),
            ["MemberAccessExpr"] = new(
                "(Lines).Length == 2,", "(Lines).Length == 3,"),
            ["IndexExpr"] = new("Lines[0] == 1,", "Lines[0] == 9,"),
            ["WithExpr"] = new(
                "(Box.Ex with { Value: Total }).Value == 5,",
                "(Box.Ex with { Value: Total }).Value == 6,"),
            ["MatchExpr"] = new(
                "match Total { 5 => true\n        _ => false\n      },",
                "match Total { 6 => true\n        _ => false\n      },"),
            ["TableExpr"] = new(
                "Lines.any(n => table (n) { (1) => Total == 5\n        (_) => false\n      }),",
                "Lines.any(n => table (n) { (1) => Total == 6\n        (_) => false\n      }),"),
            ["ConstructExpr"] = new(
                "(Box { Value: Total }).Value == 5,",
                "(Box { Value: Total }).Value == 6,"),
            ["SomeExpr"] = new(
                "(MaybeBox { Value: Some(Total) }) == MaybeBox.Five,",
                "(MaybeBox { Value: Some(Total) }) == MaybeBox.Six,"),
            ["NoneExpr"] = new(
                "(MaybeBox { Value: None }) != (MaybeBox { Value: Some(Total) }),",
                "(MaybeBox { Value: None }) == (MaybeBox { Value: Some(Total) }),",
                CarriesSubject: false),
            ["IfExpr"] = new(
                "if (Total == 5) { true } else { false },",
                "if (Total == 6) { true } else { false },"),
            ["ListExpr"] = new("[Total].contains(5),", "[Total].contains(6),"),
            ["RoundedExpr"] = new(
                "(Total / 2 rounded HalfUp to 0) == 3,",
                "(Total / 2 rounded HalfUp to 0) == 2,"),
            ["FieldAssignment"] = new(
                "(Box { Value: Total }).Value == 5,",
                "(Box { Value: Total }).Value == 6,"),
            ["LambdaExpr"] = new("Lines.any(n => n < Total),", "Lines.any(n => n > Total),"),
            ["ExprStatement"] = new(
                "match Total { 5 => true\n        _ => false\n      },",
                "match Total { 6 => true\n        _ => false\n      },"),
        };

    private static readonly IReadOnlyDictionary<string, string> PreEmissionExpressionNodes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ItExpr"] = "the manifest lowerer replaces the subject keyword before expression emission",
        };

    [Fact]
    [PinsTheMembersOf(typeof(VerifyPredicateEmitGridTests))]
    public void EveryEmittableExpressionNodeKind_HasADecidingManifestCase()
    {
        var canEmit = typeof(ExpressionEmitter).GetMethod(nameof(ExpressionEmitter.CanEmit))
            ?? throw new InvalidOperationException("ExpressionEmitter.CanEmit not found.");
        var emittedKinds = IlProbe.DispatchedAstTypes(canEmit)
            .Where(t => t != typeof(AstNode))
            .Select(t => t.Name)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("MatchExpr", emittedKinds);
        Assert.Contains("FieldAssignment", emittedKinds);
        Assert.Contains("ExprStatement", emittedKinds);
        Assert.True(emittedKinds.Count >= 20,
            $"Derived only {emittedKinds.Count} expression kinds from ExpressionEmitter.CanEmit.");

        Assert.Equal(
            emittedKinds.OrderBy(k => k, StringComparer.Ordinal),
            NodeKindPredicates.Keys.OrderBy(k => k, StringComparer.Ordinal));

        var expressionPopulation = typeof(AstNode).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(AstNode).IsAssignableFrom(t))
            .Where(t => t.Name.EndsWith("Expr", StringComparison.Ordinal)
                || emittedKinds.Contains(t.Name))
            .Select(t => t.Name)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(
            expressionPopulation.OrderBy(k => k, StringComparer.Ordinal),
            emittedKinds.Concat(PreEmissionExpressionNodes.Keys)
                .OrderBy(k => k, StringComparer.Ordinal));
        Assert.All(PreEmissionExpressionNodes.Values, Assert.NotEmpty);
    }

    public static TheoryData<string, VerifyContext> EmittableExpressionNodeKindsByContext()
    {
        var data = new TheoryData<string, VerifyContext>();
        foreach (var kind in NodeKindPredicates.Keys.OrderBy(k => k, StringComparer.Ordinal))
            foreach (var context in Enum.GetValues<VerifyContext>())
            {
                if (context == VerifyContext.Alias) continue;
                data.Add(kind, context);
            }
        return data;
    }

    [Theory]
    [MemberData(nameof(EmittableExpressionNodeKindsByContext))]
    public void AnEmittableExpressionNodeKind_CompilesAndDecidesInEveryContext(
        string kind, VerifyContext context)
    {
        AssertNodeKindDecides(kind, FixtureFor(context));
    }

    public static TheoryData<string, SubjectKind> EmittableExpressionNodeKindsBySubject()
    {
        var data = new TheoryData<string, SubjectKind>();
        foreach (var kind in NodeKindPredicates.Keys.OrderBy(k => k, StringComparer.Ordinal))
            foreach (var subject in Enum.GetValues<SubjectKind>())
                data.Add(kind, subject);
        return data;
    }

    [Theory]
    [MemberData(nameof(EmittableExpressionNodeKindsBySubject))]
    public void AnEmittableExpressionNodeKind_CompilesAndDecidesForEverySubject(
        string kind, SubjectKind subject)
    {
        AssertNodeKindDecides(kind, FixtureFor(subject));
    }

    private static void AssertNodeKindDecides(string kind, Func<string, string> build)
    {
        var cell = NodeKindPredicates[kind];
        var module = TrulicParser.Parse(build(cell.Holding));
        var item = Descendants(module).OfType<VerifyPatternItem>().Single();
        var reached = Descendants(item).Select(n => n.GetType().Name)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains(kind, reached);
        if (cell.CarriesSubject)
        {
            Assert.Contains(Descendants(item), node =>
                node is IdentifierExpr { Name: "Total" or "Lines" }
                || node is QualifiedIdentifierExpr { Parts: ["Total", ..] or ["Lines", ..] });
        }
        AssertRowsDecide(build(cell.Holding), build(cell.Falsified));
    }

    [Fact]
    public void SubjectKeyword_LowersBeforeTheManifestCompilesAndDecides()
    {
        const string holding = "it(Thing.Ex) == Thing.Ex,";
        const string falsified = "it(Thing.Ex) == (Thing.Ex with { Total: 6 }),";
        var module = TrulicParser.Parse(FunctionModule(holding));
        Assert.Contains(Descendants(module), node => node is ItExpr);
        AssertRowsDecide(FunctionModule(holding), FunctionModule(falsified));
    }

    public static TheoryData<PredicateForm, int> FormsInOneRow()
    {
        var data = new TheoryData<PredicateForm, int>();
        foreach (var form in Enum.GetValues<PredicateForm>())
            for (var i = 0; i < Falsifications(form).Count(); i++)
                data.Add(form, i);
        return data;
    }

    [Theory]
    [MemberData(nameof(FormsInOneRow))]
    public void EveryPredicateForm_InOneRow_LowersTogether(PredicateForm form, int falsification)
    {
        // The forms above are lowered one per row. A row carrying all of them at
        // once is the composition the per-form cells cannot see: the binder
        // threading a member path and a UFCS receiver in the same `is { }` block.
        //
        // ONE form is moved off per cell. The emitted row short-circuits on the
        // first mismatch, so falsifying all four at once only ever observes the
        // first — emitting item 1 alone left every later item unpinned.
        //
        // An `is { }` names each field once (TRULIC2036, #1353), so in the
        // shared row the chain reads `Count`, a field of its own that holds
        // the same value as `Total`.
        var forms = Enum.GetValues<PredicateForm>();
        var separator = Environment.NewLine + "      ";
        string InRow(PredicateForm f, string item) =>
            f == PredicateForm.ComparisonChain ? item.Replace("Total:", "Count:", StringComparison.Ordinal) : item;
        var moved = InRow(form, Falsifications(form).ElementAt(falsification));

        AssertRowsDecide(
            FunctionModule(string.Join(separator, forms.Select(f => InRow(f, Holding(f))))),
            FunctionModule(string.Join(separator,
                forms.Select(f => f == form ? moved : InRow(f, Holding(f))))));
    }

    [Fact]
    public void EveryCell_DeclaresADifferentProgram()
    {
        // The context grid's FUNCTION cell is a shape subject, so a `Shape` value
        // on the subject axis would re-run the identical program four times and
        // read as coverage. Compared on the PARSED declaration kinds, not on the
        // text: two fixtures a byte apart are the same measurement, and a
        // text-identity guard passes on them.
        var cells = Enum.GetValues<VerifyContext>()
            .Select(c => (Cell: $"context {c}", Fixture: FixtureFor(c)))
            .Concat(Enum.GetValues<SubjectKind>()
                .Select(k => (Cell: $"subject {k}", Fixture: FixtureFor(k))))
            .Select(c => (c.Cell, Shape: DeclarationShape(c.Fixture("Total: 5,"))))
            .ToList();

        var shared = cells
            .GroupBy(c => c.Shape, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key}: " + string.Join(", ", g.Select(c => c.Cell)))
            .ToList();

        Assert.True(shared.Count == 0,
            "Two grid cells build programs of the same shape, so one of them "
            + "measures nothing new:\n" + string.Join("\n", shared));
    }

    // What a fixture DECLARES, in order and without names or whitespace. A
    // fixture that only renames or re-indents another is the same measurement.
    private static string DeclarationShape(string source) =>
        string.Join("+", TrulicParser.Parse(source).Declarations.Select(d => d.GetType().Name));

    private static Func<string, string> FixtureFor(VerifyContext context) => context switch
    {
        VerifyContext.Function => FunctionModule,
        VerifyContext.Alias => AliasModule,
        VerifyContext.Transition => TransitionModule,
        VerifyContext.FactRow => FactRowModule,
        _ => throw new ArgumentOutOfRangeException(nameof(context)),
    };

    private static Func<string, string> FixtureFor(SubjectKind kind) => kind switch
    {
        SubjectKind.Entity => EntitySubjectModule,
        SubjectKind.Trait => TraitSubjectModule,
        SubjectKind.ResultSuccessType => RejectingModule,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    // Every fixture presents the subject as Total = 5 and Lines = [1, 2] to the
    // predicate, so one falsified value moves each form off the subject without
    // changing the program's shape.
    private static string Holding(PredicateForm form) => form switch
    {
        PredicateForm.Equality => "Total: 5,",
        PredicateForm.ComparisonChain => "Total: > 1 && < 100,",
        PredicateForm.MemberPath => "Lines.Length: 2,",
        PredicateForm.UfcsBareBoolean => "Lines.contains(1),",
        _ => throw new ArgumentOutOfRangeException(nameof(form)),
    };

    /// <summary>
    /// Every way to move a form off the subject, one for each leaf of its
    /// predicate's conjunct spine. The REQUIRED set is derived from the parsed
    /// holding predicate by
    /// <see cref="EveryConjunctOfAPredicate_HasAFalsificationOfItsOwn"/>, so a
    /// form that grows a conjunct fails here until its falsification arrives.
    /// The falsified VALUES stay written out, because only the fixture knows
    /// which value is false for its subject.
    /// </summary>
    private static IEnumerable<string> Falsifications(PredicateForm form) => form switch
    {
        PredicateForm.Equality => ["Total: 6,"],
        PredicateForm.ComparisonChain => ["Total: > 6 && < 100,", "Total: > 1 && < 4,"],
        PredicateForm.MemberPath => ["Lines.Length: 3,"],
        PredicateForm.UfcsBareBoolean => ["Lines.contains(99),"],
        _ => throw new ArgumentOutOfRangeException(nameof(form)),
    };

    public static TheoryData<PredicateForm> Forms()
    {
        var data = new TheoryData<PredicateForm>();
        foreach (var form in Enum.GetValues<PredicateForm>()) data.Add(form);
        return data;
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public void EveryConjunctOfAPredicate_HasAFalsificationOfItsOwn(PredicateForm form)
    {
        // The falsification SET is derived from the predicate's own `&&` / `||`
        // spine, not from a count written beside the values. A hand-chosen count
        // is the hand-listed-cells shape: while `ComparisonChain` held a
        // three-term chain against two falsifications, its third leaf decided
        // nothing and an emitter that dropped it kept the whole grid green.
        //
        // Each falsification must move exactly one leaf, and the leaves it
        // moves must cover the spine. Both sides come from the parse, so a leaf
        // added to the holding predicate has nowhere to hide.
        var holding = SpineLeaves(Holding(form));
        var moved = new List<int>();

        foreach (var falsified in Falsifications(form))
        {
            var leaves = SpineLeaves(falsified);
            Assert.True(leaves.Count == holding.Count,
                $"'{falsified}' has {leaves.Count} spine leaves against the holding "
                + $"predicate's {holding.Count}; a falsification must move a value, "
                + "not reshape the predicate.");

            var differing = Enumerable.Range(0, holding.Count)
                .Where(i => !string.Equals(holding[i], leaves[i], StringComparison.Ordinal))
                .ToList();
            Assert.True(differing.Count == 1,
                $"'{falsified}' differs from the holding predicate in {differing.Count} "
                + "spine leaves; each falsification must isolate one leaf.");
            moved.Add(differing[0]);
        }

        Assert.Equal(Enumerable.Range(0, holding.Count), moved.OrderBy(i => i));
    }

    // The leaves of a predicate's `&&` / `||` spine, each as a location-free
    // structural key. Parsed rather than split on the operator text, so the
    // spine is the one the emitter lowers.
    private static List<string> SpineLeaves(string predicate)
    {
        var module = TrulicParser.Parse(FunctionModule(predicate));
        var item = Descendants(module).OfType<VerifyPatternItem>().Single();
        var leaves = new List<string>();
        FlattenSpine(item.Predicate ?? item.Field!.Value, leaves);
        return leaves;
    }

    private static void FlattenSpine(AstNode node, List<string> into)
    {
        if (node is BinaryExpr { Operator: "&&" or "||" } spine)
        {
            FlattenSpine(spine.Left, into);
            FlattenSpine(spine.Right, into);
            return;
        }
        into.Add(StructureOf(node));
    }

    // A structural key with SourceLocation dropped: the falsified program shifts
    // every column after the value it changes, so location-bearing equality
    // would report leaves as differing when only their neighbour moved.
    private static string StructureOf(AstNode node)
    {
        var sb = new StringBuilder(node.GetType().Name).Append('(');
        foreach (var prop in node.GetType()
                     .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(p => p.GetIndexParameters().Length == 0
                         && p.PropertyType != typeof(SourceLocation))
                     .OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            sb.Append(prop.Name).Append('=');
            switch (prop.GetValue(node))
            {
                case AstNode child: sb.Append(StructureOf(child)); break;
                case string text: sb.Append(text); break;
                case System.Collections.IEnumerable seq:
                    sb.Append('[');
                    foreach (var element in seq)
                        sb.Append(element is AstNode c ? StructureOf(c) : element).Append(';');
                    sb.Append(']');
                    break;
                case var other: sb.Append(other); break;
            }
            sb.Append(',');
        }
        return sb.Append(')').ToString();
    }

    private static IEnumerable<AstNode> Descendants(AstNode root)
    {
        yield return root;
        foreach (var prop in root.GetType()
                     .GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetIndexParameters().Length != 0) continue;
            if (prop.PropertyType == typeof(string)) continue;
            switch (prop.GetValue(root))
            {
                case AstNode child:
                    foreach (var d in Descendants(child)) yield return d;
                    break;
                case System.Collections.IEnumerable seq:
                    foreach (var element in seq)
                        if (element is AstNode c)
                            foreach (var d in Descendants(c)) yield return d;
                    break;
            }
        }
    }

    private const string CommonNodeDeclarations = """
        shape Box {
          Value: Integer

          example Ex {
            Value: 5
          }
        }

        shape MaybeBox {
          Value: Option<Integer>

          example Five {
            Value: Some(5)
          }

          example Six {
            Value: Some(6)
          }
        }
        """;

    private static string FunctionModule(string predicate) => $$"""
        module Vpg.Fn

        {{CommonNodeDeclarations}}

        shape Thing {
          Total: Integer
          Lines: List<Integer>
          Count: Integer

          example Ex {
            Total: 5
            Lines: [1, 2]
            Count: 5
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

    private static string AliasModule(string predicate) => $$"""
        module Vpg.Alias

        {{CommonNodeDeclarations}}

        shape Thing {
          Total: Integer
          Lines: List<Integer>

          example Ex {
            Total: 5
            Lines: [1, 2]
          }
        }

        type CheckedThing: Thing
          verify "alias predicates are outside the supported sub-cube" {
            (Thing.Ex) is {
              {{predicate}}
            }
          }
        """;

    // The transition MOVES what the predicate reads. `Ready` carries neither
    // Total = 5 nor Lines = [1, 2], so a lowering that read the raw argument and
    // never called `Shut` fails every form, not none of them.
    private static string TransitionModule(string predicate) => $$"""
        module Vpg.Tr

        {{CommonNodeDeclarations}}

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
            Total: 1
            Lines: [9]
          }

          transitions on Stage {
            Shut {
              Open => Closed
                with {
                  Total: 5,
                  Lines: [1, 2],
                }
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

    // A row of facts (#744), re-expressed from a projection verify row (D5).
    private static string FactRowModule(string predicate) => $$"""
        module Vpg.Pr

        {{CommonNodeDeclarations}}

        union Ev {
          Bumped(By: Integer)
        }

        shape Counter {
          Total: Integer
          Lines: List<Integer>

          transitions {
            init { Total: 0, Lines: [] }

            Ev {
              Bumped evt: _ => with { Total: Total + evt.By, Lines: [1, 2] }
            }

            verify "a predicate in a row of facts" {
              [
                Ev.Bumped { By: 5 },
              ] is {
                {{predicate}}
              }
            }
          }
        }
        """;

    private static string EntitySubjectModule(string predicate) => $$"""
        module Vpg.Ent

        {{CommonNodeDeclarations}}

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

        {{CommonNodeDeclarations}}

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

        {{CommonNodeDeclarations}}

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

    private static void AssertPredicateDecides(Func<string, string> fixture, PredicateForm form)
    {
        foreach (var falsified in Falsifications(form))
            AssertRowsDecide(fixture(Holding(form)), fixture(falsified));
    }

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

    internal sealed record RowResult(string Name, VerifyOutcome Outcome, RecordingRunContext Context);

    // Analysis-clean is the premise, not a side assertion: the claim under test
    // is about a program analysis ACCEPTS, so a fixture that fails
    // analysis would make the Roslyn result meaningless.
    internal static List<RowResult> RunVerifyRows(string source, TrulicProjectConfig? config = null)
    {
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module], config);

        var analysisErrors = TrulicProjectConfigLoader.ApplyOverrides(analysis.Diagnostics, config ?? TrulicProjectConfig.Empty)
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
            .EmitProject(analysis.Modules, ["Probe.trulic"], config)
            .ToList();

        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)));

        using var peStream = new MemoryStream();
        var result = compilation.Emit(peStream);
        var roslynErrors = result.Diagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(roslynErrors.Count == 0,
            "Analysis passed and the emitted project does not compile:\n"
            + string.Join(Environment.NewLine,
                roslynErrors.Select(d => $"  {d.Id} {d.Location}: {d.GetMessage()}")));

        return RoslynReferences.RunInCollectible(peStream, assembly =>
        {
            var entries = EmittedManifest.EntriesIn(assembly);
            Assert.True(entries.Count > 0,
                "The emitted manifest carries no verify row, so no predicate was lowered.");

            return entries.Select(entry =>
            {
                var ctx = new RecordingRunContext();
                entry.Run(ctx);
                return new RowResult(entry.Name, ctx.Outcome, ctx);
            }).ToList();
        });
    }

    internal static void AssertCleanAndEveryRowPasses(string source, TrulicProjectConfig? config = null)
    {
        var rows = RunVerifyRows(source, config);
        var wrong = rows.Where(row => row.Outcome != VerifyOutcome.Pass).ToList();
        Assert.True(wrong.Count == 0,
            "A row of a clean cell did not pass:\n"
            + string.Join(Environment.NewLine, wrong.Select(row => $"  {row.Name}: {row.Outcome}")));
    }
}
