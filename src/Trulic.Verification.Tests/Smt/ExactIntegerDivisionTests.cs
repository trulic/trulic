using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Runtime;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Rounded division at the Z3 tier, crossed by OPERAND TYPE against
/// ROUNDING MODE (#807).
/// <para>
/// The defect was one blanket refusal that named the Decimal→Real encoding over
/// a program with no Decimal in it. The operand type is the discriminator the
/// fix reads, so it is a grid dimension in the same round.
/// </para>
/// <para>
/// The mode axis is DERIVED from the runtime's rounding enum. A mode added
/// there gets an answer here rather than the default. The expected side is
/// written down in this file, so the two sides come from different places.
/// </para>
/// <para>
/// Every cell RUNS. A refusal asserted as a string says nothing about what the
/// solver did.
/// </para>
/// <para>
/// A claim Z3 refuses is then sampled (#922). Each claim here is true, so a
/// refused cell answers Verified with a sample count, and its message still
/// carries Z3's refusal. A cell Z3 proves carries no sample count.
/// </para>
/// </summary>
public class ExactIntegerDivisionTests : IDisposable
{
    /// <summary>
    /// The numeric parameter types a rule can declare. <c>Money</c> is absent.
    /// It carries no host row of its own. So a bare <c>Money</c> parameter
    /// emits a C# type nothing declares. Every cell over it would then say
    /// nothing about division.
    /// </summary>
    private static readonly string[] NumericTypes =
        ["Integer", "Int32", "Int64", "Decimal"];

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

    /// <summary>
    /// The floor of a whole-number division is the one cell Z3 proves. Z3
    /// refuses every other cell, and its reason names the operand type the
    /// author wrote. The sampler then answers the refused cell.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryCell_DischargesTheFloorOfAWholeDivision_OrRefusesForItsOwnReason(
        string type, string mode)
    {
        var whole = type is "Integer" or "Int32" or "Int64";
        var result = Proof(type, mode);

        if (whole && mode == "Floor")
        {
            AssertProven(result);
            return;
        }

        AssertRefusedByZ3ThenSampled(result);
        Assert.Contains($"rounded {mode} to 0", result.Message!, StringComparison.Ordinal);
        Assert.Contains($"`{type}`", result.Message!, StringComparison.Ordinal);

        // The Decimal reason must be reserved for the types it is true of.
        var namesTheDecimalEncoding =
            result.Message!.Contains("Decimal→Real", StringComparison.Ordinal);
        Assert.Equal(!whole, namesTheDecimalEncoding);
    }

    /// <summary>
    /// The remainder is the operation #807 exists for. It is built from the
    /// floor division. The lexer has no <c>%</c> token.
    /// </summary>
    [Fact]
    public void TheRemainder_Discharges()
    {
        var run = Run("""
            module Test.Remainder

            pure Remainder(n: Integer): Integer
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

    /// <summary>
    /// The three shapes of an <c>Integer</c> division Z3 still refuses, each
    /// with a reason true of it. A scale other than zero gives a Decimal. An
    /// increment snaps to a Decimal grid. A divisor whose sign the encoder
    /// cannot read is not the floor.
    /// </summary>
    [Theory]
    [InlineData("Decimal", "n / 3 rounded Floor to 2", ">=", "0.0", "gives a Decimal at 2 places")]
    [InlineData("Decimal", "n / 3 rounded HalfUp by 0.5", ">=", "0.0", "snaps to a point on a Decimal grid")]
    [InlineData("Integer", "n / -3 rounded Floor to 0", "<=", "0", "needs a positive whole divisor")]
    public void EveryOtherIntegerShape_RefusesForItsOwnReason(
        string result, string body, string comparison, string zero, string fragment)
    {
        var run = Run($$"""
            module Test.Shape

            pure Divide(n: Integer): {{result}}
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
        AssertRefusedByZ3ThenSampled(proof);
        Assert.Contains(fragment, proof.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// A <c>rounded</c> over a value that is not a division refuses (#749),
    /// with a reason true of its operand. Over a whole number the one legal
    /// form is a whole <c>by</c> grid, and this tier does not encode it.
    /// </summary>
    [Theory]
    [InlineData("n: Decimal", "Decimal", "n rounded HalfUp to 2", "0.0",
        "`rounded HalfUp to 2` over `Decimal` is not exact under the Decimal→Real encoding")]
    [InlineData("n: Decimal", "Integer", "n rounded Floor to 0", "0",
        "`rounded Floor to 0` over `Decimal` is not exact under the Decimal→Real encoding")]
    [InlineData("n: Integer", "Integer", "n rounded Floor by 10", "0",
        "`rounded Floor by <increment>` over `Integer` is not encoded. This tier encodes the whole-number "
        + "`n / k rounded Floor to 0` alone")]
    public void AStandaloneRounding_RefusesForItsOwnReason(
        string parameter, string result, string body, string zero, string reason)
    {
        var run = Run($$"""
            module Test.Standalone

            pure Round({{parameter}}): {{result}}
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
        AssertRefusedByZ3ThenSampled(proof);
        Assert.Contains(reason, proof.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// The accepted cell, exercised where the floor and the truncation DISAGREE.
    /// The whole soundness argument is that Z3's <c>div</c> is the floor for a
    /// positive divisor, and that the runtime computes the same thing. Floor and
    /// truncation agree for every non-negative dividend, so a grid whose claims
    /// are all non-negative would pass unchanged if the runtime regressed to
    /// truncation.
    /// <para>
    /// Both halves bite. The rows RUN, and truncation gives <c>0</c> and
    /// <c>-2</c> where the floor gives <c>-1</c> and <c>-3</c>. The proof is
    /// discharged by the ENCODER, and it is false under truncation at
    /// <c>n = -1</c>, where the quotient would be <c>0</c>.
    /// </para>
    /// </summary>
    [Fact]
    public void TheFloorOfANegativeDividend_IsNotItsTruncation()
    {
        var run = Run("""
            module Test.NegativeFloor

            pure Third(n: Integer): Integer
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

    /// <summary>
    /// A FALSE claim over the accepted cell. Every other test here asserts a
    /// claim that holds, so nothing re-checked that the tier can still
    /// disprove a division claim. The counter-example must be a real dividend.
    /// </summary>
    [Fact]
    public void AFalseDivisionClaim_Fails()
    {
        var run = Run("""
            module Test.FalseThird

            pure Third(n: Integer): Integer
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

    /// <summary>Z3 proved the claim: Verified, and the sampler never ran.</summary>
    private static void AssertProven(VerificationResult result)
    {
        Assert.Equal(VerificationState.Verified, result.State);
        Assert.Null(result.SampledCases);
    }

    /// <summary>
    /// Z3 refused the claim and the sampler held it: Verified with a sample
    /// count, and the message keeps Z3's refusal for the reader.
    /// </summary>
    private static void AssertRefusedByZ3ThenSampled(VerificationResult result)
    {
        Assert.Equal(VerificationState.Verified, result.State);
        Assert.True(result.SampledCases > 0, $"expected sampled cases, got {result.SampledCases}");
        Assert.Contains("(Z3 refused to prove it: ", result.Message!, StringComparison.Ordinal);
    }

    private VerificationResult Proof(string type, string mode)
    {
        var literal = type == "Decimal" ? "9.0" : "9";
        var expected = type == "Decimal" ? "3.0" : "3";
        var zero = type == "Decimal" ? "0.0" : "0";
        var run = Run($$"""
            module Test.Cell

            pure Third(n: {{type}}): {{type}}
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
