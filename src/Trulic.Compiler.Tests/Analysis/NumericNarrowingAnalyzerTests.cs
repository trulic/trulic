using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="NumericNarrowingAnalyzer"/> (#531, TRULIC2076): a
/// <c>Decimal</c> division result reaching an integer-typed position — an
/// <c>Integer</c>/<c>Int64</c>/<c>Int32</c> return, an integer-annotated
/// <c>let</c>, or an integer-typed construction field — is refused. Trulic's
/// <c>/</c> never truncates, so the narrowing must be made explicit with
/// decorated division (<c>… rounded Floor to 0</c>). A non-zero literal divisor
/// keeps the divisor-guard analyzer (TRULIC2053) silent so each case isolates
/// the narrowing diagnostic.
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

    // --- The proof surface ----------------------------------------------------

    /// <summary>
    /// The same narrowing in a `proof` row's input tuple is NOT reported: the
    /// analyzer walks executable positions, and a `proof` row is never emitted,
    /// so nothing type-checks it. This test records the state today so the gap
    /// is visible beside the positions that are covered.
    /// </summary>
    [Fact]
    public void DivisionInAProofRowInput_IsNotReportedToday()
    {
        Assert.Empty(Analyze("""
            module Test.Narrow
            pure Twice(n: Integer): Integer
              proof "twice is at or above n" forall (n: Integer) where n >= 0 {
                (n / 1) >= n
              }
            { return n + n; }
            """));
    }

    /// <summary>
    /// The desired behaviour: the narrowing is caught at `compile check`, where
    /// every other narrowing position is caught, rather than only at discharge
    /// time. The discharge-time guard refuses this program today, so the claim
    /// is not unsound — but the author learns of it from a proof refusal rather
    /// than from the analyzer that owns narrowing.
    /// </summary>
    [Fact(Skip = "Requires #839: the proof surface is not type-checked for numeric narrowing")]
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
}
