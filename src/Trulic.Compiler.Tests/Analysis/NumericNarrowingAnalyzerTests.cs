using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.Syntax;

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
    public void UntargetedAliasAndBaseLists_RequireADirectListType()
    {
        var diagnostics = Analyze("""
            module Test.ListTargets
            type Quantity: Integer

            pure AliasFirst(q: Quantity): Option<Quantity> {
              return [q, 1].last;
            }
            pure BaseFirst(q: Quantity): Option<Quantity> {
              return [1, q].last;
            }
            """);

        Assert.Collection(
            diagnostics,
            first => AssertListTargetDiagnostic(first, 5, 6, "Quantity", "Integer"),
            second => AssertListTargetDiagnostic(second, 8, 6, "Integer", "Quantity"));
    }

    [Fact]
    public void DirectListTargets_SelectAliasValidationOrBaseUnwrapping()
    {
        Assert.Empty(Analyze("""
            module Test.ListTargets
            type Quantity: Integer

            pure Alias(q: Quantity): Option<Quantity> {
              let values: List<Quantity> = [1, q];
              return values.last;
            }
            pure Base(q: Quantity): Integer {
              let values: List<Integer> = [1, q];
              return values[1];
            }
            """));
    }

    [Fact]
    public void DirectReturnArgumentAndFieldTargets_SelectTheElementType()
    {
        Assert.Empty(Analyze("""
            module Test.ListTargets
            type Quantity: Integer
            shape Box { Values: List<Quantity> }

            pure Keep(values: List<Quantity>): List<Quantity> { return values; }
            pure Return(q: Quantity): List<Quantity> { return [1, q]; }
            pure Argument(q: Quantity): List<Quantity> { return Keep([1, q]); }
            pure Field(q: Quantity): Box { return Box { Values: [1, q] }; }
            """));
    }

    [Fact]
    public void ListComposition_DeclinesUnknownAndRequiresTargetsForOtherKnownConflicts()
    {
        var diagnostics = Analyze("""
            module Test.ListTargets
            type First: Integer
            type Second: Integer

            pure Siblings(first: First, second: Second): Option<First> {
              return [first, second].last;
            }
            pure Nested(whole: Integer, part: Decimal): Option<List<Integer>> {
              return [[whole], [part]].last;
            }
            pure Incompatible(): Option<Integer> {
              return [1, "s"].last;
            }
            pure Unknown(value: First): Option<First> {
              return [missing, value].last;
            }
            pure Homogeneous(left: First, right: First): Option<First> {
              return [left, right].last;
            }
            """);

        Assert.Collection(
            diagnostics,
            first => AssertListCompatibilityDiagnostic(first, 6, 15, "First", "Second"),
            second => AssertListCompatibilityDiagnostic(
                second, 9, 17, "List<Integer>", "List<Decimal>"),
            third => AssertListCompatibilityDiagnostic(third, 12, 8, "Integer", "String"));
    }

    private static void AssertListTargetDiagnostic(
        Diagnostic diagnostic, int line, int length, string first, string second)
    {
        Assert.Equal(DiagnosticCodes.ListLiteralNeedsElementType, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            $"List literal mixes `{first}` and `{second}`. Add a direct `List<{first}>` or `List<{second}>` type annotation.",
            diagnostic.Message);
        Assert.Equal(line, diagnostic.Location.Line);
        Assert.Equal(10, diagnostic.Location.Column);
        Assert.Equal(length, diagnostic.Length);
    }

    private static void AssertListCompatibilityDiagnostic(
        Diagnostic diagnostic, int line, int length, string first, string second)
    {
        Assert.Equal(DiagnosticCodes.ListLiteralNeedsElementType, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            $"List literal mixes `{first}` and `{second}`. Make the elements compatible or add a compatible direct `List<T>` type annotation.",
            diagnostic.Message);
        Assert.Equal(line, diagnostic.Location.Line);
        Assert.Equal(10, diagnostic.Location.Column);
        Assert.Equal(length, diagnostic.Length);
    }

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

    // --- Completeness gaps ----------------------------------------------------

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
    /// guard refuses the same program at discharge, so what this rule moves is
    /// WHERE the author learns of it — the analyzer that owns narrowing, not a
    /// proof refusal — and not whether the claim is sound.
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
        // The row's tuple binds positionally, so the author never wrote the
        // call: the message has to say which slot required it.
        Assert.Contains("parameter 'n' of function 'Twice'", d.Message);
        // The exact division, not merely a populated location: line 4 is the
        // row, column 6 is the `n` of `(n / 1)`.
        Assert.Equal(4, d.Location.Line);
        Assert.Equal(6, d.Location.Column);
    }

    /// <summary>
    /// The remedy has to be reachable. `rounded … to 0` is the language's only
    /// explicit integer narrowing and it fixes an executable slot. On a proof,
    /// `ProofRefusalPredicate` accepts only `ExactIntegerDivision`'s narrow
    /// shape, so generic advice cannot promise a proof. The encoder's own
    /// refusal is held to the same line one tier down by
    /// `SlotObligationTests.TheRefusal_DoesNotPromiseAnOutcomeTheEngineCannotReach`.
    /// </summary>
    [Theory]
    [MemberData(nameof(SurfaceLandingSiteCells))]
    public void OnAClaimSurface_TheRemedyMatchesItsDischargeTier(
        RowSurface surface, NarrowingLandingSite site, BindingAnnotation annotation)
    {
        var narrowing = BuildCell(surface, site, narrowing: true, annotation);
        if (narrowing is null)
            return; // the inexpressible cells, named by the grid above

        if (TheConjectureTierDeclines(surface, site, annotation))
        {
            // No diagnostic, so no remedy to word. The sibling theory holds
            // that this is the tier declining rather than the fixture failing.
            Assert.Empty(Analyze(narrowing));
            return;
        }

        var help = Assert.Single(Analyze(narrowing)).Help ?? "";

        if (surface == RowSurface.VerifyRow)
        {
            // A `verify` row is EXECUTED, not discharged, so the rounded
            // remedy is honest there — and this is the half that proves the
            // claim wording is not simply the wording everywhere.
            Assert.Contains("rounded Floor to 0", help);
            return;
        }

        if (surface is RowSurface.ConjectureRow or RowSurface.ConjectureWhere)
        {
            // A conjecture is SAMPLED, not discharged. Naming the solver here
            // would be false, and offering "state it as a `conjecture`" to the
            // author of a conjecture is circular — it is the one remedy that
            // cannot help on this surface.
            Assert.DoesNotContain("SMT", help, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("as a `conjecture`", help, StringComparison.Ordinal);
            Assert.Contains("sampled", help, StringComparison.Ordinal);
            Assert.Contains("rounded Floor to 0", help, StringComparison.Ordinal);
            return;
        }

        // A proof IS SMT-discharged, and downgrading to a conjecture is a real
        // escape hatch there.
        Assert.DoesNotContain("rounded", help, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SMT", help, StringComparison.Ordinal);
        Assert.Contains("conjecture", help, StringComparison.Ordinal);
        Assert.Contains("ADR-0009", help, StringComparison.Ordinal);
    }

    /// <summary>
    /// The two claim tiers must not share a sentence. A single help text can
    /// satisfy every per-surface assertion above only by saying nothing
    /// specific, so this pins that the two are actually different strings.
    /// </summary>
    [Fact]
    public void TheProofAndConjectureRemedies_AreNotTheSameSentence()
    {
        static string HelpOn(RowSurface surface) =>
            Assert.Single(Analyze(BuildCell(surface, NarrowingLandingSite.ImplicitInputTuple,
                narrowing: true, BindingAnnotation.Spelled)!)).Help ?? "";

        Assert.NotEqual(HelpOn(RowSurface.ProofRow), HelpOn(RowSurface.ConjectureRow));
    }

    [Fact]
    public void OnAnExecutableSlot_TheRemedyIsDecoratedDivision()
    {
        var d = Assert.Single(Analyze("""
            module Test.Narrow
            pure Div(a: Integer): Integer
            { return a / 2; }
            """));

        Assert.Contains("rounded Floor to 0", d.Help ?? "");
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
        /// parameter, in the row BODY or the <c>where</c> filter.</summary>
        IntegerCallArgument,

        /// <summary>The same call, in the row's EXPECTATION. A row has two
        /// halves and only one of them was crossed: the expectation is lowered
        /// by a different <c>ManifestEmitter</c> path than the inputs, so it is
        /// its own landing site.</summary>
        IntegerCallArgumentInTheExpectation,

        /// <summary>An integer payload slot named by a destructuring pattern
        /// inside the row. A pattern is a typed slot like any other, and it is
        /// reached by a different owner (<c>Binding/PatternSlots</c>) than every
        /// site above, so a surface can walk its values and still miss it.
        /// </summary>
        IntegerPatternPosition,
    }

    /// <summary>
    /// How a name a claim row USES got into the claim's scope.
    /// <para>
    /// On the PROOF surface all three spellings describe one program:
    /// <c>SmtEncoder.DischargeInternal</c> binds the quantifier first and then
    /// introduces every parameter the bindings did not claim, and an untyped
    /// binding takes its same-named parameter's type
    /// (<c>SmtEncoder.ResolveBindingType</c>). So a proof cell that behaves
    /// differently across this axis makes <c>compile check</c> depend on how the
    /// author wrote the quantifier rather than on what is proved.
    /// </para>
    /// <para>
    /// On the CONJECTURE surface they do not, and that is the tier speaking
    /// rather than a gap: <c>ConjectureSampler</c> draws its assignment from the
    /// bindings alone (§6.10), so an unquantified parameter is
    /// <c>unbound</c> at discharge and the claim scope declines to type it.
    /// <see cref="TheConjectureTierDeclines"/> derives those cells.
    /// </para>
    /// </summary>
    public enum BindingAnnotation
    {
        /// <summary><c>forall (n: Integer, s: Signal)</c>.</summary>
        Spelled,

        /// <summary><c>forall (n, s)</c>, each inheriting its parameter's
        /// type.</summary>
        Inherited,

        /// <summary><c>forall (n)</c> — the row still references <c>s</c>, which
        /// the claim never quantified.</summary>
        Unquantified,
    }

    /// <summary>
    /// The cells the CONJECTURE tier declines, derived from the axes rather
    /// than listed. A conjecture is sampled within each binding's domain
    /// (§6.10), so a name it never quantified has no domain to draw from —
    /// <c>ConjectureSampler</c> reports <c>unbound</c> — and the claim scope
    /// does not type what the tier cannot bind. The only landing site whose
    /// typing reads that scope is the pattern SUBJECT: every other site binds
    /// positionally into a declared slot.
    /// <c>ClaimScopeTierAgreementTests</c> (verification tests) derives both
    /// sides of that correspondence, so teaching the sampler parameter
    /// semantics reddens there before it reaches here.
    /// </summary>
    private static bool TheConjectureTierDeclines(
        RowSurface surface, NarrowingLandingSite site, BindingAnnotation annotation) =>
        surface is RowSurface.ConjectureRow or RowSurface.ConjectureWhere
        && annotation == BindingAnnotation.Unquantified
        && site == NarrowingLandingSite.IntegerPatternPosition;

    /// <summary>The proof cell this conjecture cell mirrors — the same fixture
    /// under the tier that DOES bind an unquantified parameter.</summary>
    private static RowSurface ProofMirrorOf(RowSurface surface) =>
        surface == RowSurface.ConjectureWhere ? RowSurface.ProofWhere : RowSurface.ProofRow;

    /// <summary>The full cross product, derived from the two enums rather than
    /// hand-listed, so a new surface crosses every landing site the day it is
    /// added.</summary>
    public static TheoryData<RowSurface, NarrowingLandingSite, BindingAnnotation>
        SurfaceLandingSiteCells()
    {
        var data = new TheoryData<RowSurface, NarrowingLandingSite, BindingAnnotation>();
        foreach (RowSurface surface in Enum.GetValues<RowSurface>())
            foreach (NarrowingLandingSite site in Enum.GetValues<NarrowingLandingSite>())
                foreach (BindingAnnotation annotation in Enum.GetValues<BindingAnnotation>())
                    data.Add(surface, site, annotation);
        return data;
    }

    /// <summary>
    /// Builds the grid cell's module. <paramref name="narrowing"/> switches the
    /// slot's value between the surface's own in-scope integer expression and
    /// that expression divided by one — the same value, on a Decimal. Returns
    /// null for a cell no source can spell.
    /// </summary>
    private static string? BuildCell(
        RowSurface surface, NarrowingLandingSite site, bool narrowing,
        BindingAnnotation annotation)
    {
        // A `verify` row has no quantifier, so there is no binding to annotate,
        // inherit or omit and the axis has one cell there rather than three.
        if (surface == RowSurface.VerifyRow && annotation != BindingAnnotation.Spelled)
            return null;

        // A `verify` row supplies concrete inputs; a quantified row and its
        // filter range over the `forall` binding.
        var value = surface == RowSurface.VerifyRow ? "4" : "n";
        var slot = narrowing ? $"{value} / 1" : value;
        var call = $"Sink({slot})";

        // A pattern position holds a LITERAL, not the binding, so its value does
        // not vary with the surface.
        var pat = narrowing ? "4 / 1" : "4";
        var bind = annotation switch
        {
            BindingAnnotation.Spelled => "n: Integer, s: Signal",
            BindingAnnotation.Inherited => "n, s",
            _ => "n",
        };

        // The pattern's subject is where the claim's scope is load-bearing: a
        // `verify` row carries no scope, so its subject must type itself, while
        // a claim row names `s` and the scope answers for it — whether `s` was
        // quantified or only inherited from the enclosing signature.
        var subject = surface == RowSurface.VerifyRow ? "Signal.Ready(4)" : "s";

        // The implicit input tuple is a call of the enclosing function, so it
        // carries one element per parameter.
        string Tuple(string first) =>
            surface == RowSurface.VerifyRow ? $"({first}, Signal.Idle)" : $"({first}, s)";

        var spec = (surface, site) switch
        {
            (RowSurface.VerifyRow, NarrowingLandingSite.ImplicitInputTuple) =>
                $$"""verify "row" { {{Tuple(slot)}} == 8 }""",
            (RowSurface.VerifyRow, NarrowingLandingSite.IntegerCallArgument) =>
                $$"""verify "row" { {{Tuple(call)}} == 8 }""",

            (RowSurface.ProofRow, NarrowingLandingSite.ImplicitInputTuple) =>
                $$"""proof "row" forall ({{bind}}) where n >= 0 { {{Tuple(slot)}} >= n }""",
            (RowSurface.ProofRow, NarrowingLandingSite.IntegerCallArgument) =>
                $$"""proof "row" forall ({{bind}}) where n >= 0 { {{Tuple(call)}} >= n }""",
            (RowSurface.ProofWhere, NarrowingLandingSite.IntegerCallArgument) =>
                $$"""proof "row" forall ({{bind}}) where {{call}} >= 0 { {{Tuple("n")}} >= n }""",

            (RowSurface.ConjectureRow, NarrowingLandingSite.ImplicitInputTuple) =>
                $$"""conjecture "row" forall ({{bind}}) where n >= 0 { {{Tuple(slot)}} >= n }""",
            (RowSurface.ConjectureRow, NarrowingLandingSite.IntegerCallArgument) =>
                $$"""conjecture "row" forall ({{bind}}) where n >= 0 { {{Tuple(call)}} >= n }""",
            (RowSurface.ConjectureWhere, NarrowingLandingSite.IntegerCallArgument) =>
                $$"""conjecture "row" forall ({{bind}}) where {{call}} >= 0 { {{Tuple("n")}} >= n }""",

            (RowSurface.VerifyRow, NarrowingLandingSite.IntegerCallArgumentInTheExpectation) =>
                $$"""verify "row" { {{Tuple("4")}} == {{call}} }""",
            (RowSurface.ProofRow, NarrowingLandingSite.IntegerCallArgumentInTheExpectation) =>
                $$"""proof "row" forall ({{bind}}) where n >= 0 { {{Tuple("n")}} == {{call}} }""",
            (RowSurface.ConjectureRow, NarrowingLandingSite.IntegerCallArgumentInTheExpectation) =>
                $$"""conjecture "row" forall ({{bind}}) where n >= 0 { {{Tuple("n")}} == {{call}} }""",

            (RowSurface.VerifyRow, NarrowingLandingSite.IntegerPatternPosition) =>
                $$"""verify "row" { {{Tuple("4")}} == {{Match(subject, pat)}} }""",
            (RowSurface.ProofRow, NarrowingLandingSite.IntegerPatternPosition) =>
                $$"""proof "row" forall ({{bind}}) where n >= 0 { {{Tuple(Match(subject, pat))}} >= n }""",
            (RowSurface.ProofWhere, NarrowingLandingSite.IntegerPatternPosition) =>
                $$"""proof "row" forall ({{bind}}) where {{Match(subject, pat)}} >= 0 { {{Tuple("n")}} >= n }""",
            (RowSurface.ConjectureRow, NarrowingLandingSite.IntegerPatternPosition) =>
                $$"""conjecture "row" forall ({{bind}}) where n >= 0 { {{Tuple(Match(subject, pat))}} >= n }""",
            (RowSurface.ConjectureWhere, NarrowingLandingSite.IntegerPatternPosition) =>
                $$"""conjecture "row" forall ({{bind}}) where {{Match(subject, pat)}} >= 0 { {{Tuple("n")}} >= n }""",

            _ => null,
        };

        return spec is null
            ? null
            : $$"""
                module Test.Narrow
                union Signal {
                  Idle
                  Ready(Amount: Integer)
                }
                pure Sink(k: Integer): Integer { return k; }
                pure Twice(n: Integer, s: Signal): Integer
                  {{spec}}
                {
                  return n + (match s {
                    Ready(v) => v
                    _ => 0
                  });
                }
                """;

    }

    /// <summary>A match over <paramref name="subject"/> whose one payload
    /// position is <paramref name="payload"/> — the pattern-door fixture,
    /// written once so every surface's cell differs only in where it sits and
    /// in what types its subject.</summary>
    private static string Match(string subject, string payload) =>
        $$"""
        (match {{subject}} {
              Ready({{payload}}) => 1
              _ => 0
            })
        """.Trim();

    /// <summary>
    /// Clean is the default: every cell of the surface × landing-site grid must
    /// stay silent on the integer spelling, and report exactly one TRULIC2076
    /// on the same slot written as a division. Both halves are asserted for
    /// every cell, so a surface that only half-works fails.
    /// </summary>
    [Theory]
    [MemberData(nameof(SurfaceLandingSiteCells))]
    public void EverySpecificationSurfaceAndLandingSite_ReportsTheNarrowing_AndIsOtherwiseSilent(
        RowSurface surface, NarrowingLandingSite site, BindingAnnotation annotation)
    {
        var narrowing = BuildCell(surface, site, narrowing: true, annotation);
        if (narrowing is null)
        {
            // Two gaps, and only two. A `verify` row has no quantifier, so the
            // annotation axis has nothing to vary. A `where` filter is a bare
            // Boolean expression: no subject application, so no implicit input
            // tuple and no expectation. Any other gap is a missing fixture, and
            // a new surface with none fails here.
            if (surface == RowSurface.VerifyRow)
            {
                Assert.NotEqual(BindingAnnotation.Spelled, annotation);
                return;
            }

            Assert.True(
                surface is RowSurface.ProofWhere or RowSurface.ConjectureWhere,
                $"no fixture for {surface} / {site} — add one, or say why the cell cannot be spelled");
            Assert.True(
                site is NarrowingLandingSite.ImplicitInputTuple
                    or NarrowingLandingSite.IntegerCallArgumentInTheExpectation,
                $"no fixture for {surface} / {site} — add one, or say why the cell cannot be spelled");
            return;
        }

        Assert.Empty(Analyze(BuildCell(surface, site, narrowing: false, annotation)!));

        if (TheConjectureTierDeclines(surface, site, annotation))
        {
            // The decline, stated as a TRUE claim rather than an absence: the
            // identical fixture on the PROOF surface still reports, so what is
            // silent here is the tier and not the fixture.
            Assert.Empty(Analyze(narrowing));
            Assert.Equal(
                DiagnosticCodes.DivisionResultRequiresExplicitRounding,
                Assert.Single(Analyze(
                    BuildCell(ProofMirrorOf(surface), site, narrowing: true, annotation)!)).Code);
            return;
        }

        var d = Assert.Single(Analyze(narrowing));
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("'Integer'", d.Message);
        Assert.True(d.Location.Line > 0 && d.Location.Column > 0, "location should be populated");
    }

    /// <summary>
    /// Seeding the claim's scope from the enclosing parameters must not let a
    /// parameter answer for a name the quantifier rebound. The two unions differ
    /// only in their payload type, so the position is legal under the binding's
    /// union and a narrowing under the parameter's — the assertion is which
    /// declaration typed it, not whether anything fired.
    /// <c>probes/839-a-forall-binding-shadows-its-parameter</c> pins the other
    /// direction, where only the binding can produce the refusal.
    /// </summary>
    [Theory]
    [InlineData("Loose", 0)]
    [InlineData("Signal", 1)]
    public void AForallBindingShadowingAParameter_TypesThePosition(
        string quantifiedAs, int expected)
    {
        var diagnostics = Analyze($$"""
            module Test.Narrow
            union Signal {
              Idle
              Ready(Amount: Integer)
            }
            union Loose {
              Idle
              Ready(Amount: Decimal)
            }
            pure Rate(s: Signal, n: Integer): Integer
              proof "row" forall (s: {{quantifiedAs}}, n) {
                (Signal.Idle, n) >= (match s {
                  Ready(4 / 2) => n
                  _ => 0
                })
              }
            { return n; }
            """);

        Assert.Equal(expected, diagnostics.Count);
    }

    // --- Both directions of riding the shared expression walk ------------------

    /// <summary>
    /// The lowered positions this suite has MEASURED the analyzer reaching.
    /// <para>
    /// It is not derived, and it does not claim to be the whole surface — a
    /// hand-written list cannot make that claim. What it is for is the other
    /// direction: the walk
    /// rides a shared enumeration, so a change to that enumeration silently
    /// moves every position at once, and each value here is a position that
    /// must not stop being reached. The completeness question belongs to
    /// <c>BindingWalkConvergenceTests</c>, which asks it of the emitters' IL.
    /// </para>
    /// </summary>
    public enum WalkedPosition
    {
        FunctionBody,
        ExampleValue,
        TransitionArrowCheck,
        TransitionArrowTarget,
        TransitionWithUpdate,
        ProjectionInit,
        ProjectionHandler,
        ProjectionVerifyRow,
        TransitionVerifyRow,
        FunctionCheckCondition,
        FunctionCheckRejectsPayload,
        TypeAliasCheckCondition,
        ShapeCheckCondition,
        ShapeCheckRejectsPayload,
        VerifyRowExpectation,
        ProofRowExpectation,
        FieldTagArgument,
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

        WalkedPosition.TransitionVerifyRow => $$"""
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
              example Start {
                Id: "11111111-1111-1111-1111-111111111111"
                Status: St.Draft
                Count: 0
              }
              transitions on Status {
                Go(n: Integer) {
                  Draft => Done
                    with { Count: n }
                }

                verify "go" { Go(Ent.Start, 6 / 2) is { Count: 3 } }
              }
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

        WalkedPosition.FunctionCheckRejectsPayload => $$"""
            module Test.Narrow
            error E { Bad(Amount: Integer) }
            {{SinkDecl}}
            pure F(a: Integer): Integer
              rejects E
              check a > 0 rejects E.Bad(Sink(a / 2))
            { return a; }
            """,

        WalkedPosition.ShapeCheckRejectsPayload => $$"""
            module Test.Narrow
            error E { Bad(Amount: Integer) }
            {{SinkDecl}}
            shape S {
              Count: Integer
              check Count > 0 rejects E.Bad(Sink(Count / 2))
            }
            """,

        WalkedPosition.VerifyRowExpectation => $$"""
            module Test.Narrow
            {{SinkDecl}}
            pure Twice(n: Integer): Integer
              verify "row" { (4) == Sink(6 / 2) }
            { return n + n; }
            """,

        WalkedPosition.ProofRowExpectation => $$"""
            module Test.Narrow
            {{SinkDecl}}
            pure Twice(n: Integer): Integer
              proof "row" forall (n: Integer) { (n) == Sink(n / 1) }
            { return n + n; }
            """,

        WalkedPosition.ProjectionVerifyRow => $$"""
            module Test.Narrow
            {{SinkDecl}}
            union Ev {
              Bumped(Amount: Integer)
            }
            shape Tally { Count: Integer }
            projection Tally handles Ev {
              init { Count: 0 }
              when Bumped(evt) { return state with { Count: state.Count + evt.Amount }; }

              verify "sums" { [Ev.Bumped { Amount: Sink(6 / 2) }] is { Count: 3 } }
            }
            """,

        _ => throw new ArgumentOutOfRangeException(nameof(position)),
    };

    /// <summary>
    /// Every measured position still reports a narrowing. Riding a shared
    /// expression walk decides what is visited in both directions at once, so
    /// a position dropping out is as much a defect as one never reached.
    /// </summary>
    [Theory]
    [MemberData(nameof(WalkedPositions))]
    public void EveryWalkedPosition_ReportsANarrowing(WalkedPosition position)
    {
        var d = Assert.Single(Analyze(PositionFixture(position)));
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("'Integer'", d.Message);
    }

    /// <summary>
    /// A transition row's slot belongs to the ENTRY, not to the entity whose
    /// block holds it: `Order` declares no `amount`, so an author who greps the
    /// message for it finds nothing. The sibling rule
    /// (<c>TypeChecker.CheckVerifyRowInputs</c>) already words it this way.
    /// </summary>
    [Fact]
    public void ATransitionRowMessage_NamesTheEntry_NotTheEntity()
    {
        var d = Assert.Single(Analyze(EntryFixture(EntryResolution.Unambiguous)));

        Assert.Contains("parameter 'next' of transition 'Go'", d.Message);
        Assert.DoesNotContain("of 'Doc'", d.Message);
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

    // --- Pattern edges are binders, not call sites ----------------------------

    /// <summary>A position holding a PATTERN, on each of the routes the walk
    /// reaches one: the two pattern-bearing node kinds, crossed with an emitted
    /// and an unemitted surface.</summary>
    public enum PatternPosition
    {
        MatchArmInAFunctionBody,
        TableRowInAFunctionBody,
        MatchArmInAProofRow,
        MatchArmInAWhereClause,
    }

    /// <summary>
    /// `Ready` names a variant AND a function. A pattern is syntactically a
    /// call, so a walk that descends into one resolves `Ready(…)` to the
    /// FUNCTION and checks the pattern against its `Integer` parameter. The
    /// variant's payload is `Decimal`, so every pattern below is well-typed and
    /// every module lowers to compiling C# — any fire is read off the wrong
    /// declaration. `probes/839-pattern-edge-in-the-value-site-walk` holds the
    /// same programs through the full pipeline.
    /// </summary>
    private const string PatternPreamble = """
        union Signal {
          Idle
          Ready(Amount: Decimal)
        }
        pure Ready(k: Integer): Integer { return k; }
        """;

    private static string PatternFixture(PatternPosition position) => position switch
    {
        PatternPosition.MatchArmInAFunctionBody => $$"""
            module Test.Narrow
            {{PatternPreamble}}
            pure Classify(s: Signal): Integer
            {
              return match s {
                Ready(4 / 2) => 1
                _ => 0
              };
            }
            """,

        PatternPosition.TableRowInAFunctionBody => $$"""
            module Test.Narrow
            {{PatternPreamble}}
            pure Grade(s: Signal): Integer
            {
              return table (s) {
                (Ready(4 / 2)) => 1
                (_) => 0
              };
            }
            """,

        PatternPosition.MatchArmInAProofRow => $$"""
            module Test.Narrow
            {{PatternPreamble}}
            pure Classify(s: Signal): Integer
              proof "classify is non-negative" forall (s: Signal) {
                (s) >= match s { Ready(4 / 2) => 0
                  _ => 0 }
              }
            { return 0; }
            """,

        PatternPosition.MatchArmInAWhereClause => $$"""
            module Test.Narrow
            {{PatternPreamble}}
            pure Classify(s: Signal): Integer
              proof "classify is non-negative" forall (s: Signal)
                where (match s { Ready(4 / 2) => 0
                  _ => 0 }) == 0 {
                (s) >= 0
              }
            { return 0; }
            """,

        _ => throw new ArgumentOutOfRangeException(nameof(position)),
    };

    public static TheoryData<PatternPosition> PatternPositions()
    {
        var data = new TheoryData<PatternPosition>();
        foreach (PatternPosition p in Enum.GetValues<PatternPosition>())
            data.Add(p);
        return data;
    }

    /// <summary>
    /// A pattern's positions are typed from the SUBJECT, never from the head's
    /// name. Descending into one turned a same-named function's parameter into
    /// the required type of a pattern and reported a non-overridable TRULIC2076
    /// against legal code — on a function body before this rule ever reached the
    /// specification surfaces, and on a `proof` row and a `where` filter after.
    /// </summary>
    [Theory]
    [MemberData(nameof(PatternPositions))]
    public void APatternHead_IsNeverResolvedByName(PatternPosition position)
    {
        Assert.Empty(Analyze(PatternFixture(position)));
    }

    /// <summary>
    /// The behavioural pins above can only fail for a pattern shape someone
    /// thought of. This one fails for any of them: the value-site recursion
    /// must ride <c>EvaluatedChildren</c>, read out of its IL. Both directions
    /// are asserted — riding the evaluated walk, and NOT riding the raw one —
    /// because a walk that called both would satisfy either half alone.
    /// </summary>
    [Fact]
    public void TheValueSiteWalk_RidesTheEvaluatedChildWalk_NotTheRawOne()
    {
        var walk = typeof(NumericNarrowingAnalyzer).GetMethod(
            "WalkValueSites", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(walk);

        var called = MethodIl.Callees(walk!).Select(m => m.Name).ToHashSet(StringComparer.Ordinal);

        Assert.Contains("EvaluatedChildren", called);
        Assert.DoesNotContain("Children", called);
    }

    // --- Pattern SPELLING is its own axis --------------------------------------

    /// <summary>
    /// The two spellings a destructuring pattern has (ADR-0013): positional at
    /// payload arity ≤ 1, and the named-record form, which is required at arity
    /// ≥ 2 and legal at any arity.
    /// <para>
    /// They are separate arms of <c>PatternSlots.Collect</c> — a
    /// <see cref="CallExpr"/> and a <see cref="ConstructExpr"/> — reaching
    /// different payload lookups and producing different slot designators. A
    /// grid that exercises only the positional arm can have the named-record
    /// arm deleted outright and stay green, which is exactly what a check of
    /// this door was measured to allow.
    /// </para>
    /// </summary>
    public enum PatternSpelling
    {
        /// <summary><c>Ready(4 / 2)</c>.</summary>
        Positional,

        /// <summary><c>Ready { Amount: 4 / 2 }</c>.</summary>
        NamedRecord,
    }

    public static TheoryData<PatternSpelling, bool> PatternSpellingCells()
    {
        var data = new TheoryData<PatternSpelling, bool>();
        foreach (PatternSpelling spelling in Enum.GetValues<PatternSpelling>())
            foreach (var narrowing in new[] { true, false })
                data.Add(spelling, narrowing);
        return data;
    }

    /// <summary>
    /// Both spellings bind into the same declared payload slot, so both report
    /// the narrowing and both stay silent when the slot accepts the value. The
    /// designator differs — a positional position is named by its INDEX and a
    /// named-record position by its FIELD — and that is asserted here, because
    /// it is the only thing distinguishing which arm actually ran.
    /// </summary>
    [Theory]
    [MemberData(nameof(PatternSpellingCells))]
    public void BothPatternSpellings_ReportTheNarrowing_AndAreSilentOnADecimalSlot(
        PatternSpelling spelling, bool narrowing)
    {
        var slot = narrowing ? "Integer" : "Decimal";
        var value = narrowing ? "4 / 2" : "4.0 / 2";
        var pattern = spelling == PatternSpelling.Positional
            ? $"Ready({value})"
            : $"Ready {{ Amount: {value} }}";

        var diags = Analyze($$"""
            module Test.Narrow
            union Signal {
              Idle
              Ready(Amount: {{slot}})
            }
            pure F(s: Signal): Integer
            {
              let t: Signal = s;
              return match t {
                {{pattern}} => 1
                _ => 0
              };
            }
            """);

        if (!narrowing)
        {
            Assert.Empty(diags);
            return;
        }

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains(
            spelling == PatternSpelling.Positional ? "'Ready(1)'" : "'Ready.Amount'",
            d.Message,
            StringComparison.Ordinal);
    }

    // --- The six doors one syntax opens (ADR-0030) ----------------------------

    /// <summary>
    /// The positions that share ONE syntax (ADR-0030). A head followed by
    /// parentheses or braces is any of these, so "is this node a call" is not a
    /// question about the node — it is a question about what the SPELLING
    /// names, and every door has to answer it from the declarations.
    /// </summary>
    public enum SyntaxDoor
    {
        FunctionCall,
        VariantConstruction,
        ErrorForm,
        RecordConstruction,
        PatternDestructuring,
        TransitionRowHead,
    }

    /// <summary>
    /// Where the door's declaration lives, and how the consumer reaches it.
    /// Every door resolves a SPELLING, and a spelling means what the consuming
    /// module's scope says it means — so the module axis is not a variation on
    /// the doors, it is the axis they are answered in. A grid that is entirely
    /// single-module cannot see an import alias, a selective import, or a type
    /// name the two scopes bind differently.
    /// </summary>
    public enum DeclarationSite
    {
        /// <summary>Declared in the consuming module.</summary>
        Local,

        /// <summary>Declared in a library the consumer imports wholesale.</summary>
        Imported,

        /// <summary>Imported under an <c>as</c> alias, so the spelling is
        /// qualified by a name the consumer chose.</summary>
        ImportedUnderAlias,

        /// <summary>Imported by a selective list, which is a visibility filter
        /// for functions exactly as for types.</summary>
        ImportedSelectively,
    }

    /// <summary>
    /// Each door, at each declaration site, twice: a NARROWING spelling that
    /// must be reported, and the same door over a slot that is not
    /// integer-typed, which must stay silent. Clean is the default — a door is
    /// silent unless its own fixture writes the narrowing into an integer slot.
    /// A door that only works when everything is local fails here.
    /// </summary>
    public static TheoryData<SyntaxDoor, DeclarationSite, bool> DoorCells()
    {
        var data = new TheoryData<SyntaxDoor, DeclarationSite, bool>();
        foreach (SyntaxDoor door in Enum.GetValues<SyntaxDoor>())
            foreach (DeclarationSite site in Enum.GetValues<DeclarationSite>())
                foreach (var narrowing in new[] { true, false })
                    data.Add(door, site, narrowing);
        return data;
    }

    /// <summary>
    /// A door's DECLARATIONS (the union, error, shape, entity or function whose
    /// slot is written into) and its USE (the expression that writes). Splitting
    /// them is what lets the declaration site vary: the same use text is read
    /// against a local declaration, an imported one, and one reached through an
    /// alias or a selective list.
    /// <para>
    /// <paramref name="narrowing"/> switches the slot between an integer one and
    /// a <c>Decimal</c> one; the division is written either way, so a cell that
    /// goes silent did so because the SLOT is not integer-typed, not because
    /// the door is unwalked.
    /// </para>
    /// </summary>
    private static (string Declarations, string Use)? DoorParts(SyntaxDoor door, bool narrowing)
    {
        var slot = narrowing ? "Integer" : "Decimal";
        var lit = narrowing ? "2" : "2.0";

        return door switch
        {
            SyntaxDoor.FunctionCall => (
                $$"""pure Sink(k: {{slot}}): {{slot}} { return k; }""",
                """pure F(a: Integer): Decimal { return {Q}Sink(a / 2) + 0.0; }"""),

            SyntaxDoor.VariantConstruction => (
                $$"""
                union Signal {
                  Idle
                  Ready(Amount: {{slot}})
                }
                """,
                """pure F(a: Integer): Signal { return Signal.Ready(a / 2); }"""),

            SyntaxDoor.ErrorForm => (
                $$"""error E { Bad(Amount: {{slot}}) }""",
                """
                pure F(a: Integer): Integer
                  rejects E
                  check a > 0 rejects E.Bad(a / 2)
                { return a; }
                """),

            SyntaxDoor.RecordConstruction => (
                $$"""shape Box { Size: {{slot}} }""",
                """pure F(a: Integer): Box { return Box { Size: a / 2 }; }"""),

            SyntaxDoor.PatternDestructuring => (
                $$"""
                union Signal {
                  Idle
                  Ready(Amount: {{slot}})
                }
                """,
                $$"""
                pure F(s: Signal): Integer
                {
                  let t: Signal = s;
                  return match t {
                    Ready({{lit}} / 1) => 1
                    _ => 0
                  };
                }
                """),

            // A transition verify row lives INSIDE the block it exercises, so
            // its declaration and its use are one text. Nothing can be moved to
            // a library, which is why this door has no imported cells.
            SyntaxDoor.TransitionRowHead => (
                $$"""
                union St {
                  Start
                  Done
                }
                entity Doc {
                  Id: Uuid
                  Status: St
                  Amount: {{slot}}
                  example Start {
                    Id: "11111111-1111-1111-1111-111111111111"
                    Status: St.Start
                    Amount: {{lit}}
                  }
                  transitions on Status {
                    Go(next: {{slot}}) {
                      Start => Done
                        with { Amount: next }
                    }

                    verify "go" { Go(Doc.Start, 10 / 4) is { Amount: {{lit}} } }
                  }
                }
                """,
                ""),

            _ => null,
        };
    }

    /// <summary>The consumer module and the libraries it needs for one cell, or
    /// null where the cell cannot be spelled.</summary>
    private static (string Consumer, string[] Libraries)? DoorModules(
        SyntaxDoor door, DeclarationSite site, bool narrowing)
    {
        if (DoorParts(door, narrowing) is not { } parts)
            return null;

        // A door whose use is inseparable from its declaration has only a local
        // cell; there is nothing to import.
        if (parts.Use.Length == 0)
            return site == DeclarationSite.Local
                ? ($"module Test.Narrow\n{parts.Declarations}", [])
                : null;

        if (site == DeclarationSite.Local)
        {
            return ($"module Test.Narrow\n{parts.Declarations}\n{parts.Use.Replace("{Q}", "")}", []);
        }

        var library = $"module Test.Lib\n{parts.Declarations}";
        var import = site switch
        {
            DeclarationSite.Imported => "import Test.Lib",
            DeclarationSite.ImportedUnderAlias => "import Test.Lib as Lib",
            DeclarationSite.ImportedSelectively => $"import Test.Lib {{ {ImportedNames(door)} }}",
            _ => throw new ArgumentOutOfRangeException(nameof(site)),
        };

        // Under an alias the FUNCTION door is written through the alias, which
        // is the qualified spelling the call index keys separately. The other
        // doors qualify by their own declared type name, not by the module.
        var qualifier = site == DeclarationSite.ImportedUnderAlias && door == SyntaxDoor.FunctionCall
            ? "Lib."
            : "";

        return ($"module Test.Narrow\n{import}\n{parts.Use.Replace("{Q}", qualifier)}", [library]);
    }

    /// <summary>The names a selective import must list for a door to see its
    /// declaration — a selective list filters functions exactly as it filters
    /// types.</summary>
    private static string ImportedNames(SyntaxDoor door) => door switch
    {
        SyntaxDoor.FunctionCall => "Sink",
        SyntaxDoor.VariantConstruction or SyntaxDoor.PatternDestructuring => "Signal",
        SyntaxDoor.ErrorForm => "E",
        SyntaxDoor.RecordConstruction => "Box",
        _ => throw new ArgumentOutOfRangeException(nameof(door)),
    };

    /// <summary>
    /// Every door reports the narrowing, and every door is silent where the
    /// slot is not integer-typed. One resolver answers all six from the
    /// declarations, so a door that silently stops being asked fails here
    /// rather than becoming a false negative nobody sees.
    /// </summary>
    [Theory]
    [MemberData(nameof(DoorCells))]
    public void EverySyntaxDoor_ReportsANarrowing_AndIsSilentOnADecimalSlot(
        SyntaxDoor door, DeclarationSite site, bool narrowing)
    {
        if (DoorModules(door, site, narrowing) is not { } fixture)
        {
            // The only cells the grid drops: a transition verify row lives
            // inside the block it exercises, so nothing can be moved to a
            // library. Any other gap is a missing fixture, and a new door with
            // none fails here rather than vanishing.
            Assert.Equal(SyntaxDoor.TransitionRowHead, door);
            Assert.NotEqual(DeclarationSite.Local, site);
            return;
        }

        var diags = AnalyzeWith(fixture.Consumer, fixture.Libraries);

        if (!narrowing)
        {
            Assert.Empty(diags);
            return;
        }

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("'Integer'", d.Message);
        Assert.True(d.Location.Line > 0 && d.Location.Column > 0, "location should be populated");
    }

    // --- Identity across the two scopes --------------------------------------

    /// <summary>
    /// Whether a slot's declared type NAME still means the same declaration
    /// here as where the slot was written. Every door reads its slot type off a
    /// DECLARATION as a bare name and this module re-resolves it, so this is
    /// the axis every door that can reach a second module sits on.
    /// <para>
    /// It is a fact about ONE slot, which is what the last two values separate.
    /// A door answering it for the whole declaration is wrong in both
    /// directions at once: it either reports a narrowing the declaration never
    /// asked for, or discards the plain slots beside the drifting one.
    /// </para>
    /// </summary>
    public enum SlotIdentity
    {
        /// <summary>Neither slot is typed by a name the two scopes bind to
        /// different declarations.</summary>
        NeitherDrifts,

        /// <summary>The slot the division is written into is. The library's
        /// <c>Count</c> is <c>Decimal</c> and this module's is <c>Integer</c>,
        /// so a door re-resolving the name reports a non-overridable error on a
        /// program the library's declaration accepts;
        /// <c>probes/839-a-drifting-field-type-does-not-retype-the-slot</c>
        /// emit-compiles and verifies that program.</summary>
        TheWrittenSlotDrifts,

        /// <summary>The slot BESIDE it is, and the written one is plainly
        /// <c>Integer</c>. A signature-wide answer silences it — a false
        /// negative on a position the emitter has already committed to, which
        /// <c>probes/839-a-drifting-parameter-does-not-discard-its-siblings</c>
        /// pins end to end.</summary>
        ItsNeighbourDrifts,
    }

    /// <summary>
    /// How the author SPELLS the slot's owner. Identity is asked of the owner
    /// so the door can find where its slot type was written, and the owner
    /// reaches that question as a spelling — which a module-qualified form
    /// writes differently from a bare one while naming the same declaration.
    /// <para>
    /// The two must classify the same. A door that resolves the bare name and
    /// not the qualified one answers "same declaration" without comparing
    /// anything, which is a decline wearing an acceptance's clothes: measured,
    /// it made <c>Lib.Box { Size: a / 2 }</c> a non-overridable error on the
    /// program <c>Box { Size: a / 2 }</c> is accepted for.
    /// </para>
    /// </summary>
    public enum OwnerSpelling
    {
        /// <summary><c>Box { … }</c> — the declaration's own name.</summary>
        Bare,

        /// <summary><c>Lib.Box { … }</c> — qualified by a module spelling the
        /// import binds (<c>ImportBindings.QualifiersOf</c>).</summary>
        ModuleQualified,
    }

    /// <summary>Every door on the identity axis, in both owner spellings. Drift
    /// needs two scopes that bind one name differently, so the site is fixed at
    /// the selective import: a wholesale import brings the library's own alias
    /// in, and a local declaration has no second scope. The declaration-site
    /// axis above covers the rest.</summary>
    public static TheoryData<SyntaxDoor, SlotIdentity, OwnerSpelling> IdentityCells()
    {
        var data = new TheoryData<SyntaxDoor, SlotIdentity, OwnerSpelling>();
        foreach (SyntaxDoor door in Enum.GetValues<SyntaxDoor>())
            foreach (SlotIdentity identity in Enum.GetValues<SlotIdentity>())
                foreach (OwnerSpelling spelling in Enum.GetValues<OwnerSpelling>())
                    data.Add(door, identity, spelling);
        return data;
    }

    /// <summary>
    /// A door's declarations and use for one identity cell, or null where the
    /// cell cannot be spelled. <paramref name="written"/> types the slot the
    /// division lands in and <paramref name="neighbour"/> the one beside it; a
    /// door with only one slot returns null for a neighbour cell.
    /// </summary>
    private static (string Declarations, string Use)? IdentityParts(
        SyntaxDoor door, string written, string neighbour, bool neighbourDrifts) => door switch
    {
        SyntaxDoor.FunctionCall => (
            $$"""pure Sink(k: {{written}}, other: {{neighbour}}): Integer { return 0; }""",
            """pure F(a: Integer): Integer { return {Q}Sink(a / 2, 1.0); }"""),

        SyntaxDoor.RecordConstruction => (
            $$"""
            shape Box {
              Size: {{written}}
              Other: {{neighbour}}
            }
            """,
            """pure F(a: Integer): Box { return {Q}Box { Size: a / 2, Other: 1.0 }; }"""),

        // ADR-0013 refuses a positional head at arity >= 2 (TRULIC2067), so a
        // positional payload door has exactly one slot and no neighbour to
        // drift. The named spelling that would give it one is not a checked
        // position at all — `probes/763-a-named-variant-construction-is-unchecked`
        // records that, and it is #763's, not this axis's.
        SyntaxDoor.VariantConstruction => neighbourDrifts ? null : (
            $$"""
            union Signal {
              Idle
              Ready(Amount: {{written}})
            }
            """,
            """pure F(a: Integer): Signal { return {Q}Signal.Ready(a / 2); }"""),

        SyntaxDoor.ErrorForm => neighbourDrifts ? null : (
            $$"""error E { Bad(Amount: {{written}}) }""",
            """
            pure F(a: Integer): Integer
              rejects E
              check a > 0 rejects {Q}E.Bad(a / 2)
            { return a; }
            """),

        // A pattern reaches its second slot: the named spelling IS a checked
        // position here, unlike the construction above.
        SyntaxDoor.PatternDestructuring => (
            $$"""
            union Signal {
              Idle
              Ready(Amount: {{written}}, Extra: {{neighbour}})
            }
            """,
            """
            pure F(s: Signal): Integer
            {
              let t: Signal = s;
              return match t {
                {Q}Signal.Ready { Amount: 2 / 1, Extra: e } => 1
                _ => 0
              };
            }
            """),

        // A transition verify row lives inside the block it exercises, so it
        // has no imported cells and no second scope. Same drop, same reason as
        // the declaration-site grid.
        _ => null,
    };

    /// <summary>The consumer and the library for one identity cell, or null
    /// where the cell cannot be spelled. Only the library's slot types vary
    /// between cells; the use and the consumer's own <c>Count</c> are the same
    /// text throughout, so a cell that moves did so because of the slot.
    /// </summary>
    private static (string Consumer, string[] Libraries)? IdentityModules(
        SyntaxDoor door, SlotIdentity identity, OwnerSpelling spelling)
    {
        var written = identity == SlotIdentity.TheWrittenSlotDrifts ? "Count" : "Integer";
        var neighbour = identity == SlotIdentity.ItsNeighbourDrifts ? "Count" : "Decimal";

        if (IdentityParts(
                door, written, neighbour,
                identity == SlotIdentity.ItsNeighbourDrifts) is not { } parts)
        {
            return null;
        }

        // `Lib` is the module path's last segment, one of the qualifiers the
        // import binds — so the qualified cell differs from the bare one in the
        // SPELLING only, never in what the name can see.
        var qualifier = spelling == OwnerSpelling.ModuleQualified ? "Lib." : "";

        // The library's `Count` is what the slot's declared name means where it
        // was written; the consumer's is an unrelated declaration of the same
        // name. The import is selective, so the library's alias never enters
        // this scope and the two cannot be told apart by visibility.
        var library = $"module Test.Lib\ntype Count: Decimal\n{parts.Declarations}";
        var consumer =
            $"module Test.Narrow\nimport Test.Lib {{ {ImportedNames(door)} }}\n"
            + $"type Count: Integer\n{parts.Use.Replace("{Q}", qualifier)}";
        return (consumer, [library]);
    }

    /// <summary>
    /// Identity is answered per SLOT at every door. A drifting slot is
    /// declined; the slot beside it is still answered. Both directions are
    /// cells here, so a door that discards a signature for one entry fails on
    /// the neighbour cell and a door that re-resolves the name in this scope
    /// fails on the written one.
    /// </summary>
    [Theory]
    [MemberData(nameof(IdentityCells))]
    public void EveryDoor_AnswersIdentityPerSlot(
        SyntaxDoor door, SlotIdentity identity, OwnerSpelling spelling)
    {
        if (IdentityModules(door, identity, spelling) is not { } fixture)
        {
            Assert.True(
                door == SyntaxDoor.TransitionRowHead
                || (identity == SlotIdentity.ItsNeighbourDrifts
                    && door is SyntaxDoor.VariantConstruction or SyntaxDoor.ErrorForm),
                $"{door} / {identity} / {spelling} has no fixture and no reason to lack one");
            return;
        }

        var diags = AnalyzeWith(fixture.Consumer, fixture.Libraries);

        if (identity == SlotIdentity.TheWrittenSlotDrifts)
        {
            Assert.Empty(diags);
            return;
        }

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("'Integer'", d.Message);
    }

    /// <summary>
    /// A qualified variant construction and a qualified error form are firing
    /// positions the corpus is no evidence for (AGENTS.md): it holds no such
    /// spelling this rule can fire on, so the silence is written out here
    /// explicitly rather than inferred from a clean sweep.
    /// </summary>
    [Theory]
    [InlineData("Integer", "6 / 2 rounded Floor to 0")]
    [InlineData("Decimal", "6 / 2")]
    [InlineData("Decimal", "a / 2")]
    [InlineData("Integer", "a + 1")]
    public void Silence_AQualifiedVariantConstruction_WhosePayloadFits_IsAccepted(
        string payload, string value)
    {
        Assert.Empty(Analyze($$"""
            module Test.Narrow
            union Signal {
              Idle
              Ready(Amount: {{payload}})
            }
            pure F(a: Integer): Signal { return Signal.Ready({{value}}); }
            """));
    }

    [Theory]
    [InlineData("Integer", "6 / 2 rounded Floor to 0")]
    [InlineData("Decimal", "a / 2")]
    [InlineData("Integer", "a + 1")]
    public void Silence_AQualifiedErrorForm_WhosePayloadFits_IsAccepted(
        string payload, string value)
    {
        Assert.Empty(Analyze($$"""
            module Test.Narrow
            error E { Bad(Amount: {{payload}}) }
            pure F(a: Integer): Integer
              rejects E
              check a > 0 rejects E.Bad({{value}})
            { return a; }
            """));
    }

    /// <summary>
    /// A BARE variant construction names no owner, and the bare-variant key is
    /// poisoned across unions by design, so the payload door declines. That
    /// decline is what keeps two unions sharing a variant name from typing each
    /// other's payload — silent rather than wrong.
    /// <c>probes/763-bare-variant-construction-payload</c> records which side of
    /// the emit invariant it lands on.
    /// </summary>
    [Fact]
    public void ABareVariantConstruction_Declines_RatherThanGuessingAnOwner()
    {
        Assert.Empty(Analyze("""
            module Test.Narrow
            union Signal {
              Idle
              Ready(Amount: Integer)
            }
            pure F(a: Integer): Signal { return Ready(a / 2); }
            """));
    }

    /// <summary>
    /// `Ready` names a function AND a variant — and the language RESOLVES that.
    /// On a BARE spelling, which is the only arm that applies it,
    /// <c>VariantConstructionAnalyzer</c>'s shadowing set holds every function
    /// name in scope, so the resolver refuses the construction and the emitter
    /// lowers a call of <c>Ready(k: Integer)</c>. The call door must therefore
    /// answer, and with the FUNCTION's slot: declining loses a real check on a
    /// position the emitted code has already committed to.
    /// <c>CallSpellingResolutionTests</c> pins the agreement with the resolver;
    /// <c>probes/763-a-function-and-a-variant-share-a-spelling</c> pins the
    /// end-to-end classification.
    /// </summary>
    [Fact]
    public void ASpellingAFunctionAndAVariantShare_ReadsTheFunctionTheEmitterCalls()
    {
        var d = Assert.Single(Analyze("""
            module Test.Narrow
            union Signal {
              Idle
              Ready(Amount: Decimal)
            }
            pure Ready(k: Integer): Integer { return k; }
            pure F(a: Integer): Integer { return Ready(a / 2); }
            """));

        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        // The FUNCTION's slot, not the variant's `Decimal` payload — the
        // variant's payload would accept the division and report nothing.
        Assert.Contains("parameter 'k'", d.Message, StringComparison.Ordinal);
    }

    // --- The call index answers about a SPELLING, in a SCOPE ------------------

    /// <summary>
    /// Multi-module fixtures go through the REAL pipeline, not a hand-built
    /// symbol table. Scope drift is the whole subject here, and one table
    /// registered with every module is precisely the scope collapse these cases
    /// exist to detect — a harness that flattens the scopes cannot see the
    /// defect it is pinning.
    /// </summary>
    private static List<Diagnostic> AnalyzeWith(string consumer, params string[] libraries)
    {
        var modules = libraries.Select(TrulicParser.Parse).ToList();
        modules.Add(TrulicParser.Parse(consumer));
        return SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.DivisionResultRequiresExplicitRounding)
            .ToList();
    }

    /// <summary>
    /// A generic parameter must not silence its PLAIN siblings. The index
    /// carries the whole <c>TypeRef</c>, arguments included, so a consumer sees
    /// <c>List&lt;String&gt;</c> and answers about it correctly — poisoning the
    /// function would have been a false negative on an emitted position, which
    /// is the decline that breaks the emit invariant quietly.
    /// </summary>
    [Fact]
    public void AGenericParameter_DoesNotSilenceThePlainSlotsBesideIt()
    {
        var d = Assert.Single(Analyze("""
            module Test.Narrow
            pure Sink(a: Integer, b: List<String>): Integer { return a; }
            pure F(n: Integer, xs: List<String>): Decimal { return Sink(n / 2, xs) + 0.0; }
            """));

        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("parameter 'a'", d.Message);
    }

    /// <summary>
    /// A parameter's declared type name is resolved in the CONSUMER's scope, so
    /// a spelling the two scopes bind to different declarations answers about a
    /// slot the callee never declares. The library's <c>Count</c> is a
    /// <c>Decimal</c>; the consumer's is an <c>Integer</c>. Reading the name in
    /// the consumer's scope reports a non-overridable error on a legal call.
    /// </summary>
    [Fact]
    public void AParameterTypeNameThatRebindsInTheConsumersScope_Declines()
    {
        Assert.Empty(AnalyzeWith(
            """
            module Test.Consumer
            import Test.Library { Sink }
            type Count: Integer
            pure F(n: Integer): Decimal { return Sink(n / 2) + 0.0; }
            """,
            """
            module Test.Library
            type Count: Decimal
            pure Sink(k: Count): Count { return k; }
            """));
    }

    /// <summary>The same shape with the two scopes AGREEING still fires, so the
    /// decline above is a scope answer and not the rule going quiet on every
    /// import.</summary>
    [Fact]
    public void AnImportedParameterWhoseTypeMeansTheSameThing_StillFires()
    {
        var d = Assert.Single(AnalyzeWith(
            """
            module Test.Consumer
            import Test.Library { Sink }
            pure F(n: Integer): Decimal { return Sink(n / 2) + 0.0; }
            """,
            """
            module Test.Library
            pure Sink(k: Integer): Integer { return k; }
            """));

        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
    }

    /// <summary>
    /// <c>import … as Signal</c> keys an imported <c>Ready</c> as
    /// <c>Signal.Ready</c>, which is also how a local
    /// <c>union Signal { Ready(…) }</c> is constructed. The spelling is shared,
    /// and the language resolves it to the IMPORT: the emitted body is
    /// <c>Test.Library.LibraryFunctions.Ready(...)</c>. So the call door must
    /// answer with the function's <c>Integer</c> slot.
    /// <para>
    /// The spelling alone does not say which construct it names; the emitted
    /// code does, and it is the authority (ADR-0030).
    /// </para>
    /// </summary>
    [Fact]
    public void AQualifiedSpellingSharedWithAnImport_ReadsTheImportedFunction()
    {
        var d = Assert.Single(AnalyzeWith(
            """
            module Test.Consumer
            import Test.Library as Signal
            union Signal {
              Idle
              Ready(Amount: Decimal)
            }
            pure F(a: Integer): Integer { return Signal.Ready(a / 2); }
            """,
            """
            module Test.Library
            pure Ready(k: Integer): Integer { return k; }
            """));

        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("parameter 'k'", d.Message, StringComparison.Ordinal);
    }

    // --- A decline must be no wider than the thing it declines about ----------

    /// <summary>
    /// The shipped shape: `TopMedia(rows: List&lt;MediaImpression&gt;, n: Integer)`.
    /// Poisoning the whole SIGNATURE because one parameter is generic silences
    /// the plain `Integer` slot beside it — a check turned off on emitted code
    /// by a decline wider than the thing it declines about, which is the defect
    /// class this rule exists to remove.
    /// </summary>
    [Fact]
    public void AGenericParameter_SilencesNeitherItsSiblings_NorItself()
    {
        var d = Assert.Single(Analyze("""
            module Test.Narrow
            pure TopN(rows: List<String>, n: Integer): List<String> { return rows; }
            pure Half(rows: List<String>, total: Integer): List<String>
            { return TopN(rows, total / 2); }
            """));

        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("parameter 'n'", d.Message);
    }

    /// <summary>
    /// The one-token control that isolates the cause: the SAME program with the
    /// unrelated parameter made non-generic. If both fire, the generic
    /// parameter was never what mattered — which is the point.
    /// </summary>
    [Fact]
    public void TheSameCall_WithNoGenericParameterAtAll_FiresIdentically()
    {
        var d = Assert.Single(Analyze("""
            module Test.Narrow
            pure TopN(rows: String, n: Integer): String { return rows; }
            pure Half(rows: String, total: Integer): String
            { return TopN(rows, total / 2); }
            """));

        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("parameter 'n'", d.Message);
    }

    /// <summary>
    /// A transition ENTRY name is not constructible in an expression, so it must
    /// not poison an ordinary function that shares it. The row head is declined
    /// by POSITION instead — poisoning the spelling cost every module the
    /// function.
    /// </summary>
    [Fact]
    public void AFunctionSharingATransitionEntryName_IsStillChecked()
    {
        var d = Assert.Single(Analyze("""
            module Test.Narrow
            union St {
              Open
              Closed
            }
            pure Close(k: Integer): Integer { return k; }
            entity Doc {
              Id: Uuid
              Status: St
              transitions on Status {
                Close() {
                  Open => Closed
                }
              }
            }
            pure F(a: Integer): Integer { return Close(a / 2); }
            """));

        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("parameter 'k'", d.Message);
    }

    /// <summary>
    /// A BUILT-IN union's variant is not call-shaped either. `Monday` naming a
    /// function must stay checkable even though `DayOfWeek.Monday` exists.
    /// </summary>
    [Fact]
    public void AFunctionSharingABuiltInVariantName_IsStillChecked()
    {
        var d = Assert.Single(Analyze("""
            module Test.Narrow
            pure Monday(k: Integer): Integer { return k; }
            pure F(a: Integer): Integer { return Monday(a / 2); }
            """));

        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("parameter 'k'", d.Message);
    }

    // --- Transition-entry resolution ------------------------------------------

    /// <summary>Whether the entry name a transition row writes identifies
    /// exactly one entry. Nothing reports two entries sharing a name, so the
    /// ambiguous case is a program the compiler accepts — and the row binds to
    /// whichever the host's overload resolution picks, which a name alone
    /// cannot predict.</summary>
    public enum EntryResolution
    {
        Unambiguous,
        Ambiguous,
    }

    private static string EntryFixture(EntryResolution resolution) => $$"""
        module Test.Narrow
        union St {
          Start
          Done
        }
        entity Doc {
          Id: Uuid
          Status: St
          Count: Integer
          Rate: Decimal
          example Start {
            Id: "11111111-1111-1111-1111-111111111111"
            Status: St.Start
            Count: 0
            Rate: 0.00
          }
          transitions on Status {
            Go(next: Integer) {
              Start => Done
                with { Count: next }
            }
        {{(resolution == EntryResolution.Ambiguous ? """
            Go(next: Decimal) {
              Start => Done
                with { Rate: next }
            }
        """ : "")}}
            verify "go" { Go(Doc.Start, 10 / 4) is { Count: 2 } }
          }
        }
        """;

    /// <summary>
    /// One entry claiming the name is a positive identification and the row's
    /// slot is known. Two is not: a rule that stops reading a row's head as
    /// a call to a same-named FUNCTION would otherwise read it as a call to
    /// whichever same-named ENTRY comes first, which is the same defect one
    /// level in. Determine positively, or decline.
    /// </summary>
    [Theory]
    [InlineData(EntryResolution.Unambiguous, 1)]
    [InlineData(EntryResolution.Ambiguous, 0)]
    public void ATransitionRowSlot_IsCheckedOnlyWhenTheEntryNameIdentifiesOne(
        EntryResolution resolution, int expected)
    {
        Assert.Equal(expected, Analyze(EntryFixture(resolution)).Count);
    }

    /// <summary>
    /// `RowInputSlots.ResolveEntry` is a SHARED owner: the narrowing rule and
    /// `TypeChecker.CheckTransitionVerifyInputs` both read it, so both
    /// directions are asserted here — the one-claimant path resolves that
    /// entry, and the ambiguous path declines. A change to either moves
    /// TRULIC2099 as well as TRULIC2076.
    /// </summary>
    [Fact]
    public void ResolveEntry_ReturnsTheOneClaimant_AndDeclinesOnTwo()
    {
        static TransitionsBlock TransitionsOf(string source) =>
            TrulicParser.Parse(source).Declarations.OfType<EntityDecl>().Single().Transitions!;

        var one = TransitionsOf(EntryFixture(EntryResolution.Unambiguous));
        var resolved = RowInputSlots.ResolveEntry(one, "Go");
        Assert.NotNull(resolved);
        Assert.Same(one.Entries.Single(e => e.Name == "Go"), resolved);

        var two = TransitionsOf(EntryFixture(EntryResolution.Ambiguous));
        Assert.Equal(2, two.Entries.Count(e => e.Name == "Go"));
        Assert.Null(RowInputSlots.ResolveEntry(two, "Go"));

        // A name no entry claims is the third direction, and it declines too.
        Assert.Null(RowInputSlots.ResolveEntry(one, "Nope"));
    }

    // --- Silence corpus: TRULIC2076 is band-2, so an over-fire is unsuppressable

    [Fact]
    public void Silence_DivisionIntoADecimalTransitionParameter_IsAccepted()
    {
        // A transition row's synthesized head is call-SHAPED over the ENTRY's
        // name. Resolving it as a call to the same-named function pairs the
        // receiver with the first parameter and lands `10 / 4` in an `Integer`
        // that appears nowhere at that position.
        Assert.Empty(Analyze("""
            module Test.Narrow
            union St {
              Open
              Paid
            }
            pure Pay(a: Integer, b: Integer): Integer { return a + b; }
            entity Order {
              Id: Uuid
              Status: St
              Amount: Decimal
              example Open {
                Id: "11111111-1111-1111-1111-111111111111"
                Status: St.Open
                Amount: 0.00
              }
              transitions on Status {
                Pay(amount: Decimal) {
                  Open => Paid
                    with { Amount: amount }
                }

                verify "pay records the amount" {
                  Pay(Order.Open, 10 / 4) is { Amount: 2.5 }
                }
              }
            }
            """));
    }

    [Fact]
    public void Silence_DecoratedDivisionThroughAnIntegerAlias_IsAccepted()
    {
        // The alias chain resolves through to a fire for a PLAIN division, so
        // the decorated spelling is the half that needs pinning: `rounded Floor
        // to 0` is the explicit narrowing, alias or no alias.
        Assert.Empty(Analyze("""
            module Test.Narrow
            type Quantity: Integer
            pure Twice(q: Quantity): Quantity
              proof "twice is at or above q" forall (q: Quantity) where q >= 0 {
                (q / 2 rounded Floor to 0) <= q
              }
            { return q + q; }
            """));
    }

    [Fact]
    public void DivisionThroughAnIntegerAliasOnAProofRow_IsError()
    {
        // The fire half of the same axis, so the silence above is not a pin on
        // an alias the rule simply cannot see.
        var d = Assert.Single(Analyze("""
            module Test.Narrow
            type Quantity: Integer
            pure Twice(q: Quantity): Quantity
              proof "twice is at or above q" forall (q: Quantity) where q >= 0 {
                (q / 1) >= q
              }
            { return q + q; }
            """));

        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, d.Code);
        Assert.Contains("'Quantity'", d.Message);
    }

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
                (n / 2 rounded Floor to 0) <= n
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

    // A match over a rejecting call is the handling form (language reference
    // §4.2), read off the rewritten program, so these run the whole analyzer.
    // A kind arm's payload slots are the error union's, not the success
    // type's.
    private const string HandlingFormNarrowing = """
        module Test.Narrow

        error Fault {
          Bad(Count: Integer)
        }

        pure Risky(n: Integer): Integer
          rejects Fault
          check n > 0 rejects Fault.Bad(n)
        {
          return n;
        }
        """;

    [Theory]
    [InlineData("Bad(4 / 2)", 1)]
    [InlineData("Bad { Count: 4 / 2 }", 1)]
    [InlineData("Fault.Bad(4 / 2)", 1)]
    [InlineData("Bad(2)", 0)]
    public void HandlingForm_KindPayloadPattern_NarrowsAtTheErrorUnionsField(string arm, int expected)
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(HandlingFormNarrowing + $$"""

            pure Use(n: Integer): Integer {
              return match Risky(n) {
                {{arm}} => 0
                Bad(_) => 2
                v => v
              };
            }
            """)]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.DivisionResultRequiresExplicitRounding)
            .ToList();
        Assert.Equal(expected, diagnostics.Count);
    }

    // The union is read in the module that declares it: the consumer imports
    // only the callee.
    [Fact]
    public void HandlingForm_KindPayloadPattern_NarrowsOverAnUnimportedErrorUnion()
    {
        var consumer = """
            module Test.App

            import Test.Narrow { Risky }

            pure Use(n: Integer): Integer {
              return match Risky(n) {
                Bad(4 / 2) => 0
                Bad(_) => 2
                v => v
              };
            }
            """;
        var diagnostics = SemanticAnalyzer.Analyze(
                [TrulicParser.Parse(HandlingFormNarrowing), TrulicParser.Parse(consumer)]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.DivisionResultRequiresExplicitRounding)
            .ToList();
        Assert.Single(diagnostics);
    }
}
