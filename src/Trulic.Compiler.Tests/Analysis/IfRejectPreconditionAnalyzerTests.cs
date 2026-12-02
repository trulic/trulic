using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="IfRejectPreconditionAnalyzer"/> (#209): detecting
/// top-of-function <c>if (cond) { reject E; }</c> guards and suggesting the
/// declarative <c>check !cond rejects E</c> precondition (TRULIC6001-6004).
/// </summary>
public class IfRejectPreconditionAnalyzerTests
{
    [Fact]
    public void RefusedGuardPopulation() => Assert.Equal(9, PreconditionRefusalCases.Cases().Count());

    [Theory]
    [MemberData(nameof(PreconditionRefusalCases.Cases), MemberType = typeof(PreconditionRefusalCases))]
    public void RefusedGuardHasNoPreconditionAdvice(string source, string expectedErrors, string oldSpelling, string newSpelling)
    {
        _ = (oldSpelling, newSpelling);
        var module = TrulicParser.Parse(source);
        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;
        Assert.DoesNotContain(diagnostics, d => d.Code is DiagnosticCodes.IfRejectShouldBePrecondition
            or DiagnosticCodes.LetBoundIfRejectShouldBePrecondition);
        Assert.Empty(Collect(source));
        Assert.Equal(0, IfRejectRewriter.PlanEdits(source).Applied);
        Assert.Equal(expectedErrors.ReplaceLineEndings("\n").Split('\n'),
            diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    [Fact]
    public void LetInitializerCanProduceOnlyMembersTheClauseCarries()
    {
        const string source = """
            module Test.Guard
            error E { A, B, C }
            pure F(n: Integer): Integer rejects E.A | E.B
              verify "f" { (1) == 1
                (2) rejects E.A
                (3) rejects E.B }
            {
              let e = if (n == 2) { E.A } else { E.B };
              if (n != 1) { reject e; }
              return n;
            }
            """;
        var finding = Assert.Single(Collect(source));
        Assert.NotNull(finding.Rewrite);
        Assert.Equal(("TRULIC6002", 9, 3,
                "this `if`-reject can be expressed as a precondition: `check n == 1 rejects if (n == 2) { E.A } else { E.B }`"),
            (finding.Diagnostic.Code, finding.Diagnostic.Location.Line, finding.Diagnostic.Location.Column, finding.Diagnostic.Message));
    }

    [Fact]
    public void LetInitializerThatProducesBooleanHasNoFinding()
    {
        const string source = """
            module Test.Guard
            error E { Bad }
            pure F(s: String): String rejects E
              verify "f" { ("b") == "b" }
            {
              let b = s == "x";
              if (s == "x") { reject b; }
              return s;
            }
            """;
        Assert.Empty(Collect(source));
    }
    [Theory]
    [InlineData("")]
    [InlineData(" else { reject s.startsWith(\"x\"); }")]
    public void InvalidComputedGuardHasNoFinding(string otherwise)
    {
        var source = "module Test.Guard\nerror E { Bad }\npure F(s: String): String rejects E\n"
            + (otherwise.Length == 0
                ? "{ if (s == \"x\") { reject s.startsWith(\"x\"); } return s; }"
                : "{ if (s == \"x\") { reject E.Bad; }" + otherwise + " }");
        Assert.Empty(Collect(source));
    }
    private static IReadOnlyList<IfRejectPreconditionAnalyzer.Finding> Collect(string source) =>
        IfRejectPreconditionAnalyzer.Collect(TrulicParser.Parse(source));

    private static List<Diagnostic> Analyze(string source) =>
        IfRejectPreconditionAnalyzer.Analyze(TrulicParser.Parse(source)).ToList();

    // --- Decline: the condition reads a capability ---

    private static string CapabilityGuard(string condition) => $$"""
        module Test.Guards

        error E {
          Bad(Code: Integer)
        }

        contextual F(n: Integer): Integer
          rejects E
          using [CauseId]
        {
          if ({{condition}}) {
            reject E.Bad(1);
          }
          return n;
        }
        """;

    // A capability is state the precondition cannot see, whether it is read
    // bare or as the head of a dotted name.
    [Theory]
    [InlineData("CauseId != CauseId || n < 0")]
    [InlineData("CauseId.Text == \"x\" || n < 0")]
    public void ConditionReadingACapability_Declines(string condition)
    {
        Assert.Empty(Analyze(CapabilityGuard(condition)));
    }

    // The control: the same function with a parameter-only condition fires.
    [Fact]
    public void ConditionReadingOnlyParameters_InACapabilityScope_Fires()
    {
        var d = Assert.Single(Analyze(CapabilityGuard("n > 9 || n < 0")));
        Assert.Equal(DiagnosticCodes.CompoundIfRejectShouldBePrecondition, d.Code);
    }

    // --- Fire: top-of-function single guard, parameters only (TRULIC6001) ---

    private const string OrderTypes = "\nshape Order { Items: List<Integer>, Total: Rational }\n"
        + "error OrderError { TooManyItems(Count: Integer, Limit: Integer), TooMany(Count: Option<Integer>), NegativeTotal(Total: Rational) }";

    [Fact]
    public void SingleParamGuard_SuggestsPrecondition_WithNegatedCondition()
    {
        var diags = Analyze("""
            module Test.Guards

            pure AddItem(order: Order): Order
              rejects OrderError
            {
              if (order.Items.Length >= 10) {
                reject OrderError.TooManyItems { Count: order.Items.Length + 1, Limit: 10 };
              }
              return order;
            }
            """ + OrderTypes);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.IfRejectShouldBePrecondition, d.Code);
        Assert.Equal(DiagnosticSeverity.Info, d.Severity);
        Assert.Contains("check order.Items.Length < 10 rejects OrderError.TooManyItems { Count: order.Items.Length + 1, Limit: 10 }", d.Message);
        Assert.Equal(6, d.Location.Line);
    }

    [Fact]
    public void SingleParamGuard_CarriesAutoApplicableRewrite()
    {
        var finding = Assert.Single(Collect("""
            module Test.Guards

            pure Add(a: MoneyValue, b: MoneyValue): MoneyValue
              rejects MoneyError
            {
              if (a.Currency != b.Currency) {
                reject MoneyError.CurrencyMismatch { Left: a.Currency, Right: b.Currency };
              }
              return a;
            }
            shape MoneyValue { Currency: String }
            error MoneyError { CurrencyMismatch(Left: String, Right: String) }
            """));

        Assert.Equal("Add", Assert.IsType<PreconditionRewrite>(finding.Rewrite).Function.Name);
        Assert.Equal(DiagnosticCodes.IfRejectShouldBePrecondition, finding.Diagnostic.Code);
    }

    [Fact]
    public void BooleanCallGuard_NegatesByCancellingNot()
    {
        var diags = Analyze("""
            module Test.Guards

            pure Validate(value: String): String rejects EmailError
            {
              if (!value.contains("@")) {
                reject InvalidEmail("bad");
              }
              return value;
            }
            error EmailError { InvalidEmail(Reason: String) }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.IfRejectShouldBePrecondition, d.Code);
        Assert.Contains("check value.contains(\"@\") rejects InvalidEmail(\"bad\")", d.Message);
    }

    [Fact]
    public void StackedParamGuards_EachFire()
    {
        var diags = Analyze("""
            module Test.Guards

            pure Clamp(value: Integer, min: Integer, max: Integer): Integer rejects RangeError
            {
              if (value < min) {
                reject RangeError.TooLow(value);
              }
              if (value > max) {
                reject RangeError.TooHigh(value);
              }
              return value;
            }
            error RangeError { TooLow(Value: Integer), TooHigh(Value: Integer) }
            """);

        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticCodes.IfRejectShouldBePrecondition, d.Code));
        Assert.Contains(diags, d => d.Message.Contains("check value >= min"));
        Assert.Contains(diags, d => d.Message.Contains("check value <= max"));
    }

    // --- Fire: let-preceded, inlinable (TRULIC6002) ---

    [Fact]
    public void HoistableLetGuard_InlinesLetIntoCheck()
    {
        var diags = Analyze("""
            module Test.Guards

            pure AddItem(order: Order): Order rejects OrderError
            {
              let n = order.Items.Length;
              if (n >= 10) {
                reject OrderError.TooManyItems { Count: n, Limit: 10 };
              }
              return order;
            }
            """ + OrderTypes);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.LetBoundIfRejectShouldBePrecondition, d.Code);
        Assert.Contains("check order.Items.Length < 10 rejects OrderError.TooManyItems { Count: order.Items.Length, Limit: 10 }", d.Message);
    }

    [Fact]
    public void HoistableLet_UsedInsideSome_IsInlinedThrough()
    {
        // The let is consumed only inside a Some(...) in the reject error; it
        // must be fully inlined, not left dangling.
        var diags = Analyze("""
            module Test.Guards

            pure AddItem(order: Order): Order rejects OrderError
            {
              let n = order.Items.Length;
              if (n >= 10) {
                reject OrderError.TooMany(Some(n));
              }
              return order;
            }
            """ + OrderTypes);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.LetBoundIfRejectShouldBePrecondition, d.Code);
        Assert.Contains("check order.Items.Length < 10 rejects OrderError.TooMany(Some(order.Items.Length))", d.Message);
    }

    [Fact]
    public void DuplicateLetNames_DeclinesRatherThanThrowing()
    {
        // Two leading lets share a name: the inlining substitution would be
        // ambiguous, so the analyzer must decline (no finding) rather than throw.
        var diags = Analyze("""
            module Test.Guards

            pure AddItem(order: Order): Order rejects OrderError
            {
              let n = order.Items.Length;
              let n = order.Total;
              if (n >= 10) {
                reject OrderError.TooManyItems { Count: n, Limit: 10 };
              }
              return order;
            }
            """);

        Assert.Empty(diags);
    }

    // --- Fire: compound condition, advisory only (TRULIC6003) ---

    [Fact]
    public void ConjunctionGuard_IsAdvisoryNotAutoApplicable()
    {
        var findings = Collect("""
            module Test.Guards

            pure Rate(value: Decimal): Decimal rejects RateError
            {
              if (value < 0.0 && value > 1.0) {
                reject InvalidRate("out of range");
              }
              return value;
            }
            error RateError { InvalidRate(Reason: String) }
            """);

        var f = Assert.Single(findings);
        Assert.Equal(DiagnosticCodes.CompoundIfRejectShouldBePrecondition, f.Diagnostic.Code);
        Assert.Null(f.Rewrite);
        Assert.Contains("check !(value < 0.0 && value > 1.0)", f.Diagnostic.Message);
    }

    // --- Fire: if/else reject chain, advisory only (TRULIC6004) ---

    [Fact]
    public void RejectChain_IsAdvisoryNotAutoApplicable()
    {
        var findings = Collect("""
            module Test.Guards

            pure Pick(value: Integer): Integer rejects E
            {
              if (value < 0) {
                reject E.Negative(value);
              } else {
                reject E.NonNegative(value);
              }
            }
            error E { Negative(Value: Integer), NonNegative(Value: Integer) }
            """);

        var f = Assert.Single(findings);
        Assert.Equal(DiagnosticCodes.IfRejectChainShouldBePreconditions, f.Diagnostic.Code);
        Assert.Null(f.Rewrite);
    }

    // --- Skip: shapes the analyzer must stay silent on ---

    [Fact]
    public void LetUsedBelowGuard_IsSkipped()
    {
        Assert.Empty(Analyze("""
            module Test.Guards

            pure AddItem(order: Order): Order rejects OrderError
            {
              let n = order.Items.Length;
              if (n >= 10) {
                reject OrderError.TooManyItems { Count: n, Limit: 10 };
              }
              return order with { Count: n };
            }
            """));
    }

    [Fact]
    public void MixedGuardBody_IsSkipped()
    {
        Assert.Empty(Analyze("""
            module Test.Guards

            pure Do(order: Order): Order rejects OrderError
            {
              if (order.Items.Length >= 10) {
                emit OrderEvent.Rejected(order.Id);
                reject OrderError.TooManyItems { Count: order.Items.Length, Limit: 10 };
              }
              return order;
            }
            """));
    }

    [Fact]
    public void MatchArmReject_IsSkipped()
    {
        Assert.Empty(Analyze("""
            module Test.Guards

            pure Submit(order: Order): Order rejects OrderError
            {
              match order.Status {
                Draft => order
                _ => reject OrderError.InvalidStateTransition("x", "y")
              };
            }
            """));
    }

    [Fact]
    public void GuardAfterBodyWork_IsLeftAlone()
    {
        // The first guard fires; once a non-guard statement appears the rest is
        // body logic and the second guard is silent.
        var diags = Analyze("""
            module Test.Guards

            pure Do(order: Order): Order rejects OrderError
            {
              if (order.Items.Length >= 10) {
                reject OrderError.TooManyItems { Count: order.Items.Length, Limit: 10 };
              }
              let total = order.Total;
              if (total < 0.0) {
                reject OrderError.NegativeTotal(total);
              }
              return order with { Total: total };
            }
            """ + OrderTypes);

        var d = Assert.Single(diags);
        Assert.Equal(5, d.Location.Line);
    }

    [Fact]
    public void PlainIfReturn_IsNotAReject_AndIsSilent()
    {
        Assert.Empty(Analyze("""
            module Test.Guards

            pure Clamp(value: Integer, min: Integer): Integer rejects RangeError
            {
              if (value < min) {
                return min;
              }
              return value;
            }
            """));
    }
}
