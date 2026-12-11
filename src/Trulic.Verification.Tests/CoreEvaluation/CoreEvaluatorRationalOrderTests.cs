using System.Linq;
using Trulic.Verification.Internal;
using Xunit;

namespace Trulic.Verification.Tests.CoreEvaluation;

/// <summary>The evaluator orders two <c>Rational</c> values as the emitted C# does. It compares values as objects,
/// so a row's ordering operator and a sort key reach <c>Rational</c> through its untyped <c>CompareTo</c>. Without
/// that, each of these rows ran as Unverified while the emitted C# verified it.</summary>
public sealed class CoreEvaluatorRationalOrderTests
{
    [Fact]
    public void ARowOrderingOperator_OrdersTwoRationals() => AssertRunsAsEmitted("""
        module Probe.RationalOrder

        pure Quarter(a: Integer): Rational
          verify "order" {
            (1) < 0.5
            (3) >= 0.5
          }
        {
          return a / 4;
        }
        """);

    [Fact]
    public void ASortKey_OrdersRationals() => AssertRunsAsEmitted("""
        module Probe.RationalSort

        pure ByThird(xs: List<Integer>): List<Integer>
          verify "order" {
            ([5, 1, 3]) == [1, 3, 5]
          }
        {
          return xs.sort(x => x / 3);
        }
        """);

    [Fact]
    public void ASortKey_OrdersAliasesOfRational() => AssertRunsAsEmitted("""
        module Probe.RationalAliasSort

        type Share: Rational
          check value >= 0 rejects NegativeShare

        pure ByShare(xs: List<Integer>): List<Integer>
          verify "order" {
            ([5, 1, 3]) == [1, 3, 5]
          }
        {
          return xs.sort(x => Share(x / 3));
        }
        """);

    private static void AssertRunsAsEmitted(string source)
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("probe.trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.True(comparison.Mismatches.Count == 0, comparison.Report);
        Assert.True(comparison.Refusals.Values.Sum() == 0, comparison.Report);
        Assert.True(comparison.Compared == comparison.Emitted, comparison.Report);
    }
}
