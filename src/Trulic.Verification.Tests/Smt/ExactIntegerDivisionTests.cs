using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Runtime;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>Exact grid proofs cross every numeric input type and runtime rounding mode.</summary>
public class ExactIntegerDivisionTests : IDisposable
{
    private static readonly string[] NumericTypes =
        ["Integer", "Decimal", "Rational"];

    private static readonly string[] Modes =
        Enum.GetNames<TrulicRounding>();

    public static TheoryData<string, string> Cells()
    {
        var data = new TheoryData<string, string>();
        foreach (var type in NumericTypes)
            foreach (var mode in Modes)
                data.Add(type, mode);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryCell_ProvesExactRoundedDivision(
        string type, string mode)
    {
        AssertProven(Proof(type, mode));
    }

    [Fact]
    public void TheRemainder_Discharges()
    {
        var run = Run("""
            module Test.Remainder

            pure Remainder(n: Integer): Rational
              verify "the remainder modulo three" {
                (9) == 0
                (10) == 1
                (11) == 2
              }
              verify "a remainder modulo three is under three" forall (n) where n >= 0 && n <= 1000000 {
                (n) < 3
              }
            {
              return n - (n / 3 rounded Floor to 0) * 3;
            }
            """);

        AssertProven(Single(run, "a_remainder_modulo_three_is_under_three"));
    }

    [Theory]
    [InlineData("n / 3 rounded Floor to 2", ">=", "0.0")]
    [InlineData("n / 3 rounded HalfUp by 0.5", ">=", "0.0")]
    [InlineData("n / -3 rounded Floor to 0", "<=", "0")]
    public void EveryOtherIntegerShape_ProvesExactRationalResult(string body, string comparison, string zero)
    {
        var run = Run($$"""
            module Test.Shape

            pure Divide(n: Integer): Rational
              verify "the shape of the signature, not its value" {
                (0) == {{zero}}
              }
              verify "the quotient is bounded for a bounded input" forall (n)
                  where n >= 0 && n <= 1000 {
                (n) {{comparison}} {{zero}}
              }
            {
              return {{body}};
            }
            """);

        var proof = Single(run, "the_quotient_is_bounded_for_a_bounded_input");
        AssertProven(proof);
    }

    [Theory]
    [InlineData("n: Decimal", "n rounded HalfUp to 2", "0.0")]
    [InlineData("n: Decimal", "n rounded Floor to 0", "0")]
    [InlineData("n: Integer", "n rounded Floor by 10", "0")]
    public void StandaloneRounding_ProvesExactRationalResult(string parameter, string body, string zero)
    {
        var run = Run($$"""
            module Test.Standalone

            pure Round({{parameter}}): Rational
              verify "the shape of the signature, not its value" {
                (0) == {{zero}}
              }
              verify "the rounded value is bounded for a bounded input" forall (n)
                  where n >= 0 && n <= 1000 {
                (n) >= {{zero}}
              }
            {
              return {{body}};
            }
            """);

        var proof = Single(run, "the_rounded_value_is_bounded_for_a_bounded_input");
        AssertProven(proof);
    }

    [Fact]
    public void TheFloorOfANegativeDividend_IsNotItsTruncation()
    {
        var run = Run("""
            module Test.NegativeFloor

            pure Third(n: Integer): Rational
              verify "the floor of a negative dividend" {
                (9) == 3
                (-1) == -1
                (-7) == -3
              }
              verify "a negative dividend floors below zero" forall (n)
                  where n <= -1 && n >= -1000000 {
                (n) <= -1
              }
            {
              return n / 3 rounded Floor to 0;
            }
            """);

        AssertProven(Single(run, "a_negative_dividend_floors_below_zero"));
    }

    [Fact]
    public void AFalseDivisionClaim_Fails()
    {
        var run = Run("""
            module Test.FalseThird

            pure Third(n: Integer): Rational
              verify "a third of nine" { (9) == 3 }
              verify "the quotient is never negative" forall (n)
                  where n >= -1000000 && n <= 1000000 {
                (n) >= 0
              }
            {
              return n / 3 rounded Floor to 0;
            }
            """);

        var result = Single(run, "the_quotient_is_never_negative");
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Null(result.SampledCases);
        Assert.Contains("counter-example", result.Message!, StringComparison.Ordinal);
    }

    private static void AssertProven(VerificationResult result)
    {
        Assert.Equal(VerificationState.Verified, result.State);
        Assert.Null(result.SampledCases);
    }

    private VerificationResult Proof(string type, string mode)
    {
        var literal = type == "Decimal" ? "9.0" : "9";
        var expected = type == "Decimal" ? "3.0" : "3";
        var zero = type == "Decimal" ? "0.0" : "0";
        var run = Run($$"""
            module Test.Cell

            pure Third(n: {{type}}): Rational
              verify "a third of nine" {
                ({{literal}}) == {{expected}}
              }
              verify "a third of a non-negative value is not negative" forall (n)
                  where n >= {{zero}} && n <= 1000000 {
                (n) >= {{zero}}
              }
            {
              return n / 3 rounded {{mode}} to 0;
            }
            """);

        return Single(run, "a_third_of_a_non_negative_value_is_not_negative");
    }

    private readonly List<string> _dirs = new();

    private VerifyRun Run(string source)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-intdiv-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        File.WriteAllText(Path.Combine(dir, "module.trulic"), source);
        return VerifyRunner.Run(dir);
    }

    private static VerificationResult Single(VerifyRun run, string entryFragment)
    {
        var matches = run.Results
            .Where(r => r.EntryName.Contains(entryFragment, StringComparison.Ordinal))
            .ToList();
        Assert.True(matches.Count == 1,
            $"expected one result whose name carries '{entryFragment}':\n"
            + string.Join("\n", run.Diagnostics.Select(d => $"  DIAG {d.Code}: {d.Message}"))
            + "\n"
            + string.Join("\n", run.Results.Select(r => $"  {r.EntryName} = {r.State} ({r.Message})")));
        return matches[0];
    }

    public void Dispose()
    {
        foreach (var dir in _dirs)
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        GC.SuppressFinalize(this);
    }
}
