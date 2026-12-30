using System;
using System.IO;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class CompareRulesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-compare-rules-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private (int Exit, string Output) Compare(string source, string right = "Fees.Revised")
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(_root, "Fees.trulic"), "module Fees\n" + source);
        var (exit, output) = CheckCommandTests.RunIn(_root, "compare", "rules", "Fees.Original", right);
        return (exit, output.ReplaceLineEndings("\n").TrimEnd());
    }

    [Fact]
    public void FindsTheFeeAtTheBoundary()
    {
        var result = Compare("""
            pure Original(units: Integer): Integer {
              return units >= 100 ? 10 : 5
              verify "fees" { (99) == 5
                (101) == 10 }
            }
            pure Revised(units: Integer): Integer {
              return units > 100 ? 10 : 5
              verify "fees" { (99) == 5
                (101) == 10 }
            }
            """);
        Assert.Equal((1, """
            Difference confirmed by replay.
            Input: units = 100
            Fees.Original returns 10
            Fees.Revised returns 5
            What should the rule do for this input?
            """.ReplaceLineEndings("\n")), result);
    }

    [Fact]
    public void ReordersByNameAndCountsEachInputOnce()
    {
        Assert.Equal((0, "Distinct inputs with the same answer: 4. This does not prove equivalence."), Compare("""
            pure Original(a: Boolean, b: Boolean): Boolean {
              return a && !b
              verify "example" { (a: true, b: false) == true }
            }
            pure Revised(b: Boolean, a: Boolean): Boolean {
              return !(b || !a)
              verify "example" { (b: true, a: false) == false }
            }
            """));
    }

    [Fact]
    public void TriesTheSecondRulesBoundaryAcrossModules()
    {
        File.WriteAllText(Path.Combine(_root, "Other.trulic"), """
            module Other
            pure Revised(n: Integer): Integer {
              return n == 456789 ? 8 : 5
              verify "example" { (2) == 5 }
            }
            """);
        Assert.Equal((1, """
            Difference confirmed by replay.
            Input: n = 456789
            Fees.Original returns 5
            Other.Revised returns 8
            What should the rule do for this input?
            """.ReplaceLineEndings("\n")), Compare("""
            pure Original(n: Integer): Integer {
              return 5
              verify "example" { (2) == 5 }
            }
            """, "Other.Revised"));
    }

    [Fact]
    public void PreservesBothRejectionPayloadsWhenTryingSmallerInputs()
    {
        Assert.Equal((1, """
            Difference confirmed by replay.
            Input: n = 111
            Fees.Original rejects Fees.Limit.High(111)
            Fees.Revised rejects Fees.Limit.High(100)
            What should the rule do for this input?
            """.ReplaceLineEndings("\n")), Compare("""
            error Limit { High(Max: Integer) }
            pure Original(n: Integer): Integer rejects Limit
              check n <= 0 rejects Limit.High(n)
            {
              return n
              verify "example" { (111) rejects Limit.High(111) }
              verify "accepted" { (0) == 0 }
            }
            pure Revised(n: Integer): Integer rejects Limit
              check n <= 0 rejects Limit.High(100)
            {
              return n
              verify "example" { (111) rejects Limit.High(100) }
              verify "accepted" { (0) == 0 }
            }
            """));
    }

    [Fact]
    public void ShowsOriginalAndReducedInputForReturnVersusRejection()
    {
        Assert.Equal((1, """
            Difference confirmed by replay.
            Original input: n = 111
            Input: n = 0
            Fees.Original returns 5
            Fees.Revised rejects Fees.Limit.High
            What should the rule do for this input?
            """.ReplaceLineEndings("\n")), Compare("""
            error Limit { High }
            pure Original(n: Integer): Integer {
              return 5
              verify "example" { (111) == 5 }
            }
            pure Revised(n: Integer): Integer rejects Limit
              check n < 0 rejects Limit.High
            {
              return 5
              verify "example" { (111) rejects Limit.High }
              verify "accepted" { (-1) == 5 }
            }
            """));
    }

    [Theory]
    [InlineData("count: Integer", "Incompatible inputs. Match parameter names and declared types in both rules.")]
    [InlineData("n: Decimal", "Incompatible inputs. Match parameter names and declared types in both rules.")]
    [InlineData("n: @Secret Integer", "The comparison would disclose protected evidence.")]
    public void RefusesIncompatibleOrProtectedInputs(string parameter, string reason)
    {
        Assert.Equal((2, "Comparison incomplete. " + reason), Compare($$"""
            tag Secret propagates redacts
            pure Original(n: Integer): Boolean {
              return n > 10
              verify "example" { (0) == false }
            }
            pure Revised({{parameter}}): Boolean {
              return true
              verify "example" { (0) == true }
            }
            """));
    }

    [Fact]
    public void MatchingOverflowsCannotEstablishAgreement()
    {
        Assert.Equal((2, "Comparison incomplete. The evaluator could not complete the sample."), Compare("""
            pure Original(n: Integer): Integer {
              return n + 1
              verify "example" { (0) == 1 }
            }
            pure Revised(n: Integer): Integer {
              return 1 + n
              verify "example" { (0) == 1 }
            }
            """));
    }
}
