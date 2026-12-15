using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// End-to-end compile, Roslyn emit, and execution for contextual keywords (#1666)
/// and the ternary conditional expression <c>cond ? a : b</c> (#1420), including
/// lazy unselected-branch evaluation (an unselected branch that would divide by
/// zero must not run).
/// </summary>
public sealed class TernaryAndContextualKeywordsE2ETests
{
    [Fact]
    public void ContextualKeywordsAndTernary_CompileEmitAndExecute()
    {
        const string source = """
            module Probe.TernaryE2E

            shape Lease {
              Floor: Integer
              Ceiling: Rational
            }

            enum Side {
              Home
              Away
            }

            pure Transfer(to: Integer, by: Integer): Integer
              verify "adds contextual parameter names" {
                (10, 5) == 15
              }
            {
              return to + by;
            }

            pure SafeDivide(n: Integer, denom: Integer): Rational
              verify "both branches run and unselected division-by-zero does not fault" {
                (10, 2) == 5.00
                (10, 0) == 0.00
              }
            {
              return denom == 0 ? 0.00 : (n / denom rounded Floor to 2);
            }

            pure Adjust(lease: Lease, side: Side): Lease
              verify "with binds tighter than ternary" {
                (Lease { Floor: 1, Ceiling: 10.00 }, Side.Away) == Lease { Floor: 2, Ceiling: 10.00 }
                (Lease { Floor: 1, Ceiling: 10.00 }, Side.Home) == Lease { Floor: 1, Ceiling: 10.00 }
              }
            {
              return side == Side.Away ? lease with { Floor: lease.Floor + 1 } : lease;
            }
            """;

        var rows = ListSlotElementGridTests.RunRows([source], withActual: true);
        Assert.Equal(5, rows.Count);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }

    [Fact]
    public void TernaryCondition_EvaluatesOnlySelectedBranch_WithoutFaultingOnUnselectedDefect()
    {
        const string source = """
            module Probe.TernaryLazy

            pure Pick(divisor: Integer): Rational
              verify "short-circuits the unselected branch" {
                (0) == 42.00
                (2) == 5.00
              }
            {
              return divisor == 0 ? 42.00 : (10 / divisor rounded HalfUp to 2);
            }
            """;

        var rows = ListSlotElementGridTests.RunRows([source], withActual: true);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }

    [Fact]
    public void ParenthesizedGuardAfterVariantWithPayload_ExecutesAsGuardNotPayloadPattern()
    {
        const string source = """
            module Probe.WhenParenGuardE2E

            union Choice {
              Card(Flag: Boolean)
              Empty
            }

            pure Check(c: Choice, outer: Boolean): Integer
              verify "guard evaluates outer flag rather than binding payload" {
                (Choice.Card(true), false) == 0
                (Choice.Card(false), true) == 1
                (Choice.Card(true), true) == 1
                (Choice.Empty, true) == 0
              }
            {
              return match c {
                Choice.Card when (outer) => 1
                _ => 0
              };
            }
            """;

        var rows = ListSlotElementGridTests.RunRows([source], withActual: true);
        Assert.Equal(4, rows.Count);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }

    [Fact]
    public void MatchGuardReadingParameterNamedWhenWithSubtraction_EvaluatesParameterNotUnaryMinus()
    {
        const string source = """
            module Probe.WhenSubGuardE2E

            union Choice {
              Ready
              Empty
            }

            pure Check(c: Choice, when: Integer): Integer
              verify "guard evaluates parameter when minus 1" {
                (Choice.Ready, 3) == 1
                (Choice.Ready, 1) == 0
                (Choice.Empty, 3) == 0
              }
            {
              return match c {
                Choice.Ready when when - 1 > 0 => 1
                _ => 0
              };
            }
            """;

        var rows = ListSlotElementGridTests.RunRows([source], withActual: true);
        Assert.Equal(3, rows.Count);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }

    [Fact]
    public void FormattedParenthesizedWhenPayloadPattern_PreservesRuntimeSemantics()
    {
        const string source = """
            module Probe.FormattedWhenPatternE2E

            union Choice {
              Ready
              Card(Amount: Integer)
            }

            pure MatchCase(c: Choice, gate: Boolean, x: Integer): Integer
              verify "formatted parenthesized pattern and guard keep semantics" {
                (Choice.Card(10), false, 0) == 1
                (Choice.Ready, false, -2) == 2
                (Choice.Ready, false, 1) == 0
              }
            {
              return match c {
                (Choice.Card when(gate)) => 1
                Choice.Ready when when (-x > 0) => 2
                _ => 0
              };
            }
            """;

        var formatted = Trulic.Compiler.Formatting.Formatter.Format(source).Output!;
        var rows = ListSlotElementGridTests.RunRows([formatted], withActual: true);
        Assert.Equal(3, rows.Count);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }
}
