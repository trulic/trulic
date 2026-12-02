using Trulic.Compiler.Analysis;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="IfRejectRewriter"/> (#209): applying the
/// <c>if</c>-reject → <c>check</c> rewrite and reprinting canonically.
/// </summary>
public class IfRejectRewriterTests
{
    [Fact]
    public void SingleGuard_IsMovedToCheckClause()
    {
        var result = IfRejectRewriter.Rewrite("""
            module Test.Refactor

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
            """, new FormattingOptions(IndentStyle: IndentStyle.Spaces2));

        Assert.Equal(1, result.Applied);
        Assert.True(result.Changed);
        Assert.Equal("""
            module Test.Refactor

            pure Add(a: MoneyValue, b: MoneyValue): MoneyValue
              rejects MoneyError
              check a.Currency == b.Currency rejects MoneyError.CurrencyMismatch { Left: a.Currency, Right: b.Currency }
            {
              return a;
            }
            shape MoneyValue { Currency: String }
            error MoneyError { CurrencyMismatch(Left: String, Right: String) }
            """, result.Output!.TrimEnd('\n'));
    }

    [Fact]
    public void HoistableLet_IsInlinedAndRemoved()
    {
        var result = IfRejectRewriter.Rewrite("""
            module Test.Refactor

            pure AddItem(order: Order): Order
              rejects OrderError
            {
              let n = order.Items.Length;
              if (n >= 10) {
                reject OrderError.TooManyItems { Count: n, Limit: 10 };
              }
              return order;
            }
            shape Order { Items: List<Integer> }
            error OrderError { TooManyItems(Count: Integer, Limit: Integer) }
            """);

        Assert.Equal(1, result.Applied);
        Assert.Contains(
            "check order.Items.Length < 10 rejects OrderError.TooManyItems { Count: order.Items.Length, Limit: 10 }",
            result.Output);
        Assert.DoesNotContain("let n =", result.Output);
        Assert.DoesNotContain("if (", result.Output);
    }

    [Fact]
    public void StackedGuards_AllBecomeChecks_InOrder()
    {
        var result = IfRejectRewriter.Rewrite("""
            module Test.Refactor

            pure Clamp(value: Integer, min: Integer, max: Integer): Integer
              rejects RangeError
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

        Assert.Equal(2, result.Applied);
        var output = result.Output!;
        var lowIndex = output.IndexOf("check value >= min", System.StringComparison.Ordinal);
        var highIndex = output.IndexOf("check value <= max", System.StringComparison.Ordinal);
        Assert.True(lowIndex >= 0 && highIndex >= 0);
        Assert.True(lowIndex < highIndex, "checks should keep source order");
        Assert.DoesNotContain("if (", output);
    }

    [Fact]
    public void ExistingChecksArePreserved_NewOnesAppended()
    {
        var result = IfRejectRewriter.Rewrite("""
            module Test.Refactor

            pure Add(a: MoneyValue, b: MoneyValue): MoneyValue
              rejects MoneyError
              check a.Amount >= 0.0 rejects MoneyError.NegativeAmount(a.Amount)
            {
              if (a.Currency != b.Currency) {
                reject MoneyError.CurrencyMismatch { Left: a.Currency, Right: b.Currency };
              }
              return a;
            }
            shape MoneyValue { Currency: String, Amount: Rational }
            error MoneyError { CurrencyMismatch(Left: String, Right: String), NegativeAmount(Amount: Rational) }
            """);

        var output = result.Output!;
        var firstCheck = output.IndexOf("check a.Amount >= 0.0", System.StringComparison.Ordinal);
        var secondCheck = output.IndexOf("check a.Currency == b.Currency", System.StringComparison.Ordinal);
        Assert.True(firstCheck >= 0 && secondCheck >= 0);
        Assert.True(firstCheck < secondCheck, "the original check stays first");
    }

    [Fact]
    public void NothingToRewrite_ReturnsSourceUnchanged()
    {
        const string source = """
            module Test.Refactor

            pure Add(a: MoneyValue, b: MoneyValue): MoneyValue
              rejects MoneyError
              check a.Currency == b.Currency rejects MoneyError.CurrencyMismatch { Left: a.Currency, Right: b.Currency }
            {
              return a;
            }
            """;

        var result = IfRejectRewriter.Rewrite(source);
        Assert.Equal(0, result.Applied);
        Assert.False(result.Changed);
        Assert.Equal(source, result.Output);
    }

    [Fact]
    public void AdvisoryConjunction_IsNotApplied()
    {
        var result = IfRejectRewriter.Rewrite("""
            module Test.Refactor

            pure Rate(value: Decimal): Decimal rejects RateError
            {
              if (value < 0.0 && value > 1.0) {
                reject InvalidRate("out of range");
              }
              return value;
            }
            error RateError { InvalidRate(Reason: String) }
            """);

        Assert.Equal(0, result.Applied);
        Assert.Contains("if (value < 0.0 && value > 1.0)", result.Output);
    }
}
