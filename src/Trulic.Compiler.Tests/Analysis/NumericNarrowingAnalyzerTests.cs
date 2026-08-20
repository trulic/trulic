using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="NumericNarrowingAnalyzer"/> (#531, TRULIC2076): a
/// <c>Decimal</c> division result reaching an integer-typed position — an
/// <c>Integer</c>/<c>Int64</c>/<c>Int32</c> return, an integer-annotated
/// <c>let</c>, an integer-typed field or construction field, an integer
/// parameter of a call, or a specification row's implicit input tuple — is
/// refused. Trulic's <c>/</c> never truncates, so the narrowing must be made
/// explicit with decorated division (<c>… rounded Floor to 0</c>). A non-zero
/// literal divisor keeps the divisor-guard analyzer (TRULIC2053) silent so each
/// case isolates the narrowing diagnostic.
/// </summary>
public class NumericNarrowingAnalyzerTests
{
    private static List<Diagnostic> Analyze(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return NumericNarrowingAnalyzer.Analyze(module, symbols).ToList();
    }

    // --- Error path -----------------------------------------------------------

    [Fact]
    public void DivisionReturnedFromIntegerFunction_IsError_NamingRequiredType()
    {
        var diags = Analyze("""
            module Test.Narrow
            pure Div(a: Integer): Integer
            { return a / 2; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("'Integer'", d.Message);
        Assert.Contains("rounded Floor to 0", d.Help ?? "");
        Assert.True(d.Location.Line > 0 && d.Location.Column > 0, "location should be populated");
    }

    [Theory]
    [InlineData("Integer")]
    [InlineData("Int64")]
    [InlineData("Int32")]
    public void DivisionReturnedFromAnyIntegerWidth_IsError(string returnType)
    {
        var diags = Analyze($$"""
            module Test.Narrow
            pure Div(a: {{returnType}}): {{returnType}}
            { return a / 2; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains($"'{returnType}'", d.Message);
    }

    [Fact]
    public void DivisionInIntegerAnnotatedLet_IsError()
    {
        var diags = Analyze("""
            module Test.Narrow
            pure F(a: Integer): Decimal
            {
              let half: Integer = a / 2;
              return half + 1;
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("'Integer'", d.Message);
    }

    [Fact]
    public void DivisionInIntegerConstructionField_IsError()
    {
        var diags = Analyze("""
            module Test.Narrow
            shape Split { Count: Integer, Rate: Decimal }
            pure Make(total: Integer): Split
            { return Split { Count: total / 2, Rate: 0.5 }; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("'Integer'", d.Message);
    }

    [Fact]
    public void DivisionThroughIntegerAlias_IsError()
    {
        // `type Count: Integer` is an integer-class alias; a division narrowed to
        // it is refused just as a bare Integer is.
        var diags = Analyze("""
            module Test.Narrow
            type Count: Integer
            pure Div(a: Count): Count
            { return a / 2; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("'Count'", d.Message);
    }

    [Fact]
    public void DivisionInsideArithmeticReachingInteger_IsError()
    {
        // The Decimal taint of `/` propagates through `+`, so `(a / 2) + 1` is
        // still a Decimal narrowed to Integer.
        var diags = Analyze("""
            module Test.Narrow
            pure Div(a: Integer): Integer
            { return (a / 2) + 1; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
    }

    [Fact]
    public void DivisionInIfExpressionBranch_ReturnedAsInteger_IsError()
    {
        var diags = Analyze("""
            module Test.Narrow
            pure Div(a: Integer, flag: Boolean): Integer
            { return if (flag) { a / 2 } else { a }; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
    }

    // --- Completeness gaps (review round: gemini / Codex / coordinator) -------

    [Fact]
    public void Gap1_DivisionInNestedIfExpression_ReturnedAsInteger_IsError()
    {
        // A value flows through nested if-expression branches; the requirement
        // must recurse into every branch, not stop at the outer if-expression.
        var diags = Analyze("""
            module Test.Narrow
            pure Div(a: Integer, flag: Boolean): Integer
            {
              return if (flag) { if (flag) { a / 2 } else { a } } else { a };
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
    }

    [Fact]
    public void Gap5_DivisionInExplicitReturnInsideIfStatementBranch_IsError()
    {
        // An explicit `return` inside an if-statement branch targets the function
        // return type; the return-position walk must descend into the branch.
        var diags = Analyze("""
            module Test.Narrow
            pure Div(a: Integer, flag: Boolean): Integer
            {
              if (flag) {
                return a / 2;
              }
              return a;
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
    }

    [Fact]
    public void Gap6_DivisionInMatchArm_ReturnedAsInteger_IsError()
    {
        // Match arm bodies are ExprStatement-wrapped; the wrapper must be
        // unwrapped before classifying the arm value.
        var diags = Analyze("""
            module Test.Narrow
            pure Div(a: Integer, flag: Boolean): Integer
            {
              return match (flag) {
                true => a / 2
                _ => a
              };
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
    }

    [Fact]
    public void Gap2_DivisionInConstructionField_ThroughIfExpression_IsError()
    {
        // A construction field whose value is an if-expression must route through
        // the value-checking path, not classify the whole if-expression.
        var diags = Analyze("""
            module Test.Narrow
            shape Split { Count: Integer, Rate: Decimal }
            pure Make(a: Integer, flag: Boolean): Split
            {
              return Split { Count: if (flag) { a / 2 } else { a }, Rate: 0.5 };
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
    }

    [Fact]
    public void Gap3_DivisionAsIntegerCallArgument_IsError()
    {
        // A call argument narrows to the callee's parameter type: `Sink(a / 2)`
        // where `Sink` takes an Integer would otherwise emit `(decimal)…` into a
        // `long` parameter.
        var diags = Analyze("""
            module Test.Narrow
            pure Sink(n: Integer): Integer { return n; }
            pure Caller(a: Integer): Decimal { return Sink(a / 2) + 0.0; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("'Integer'", d.Message);
    }

    [Fact]
    public void Gap4_DivisionInExampleField_IsError()
    {
        // An example lowers to the record constructor; a division into an integer
        // field would emit `(decimal)…` into a `long` constructor argument.
        var diags = Analyze("""
            module Test.Narrow
            shape S {
              Count: Integer
              example X {
                Count: 6 / 2
              }
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("'Integer'", d.Message);
    }

    [Fact]
    public void Gap4_DivisionInTransitionWithUpdate_IsError()
    {
        // A transition `with { IntegerField: a / b }` update assigns into the
        // entity's integer field — the same narrowing as a construction field.
        var diags = Analyze("""
            module Test.Narrow
            union St {
              Draft
              Done
            }
            entity E {
              Id: Uuid
              Status: St
              Count: Integer
              transitions on Status {
                Go(a: Integer) {
                  Draft => Done
                    with { Count: a / 2 }
                }
              }
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("'Integer'", d.Message);
    }

    [Fact]
    public void Gap2b_DivisionInMatchExpression_InConstructionField_IsError()
    {
        var diags = Analyze("""
            module Test.Narrow
            shape S { Count: Integer, Rate: Decimal }
            pure Make(a: Integer, flag: Boolean): S
            {
              return S {
                Count: match (flag) { true => a / 2
                  _ => a },
                Rate: 0.5
              };
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
    }

    // --- Guardrails: these must NOT be flagged --------------------------------

    [Fact]
    public void Gap6Neg_MatchArm_DivisionConsumedByCall_IsAccepted()
    {
        // The arm value is a call (Unknown class); the division is an argument to
        // a Decimal parameter, so neither the arm nor the argument narrows.
        Assert.Empty(Analyze("""
            module Test.Narrow
            pure Wrap(x: Decimal): Decimal { return x; }
            pure P(a: Integer, flag: Boolean): Decimal
            {
              return match (flag) {
                true => Wrap(a / 2)
                _ => 1.0
              };
            }
            """));
    }

    [Fact]
    public void Neg_DivisionInsideCheckClauseComparison_IsAccepted()
    {
        // A `check` is a Boolean predicate — `a / 2 > 0` is a comparison, not a
        // narrowing to an integer landing position.
        Assert.Empty(Analyze("""
            module Test.Narrow
            error E { Bad }
            pure F(a: Integer): Decimal
              rejects E
              check a / 2 > 0.0 rejects E.Bad
            { return a / 2; }
            """));
    }

    [Fact]
    public void Neg_DivisionAsDecimalCallArgument_IsAccepted()
    {
        Assert.Empty(Analyze("""
            module Test.Narrow
            pure Sink(x: Decimal): Decimal { return x; }
            pure Caller(a: Integer): Decimal { return Sink(a / 2); }
            """));
    }

    // --- Happy path -----------------------------------------------------------

    [Fact]
    public void DivisionReturnedAsDecimal_IsAccepted()
    {
        Assert.Empty(Analyze("""
            module Test.Narrow
            pure Div(a: Integer): Decimal
            { return a / 2; }
            """));
    }

    [Fact]
    public void DecoratedDivisionToZero_ReturnedAsInteger_IsAccepted()
    {
        // `rounded Floor to 0` is the explicit narrowing — a whole-number result
        // usable where an Integer is required.
        Assert.Empty(Analyze("""
            module Test.Narrow
            pure Div(a: Integer): Integer
            { return a / 2 rounded Floor to 0; }
            """));
    }

    [Fact]
    public void DivisionReturnedAsDecimalAlias_IsAccepted()
    {
        // `type Money: Decimal` is decimal-class; a division narrowed to it is
        // not a narrowing at all.
        Assert.Empty(Analyze("""
            module Test.Narrow
            type Money: Decimal
            pure Split(total: Money): Money
            { return total / 2; }
            """));
    }

    [Fact]
    public void IntegerAdditionReturnedAsInteger_IsAccepted()
    {
        // No division: `a + b` stays Integer, so no narrowing.
        Assert.Empty(Analyze("""
            module Test.Narrow
            pure Add(a: Integer, b: Integer): Integer
            { return a + b; }
            """));
    }

    [Fact]
    public void DecoratedDivisionToPlaces_ReturnedAsDecimal_IsAccepted()
    {
        Assert.Empty(Analyze("""
            module Test.Narrow
            pure Ratio(a: Integer): Decimal
            { return a / 2 rounded HalfUp to 2; }
            """));
    }

    // --- The proof surface (#839) ---------------------------------------------

    /// <summary>
    /// The narrowing is caught at `compile check`, where every other narrowing
    /// position is caught, rather than only at discharge time. #840's encoder
    /// guard refuses this program at discharge, so the claim was never unsound
    /// — but the author learned of it from a proof refusal rather than from the
    /// analyzer that owns narrowing.
    /// </summary>
    [Fact]
    public void DivisionInAProofRowInput_IsError_NamingRequiredType()
    {
        var diags = Analyze("""
            module Test.Narrow
            pure Twice(n: Integer): Integer
              proof "twice is at or above n" forall (n: Integer) where n >= 0 {
                (n / 1) >= n
              }
            { return n + n; }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("'Integer'", d.Message);
        Assert.True(d.Location.Line > 0 && d.Location.Column > 0, "location should be populated");
    }

    // --- The derived surface × landing-site grid ------------------------------

    /// <summary>The specification surface a row or filter sits on. A `where`
    /// filter is its own surface, not a spelling of the row: it carries no
    /// subject application, so one landing-site kind cannot exist there.</summary>
    public enum RowSurface
    {
        VerifyRow,
        ProofRow,
        ProofWhere,
        ConjectureRow,
        ConjectureWhere,
    }

    /// <summary>The integer slot a division can land in on a specification
    /// surface.</summary>
    public enum NarrowingLandingSite
    {
        /// <summary>The row's implicit input tuple, bound positionally to the
        /// enclosing function's parameters.</summary>
        ImplicitInputTuple,

        /// <summary>An argument of a call to a function with an integer
        /// parameter.</summary>
        IntegerCallArgument,
    }

    /// <summary>The full cross product, derived from the two enums rather than
    /// hand-listed, so a new surface crosses every landing site the day it is
    /// added.</summary>
    public static TheoryData<RowSurface, NarrowingLandingSite> SurfaceLandingSiteCells()
    {
        var data = new TheoryData<RowSurface, NarrowingLandingSite>();
        foreach (RowSurface surface in Enum.GetValues<RowSurface>())
            foreach (NarrowingLandingSite site in Enum.GetValues<NarrowingLandingSite>())
                data.Add(surface, site);
        return data;
    }

    /// <summary>
    /// Builds the grid cell's module. <paramref name="narrowing"/> switches the
    /// slot's value between the surface's own in-scope integer expression and
    /// that expression divided by one — the same value, on a Decimal. Returns
    /// null for a cell no source can spell.
    /// </summary>
    private static string? BuildCell(RowSurface surface, NarrowingLandingSite site, bool narrowing)
    {
        // A `verify` row supplies concrete inputs; a quantified row and its
        // filter range over the `forall` binding.
        var value = surface == RowSurface.VerifyRow ? "4" : "n";
        var slot = narrowing ? $"{value} / 1" : value;

        var spec = (surface, site) switch
        {
            (RowSurface.VerifyRow, NarrowingLandingSite.ImplicitInputTuple) =>
                $$"""verify "row" { ({{slot}}) == 8 }""",
            (RowSurface.VerifyRow, NarrowingLandingSite.IntegerCallArgument) =>
                $$"""verify "row" { (Sink({{slot}})) == 8 }""",

            (RowSurface.ProofRow, NarrowingLandingSite.ImplicitInputTuple) =>
                $$"""proof "row" forall (n: Integer) where n >= 0 { ({{slot}}) >= n }""",
            (RowSurface.ProofRow, NarrowingLandingSite.IntegerCallArgument) =>
                $$"""proof "row" forall (n: Integer) where n >= 0 { (Sink({{slot}})) >= n }""",
            (RowSurface.ProofWhere, NarrowingLandingSite.IntegerCallArgument) =>
                $$"""proof "row" forall (n: Integer) where Sink({{slot}}) >= 0 { (n) >= n }""",

            (RowSurface.ConjectureRow, NarrowingLandingSite.ImplicitInputTuple) =>
                $$"""conjecture "row" forall (n: Integer) where n >= 0 { ({{slot}}) >= n }""",
            (RowSurface.ConjectureRow, NarrowingLandingSite.IntegerCallArgument) =>
                $$"""conjecture "row" forall (n: Integer) where n >= 0 { (Sink({{slot}})) >= n }""",
            (RowSurface.ConjectureWhere, NarrowingLandingSite.IntegerCallArgument) =>
                $$"""conjecture "row" forall (n: Integer) where Sink({{slot}}) >= 0 { (n) >= n }""",

            _ => null,
        };

        return spec is null
            ? null
            : $$"""
                module Test.Narrow
                pure Sink(k: Integer): Integer { return k; }
                pure Twice(n: Integer): Integer
                  {{spec}}
                { return n + n; }
                """;
    }

    /// <summary>
    /// Clean is the default: every cell of the surface × landing-site grid must
    /// stay silent on the integer spelling, and report exactly one TRULIC2076
    /// on the same slot written as a division. Both halves are asserted for
    /// every cell, so a surface that only half-works fails.
    /// </summary>
    [Theory]
    [MemberData(nameof(SurfaceLandingSiteCells))]
    public void EverySpecificationSurfaceAndLandingSite_ReportsTheNarrowing_AndIsOtherwiseSilent(
        RowSurface surface, NarrowingLandingSite site)
    {
        var narrowing = BuildCell(surface, site, narrowing: true);
        if (narrowing is null)
        {
            // A `where` filter is a bare Boolean expression with no subject
            // application, so it has no implicit input tuple. That is the only
            // cell the grid drops; any other gap is a missing fixture.
            Assert.Equal(NarrowingLandingSite.ImplicitInputTuple, site);
            Assert.True(
                surface is RowSurface.ProofWhere or RowSurface.ConjectureWhere,
                $"no fixture for {surface} / {site} — add one, or say why the cell cannot be spelled");
            return;
        }

        Assert.Empty(Analyze(BuildCell(surface, site, narrowing: false)!));

        var d = Assert.Single(Analyze(narrowing));
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("'Integer'", d.Message);
        Assert.True(d.Location.Line > 0 && d.Location.Column > 0, "location should be populated");
    }

    // --- Both directions of riding the shared expression walk ------------------

    /// <summary>Every position whose call arguments the analyzer walks. The
    /// four marked NEW became visible when the walk moved onto
    /// <c>ExpressionRootEnumerator</c>; the rest were already walked and must
    /// not have been lost in the move.</summary>
    public enum WalkedPosition
    {
        FunctionBody,
        ExampleValue,
        TransitionArrowCheck,
        TransitionArrowTarget,
        TransitionWithUpdate,
        ProjectionInit,
        ProjectionHandler,
        FunctionCheckCondition,   // NEW
        TypeAliasCheckCondition,  // NEW
        ShapeCheckCondition,      // NEW
        FieldTagArgument,         // NEW
    }

    private const string SinkDecl = "pure Sink(k: Integer): Integer { return k; }";

    private static string PositionFixture(WalkedPosition position) => position switch
    {
        WalkedPosition.FunctionBody => $$"""
            module Test.Narrow
            {{SinkDecl}}
            pure F(a: Integer): Integer { return Sink(a / 2); }
            """,

        WalkedPosition.ExampleValue => $$"""
            module Test.Narrow
            {{SinkDecl}}
            shape S {
              Count: Integer
              example X { Count: Sink(6 / 2) }
            }
            """,

        WalkedPosition.TransitionArrowCheck => $$"""
            module Test.Narrow
            error E { Bad }
            {{SinkDecl}}
            union St {
              Draft
              Done(Reason: String)
            }
            entity Ent {
              Id: Uuid
              Status: St
              Count: Integer
              transitions on Status {
                Go(a: Integer) {
                  Draft => Done("x")
                    check Sink(a / 2) > 0 rejects E.Bad
                }
              }
            }
            """,

        WalkedPosition.TransitionArrowTarget => $$"""
            module Test.Narrow
            {{SinkDecl}}
            union St {
              Draft
              Done(Amount: Integer)
            }
            entity Ent {
              Id: Uuid
              Status: St
              Count: Integer
              transitions on Status {
                Go(a: Integer) {
                  Draft => Done(Sink(a / 2))
                }
              }
            }
            """,

        WalkedPosition.TransitionWithUpdate => $$"""
            module Test.Narrow
            {{SinkDecl}}
            union St {
              Draft
              Done
            }
            entity Ent {
              Id: Uuid
              Status: St
              Count: Integer
              transitions on Status {
                Go(a: Integer) {
                  Draft => Done
                    with { Count: Sink(a / 2) }
                }
              }
            }
            """,

        WalkedPosition.ProjectionInit => $$"""
            module Test.Narrow
            {{SinkDecl}}
            union Ev {
              Bumped(Amount: Integer)
            }
            shape Tally { Count: Integer }
            projection Tally handles Ev {
              init { Count: Sink(6 / 2) }
              when Bumped(evt) { return state; }
            }
            """,

        WalkedPosition.ProjectionHandler => $$"""
            module Test.Narrow
            {{SinkDecl}}
            union Ev {
              Bumped(Amount: Integer)
            }
            shape Tally { Count: Integer }
            projection Tally handles Ev {
              init { Count: 0 }
              when Bumped(evt) { return state with { Count: Sink(evt.Amount / 2) }; }
            }
            """,

        WalkedPosition.FunctionCheckCondition => $$"""
            module Test.Narrow
            error E { Bad }
            {{SinkDecl}}
            pure F(a: Integer): Integer
              rejects E
              check Sink(a / 2) > 0 rejects E.Bad
            { return a; }
            """,

        WalkedPosition.TypeAliasCheckCondition => $$"""
            module Test.Narrow
            error E { Bad }
            {{SinkDecl}}
            type Pos: Integer
              check Sink(value / 2) > 0 rejects E.Bad
            """,

        WalkedPosition.ShapeCheckCondition => $$"""
            module Test.Narrow
            error E { Bad }
            {{SinkDecl}}
            shape S {
              Count: Integer
              check Sink(Count / 2) > 0 rejects E.Bad
            }
            """,

        WalkedPosition.FieldTagArgument => $$"""
            module Test.Narrow
            {{SinkDecl}}
            tag Owner { Amount: Integer }
            shape S {
              @Owner(Amount: Sink(6 / 2))
              Count: Integer
            }
            """,

        _ => throw new ArgumentOutOfRangeException(nameof(position)),
    };

    /// <summary>
    /// Routing the call-argument sweep through the shared expression walk is a
    /// widening as well as a fix, so both directions are pinned here: nothing
    /// the hand-rolled walk reached may be lost, and the positions the shared
    /// walk newly reaches may not silently stop being reached either.
    /// </summary>
    [Theory]
    [MemberData(nameof(WalkedPositions))]
    public void EveryWalkedPosition_ReportsANarrowingCallArgument(WalkedPosition position)
    {
        var d = Assert.Single(Analyze(PositionFixture(position)));
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("'Integer'", d.Message);
    }

    public static TheoryData<WalkedPosition> WalkedPositions()
    {
        var data = new TheoryData<WalkedPosition>();
        foreach (WalkedPosition p in Enum.GetValues<WalkedPosition>())
            data.Add(p);
        return data;
    }

    /// <summary>
    /// A field default is the one landing site the shared walk does not carry —
    /// no emitter lowers one — so the analyzer keeps walking it directly. No
    /// parser production fills <c>FieldDecl.Default</c> today, so the fixture is
    /// built on the AST the analyzer actually contracts over.
    /// </summary>
    [Fact]
    public void AFieldDefault_StillReportsANarrowing_ThoughNoSourceSpellsOne()
    {
        var module = TrulicParser.Parse($$"""
            module Test.Narrow
            {{SinkDecl}}
            shape S { Count: Integer }
            """);
        var shape = module.Declarations.OfType<ShapeDecl>().Single();
        var field = shape.Fields[0];
        var withDefault = shape with
        {
            Fields = [field with { Default = TrulicParser.ParseExpression("Sink(6 / 2)") }],
        };
        var patched = module with
        {
            Declarations = module.Declarations.Select(d => d == shape ? withDefault : d).ToList(),
        };

        var symbols = new SymbolTable(patched.Name);
        symbols.Register(patched);

        var d = Assert.Single(NumericNarrowingAnalyzer.Analyze(patched, symbols));
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
    }

    // --- Silence corpus: TRULIC2076 is band-2, so an over-fire is unsuppressable

    [Fact]
    public void Silence_DivisionIntoADecimalSlotOnAProofRow_IsAccepted()
    {
        Assert.Empty(Analyze("""
            module Test.Narrow
            pure Half(x: Decimal): Decimal
              proof "half is at or below x" forall (x: Decimal) where x >= 0.0 {
                (x / 2) <= x
              }
            { return x / 2; }
            """));
    }

    [Fact]
    public void Silence_DecoratedDivisionIntoAnIntegerSlotOnAProofRow_IsAccepted()
    {
        // `rounded Floor to 0` IS the explicit narrowing the diagnostic asks
        // for; firing on the fix would leave the author no legal spelling.
        Assert.Empty(Analyze("""
            module Test.Narrow
            pure Twice(n: Integer): Integer
              proof "twice is at or above n" forall (n: Integer) where n >= 0 {
                (n / 1 rounded Floor to 0) >= n
              }
            { return n + n; }
            """));
    }

    [Fact]
    public void Silence_IntegerOnlyArithmeticIntoAnIntegerSlotOnAProofRow_IsAccepted()
    {
        Assert.Empty(Analyze("""
            module Test.Narrow
            pure Twice(n: Integer): Integer
              proof "twice is at or above n" forall (n: Integer) where n >= 0 {
                (n + 1 - 1) >= n
              }
            { return n + n; }
            """));
    }

    [Fact]
    public void Silence_DivisionInAWhereClauseOverDecimalBindings_IsAccepted()
    {
        Assert.Empty(Analyze("""
            module Test.Narrow
            pure Scale(x: Decimal): Decimal
              proof "scaling keeps the sign" forall (x: Decimal) where x / 2 >= 0.0 {
                (x) >= 0.0
              }
            { return x * 2; }
            """));
    }

    [Fact]
    public void Silence_IntegerForallBindingWithNoDivision_IsAccepted()
    {
        Assert.Empty(Analyze("""
            module Test.Narrow
            pure Twice(n: Integer): Integer
              proof "twice is at or above n" forall (n: Integer) where n >= 0 {
                (n) >= n
              }
              conjecture "twice is monotone" forall (n: Integer) where n >= 0 {
                (n) >= 0
              }
            { return n + n; }
            """));
    }

    [Fact]
    public void Silence_DivisionAsADecimalCallArgumentOnAProofRow_IsAccepted()
    {
        // The call argument lands in a Decimal parameter — a widening, not a
        // narrowing — on the surface the check newly reaches.
        Assert.Empty(Analyze("""
            module Test.Narrow
            pure Wrap(x: Decimal): Decimal { return x; }
            pure Twice(n: Integer): Integer
              proof "twice is at or above n" forall (n: Integer) where Wrap(n / 1) >= 0.0 {
                (n) >= n
              }
            { return n + n; }
            """));
    }
}
