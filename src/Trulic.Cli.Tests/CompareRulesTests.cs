using System;
using System.IO;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class CompareRulesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-compare-rules-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private (int Exit, string Output) Compare(string source, string right = "Fees.Revised", bool reverse = false)
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(_root, "Fees.trulic"), "module Fees\n" + source);
        var (exit, output) = CheckCommandTests.RunIn(_root, "compare", "rules",
            reverse ? right : "Fees.Original", reverse ? "Fees.Original" : right);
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

    [Theory]
    [InlineData(false, "Fees.Original rejects Fees.Limit.High(111)", "Fees.Revised rejects Fees.Limit.High(100)")]
    [InlineData(true, "Fees.Revised rejects Fees.Limit.High(100)", "Fees.Original rejects Fees.Limit.High(111)")]
    public void PreservesBothRejectionPayloadsWhenTryingSmallerInputs(bool reverse, string left, string right)
    {
        Assert.Equal((1, $"""
            Difference confirmed by replay.
            Input: n = 111
            {left}
            {right}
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
            """, reverse: reverse));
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

    [Theory]
    [InlineData("Fees.Direct")]
    [InlineData("Fees.Forwarded")]
    public void WithholdsProtectedRejections(string rule)
    {
        Assert.Equal((2, "Comparison incomplete. The comparison would disclose protected evidence."), Compare("""
            tag Secret propagates redacts
            @Secret const SecretLimit: Integer = 42
            error Limit { High(Max: Integer) }
            pure Original(n: Integer): Integer rejects Limit {
              if (n > 0) { reject Limit.High(100) }
              return n
              verify "fee" { (1) rejects Limit.High(100)
                (0) == 0 }
            }
            pure Direct(n: Integer): Integer rejects Limit {
              if (n > 0) { reject Limit.High(SecretLimit) }
              return n
              verify "fee" { (1) rejects Limit.High(42)
                (0) == 0 }
            }
            pure Forwarded(n: Integer): Integer rejects Limit {
              return Direct(n)
              verify "fee" { (1) rejects Limit.High(42)
                (0) == 0 }
            }
            """, rule));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithholdsRejectionPayloadsFromImportedTypeChecks(bool record)
    {
        var declaration = record ? """
            shape Small {
              Value: Integer
              check Value <= 10 rejects Limit.High(SecretLimit)
            }
            """ : """
            type Small: Integer
              check value <= 10 rejects Limit.High(SecretLimit)
              verify "range" { (10) == 10
                (11) rejects Limit.High }
            """;
        File.WriteAllText(Path.Combine(_root, "Limits.trulic"), $$"""
            module Limits
            tag Secret propagates redacts
            @Secret const SecretLimit: Integer = 42
            error Limit { High(Max: Integer) }
            {{declaration}}
            """);
        var value = record ? "Small { Value: n }" : "n";
        Assert.Equal((2, "Comparison incomplete. The comparison would disclose protected evidence."), Compare($$"""
            import Limits
            pure Original(n: Integer): Small rejects Limit {
              return {{value}}
              verify "fee" { (10) {{(record ? "is { Value: 10 }" : "== 10")}}
                (11) rejects Limit.High }
            }
            pure Revised(n: Integer): Small rejects Limit
              check n <= 5 rejects Limit.High(100)
            {
              return {{value}}
              verify "fee" { (1) {{(record ? "is { Value: 1 }" : "== 1")}}
                (6) rejects Limit.High(100) }
            }
            """));
    }

    [Fact]
    public void AProtectedRejectionOutsideTheInputDomainDoesNotHideValidAnswers()
    {
        Assert.Equal((1, """
            Difference confirmed by replay.
            Input: n = 0
            Fees.Original returns 0
            Fees.Revised returns 1
            What should the rule do for this input?
            """.ReplaceLineEndings("\n")), Compare("""
            tag Secret propagates redacts
            @Secret const SecretLimit: Integer = 42
            error Limit { High(Max: Integer) }
            type Small: Integer
              check value <= 10 rejects Limit.High(SecretLimit)
              verify "range" { (10) == 10
                (11) rejects Limit.High }
            pure Original(n: Small): Integer {
              return n
              verify "fee" { (1) == 1 }
            }
            pure Revised(n: Small): Integer {
              return n + 1
              verify "fee" { (1) == 2 }
            }
            """));
    }

    [Theory]
    [InlineData("Small", "max", 42)]
    [InlineData("Small", "max > 40 ? 1 : 2", 1)]
    [InlineData("Helper", "max > 40 ? 1 : 2", 1)]
    public void WithholdsAnswersThatDependOnAProtectedRejection(string subject, string answer, int expected)
    {
        Assert.Equal((2, "Comparison incomplete. The comparison would disclose protected evidence."), Compare($$"""
            tag Secret propagates redacts
            @Secret const SecretLimit: Integer = 42
            error Limit { High(Max: Integer) }
            type Small: Integer
              check value <= 10 rejects Limit.High(SecretLimit)
              verify "range" { (10) == 10
                (11) rejects Limit.High }
            pure Helper(n: Integer): Small rejects Limit {
              return n
              verify "fee" { (10) == 10
                (11) rejects Limit.High }
            }
            pure Original(n: Integer): Integer {
              return match {{subject}}(n) {
                Limit.High(max) => {{answer}}
                _ => 0
              }
              verify "fee" { (10) == 0
                (11) == {{expected}} }
            }
            pure Revised(n: Integer): Integer {
              return 0
              verify "fee" { (1) == 0 }
            }
            """));
    }

    [Fact]
    public void KeepsTheDifferenceWhenASmallerInputOverflowsItsTypeCheck()
    {
        Assert.Equal((1, """
            Difference confirmed by replay.
            Input: n = 10
            Fees.Original returns 10
            Fees.Revised returns 5
            What should the rule do for this input?
            """.ReplaceLineEndings("\n")), Compare("""
            type Tricky: Integer
              check (10 - value) * 1000000000000000000 <= 0 rejects Invalid
              verify "range" {
                (10) == 10
                (9) rejects Tricky.Invalid
              }
            pure Original(n: Tricky): Integer {
              return n >= 10 ? 10 : 5
              verify "fee" { (10) == 10 }
            }
            pure Revised(n: Tricky): Integer {
              return n > 10 ? 10 : 5
              verify "fee" { (10) == 5 }
            }
            """));
    }

    [Theory]
    [InlineData("high ? n : 1", "Fees.Revised raised ArithmeticOverflow.")]
    [InlineData("n + 1", "Fees.Original and Fees.Revised raised ArithmeticOverflow.")]
    [InlineData("(n / 2).toIntegerExact() + 1", "Fees.Original raised NonRepresentableConversion. Fees.Revised raised ArithmeticOverflow.")]
    public void ReportsEachFaultWithoutClaimingAgreement(string expression, string diagnostic)
    {
        Assert.Equal((2, $"Comparison incomplete. {diagnostic} Distinct inputs with the same answer: 1."), Compare($$"""
            pure Original(high: Boolean): Integer {
              let n = high ? 9223372036854775807 : 0
              return {{expression}}
              verify "example" { (false) == 1 }
            }
            pure Revised(high: Boolean): Integer {
              let n = high ? 9223372036854775807 : 0
              return n + 1
              verify "example" { (false) == 1 }
            }
            """));
    }

    [Fact]
    public void GivesTheDrawLimitAndCountWhenTheSampleCannotFill()
    {
        Assert.Equal((2, "Comparison incomplete. Fees.Original: draw limit reached. Distinct inputs with the same answer: 2."), Compare("""
            type Country: String
              check value == "SE" || value == "NO" rejects Outside
              verify "countries" {
                ("SE") == "SE"
                ("NO") == "NO"
                ("FR") rejects Country.Outside
              }
            pure Original(country: Country): Country {
              return country
              verify "example" { ("SE") == "SE" }
            }
            pure Revised(country: Country): Country {
              return country
              verify "example" { ("NO") == "NO" }
            }
            """));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ComparesConcreteRecordsBehindTheSameTrait(bool extra, bool reverse)
    {
        File.WriteAllText(Path.Combine(_root, "Contract.trulic"), """
            module Contract
            trait Billable { Total: Integer }
            """);
        File.WriteAllText(Path.Combine(_root, "Other.trulic"), $$"""
            module Other
            import Contract
            shape Bill : Billable {
              Total: Integer
              {{(extra ? "Extra: Integer" : "")}}
            }
            pure Revised(flag: Boolean): Billable {
              return Bill { Total: 5{{(extra ? ", Extra: 10" : "")}} }
              verify "fee" { (false) is { Total: 5 } }
            }
            """);
        const string first = "Fees.Original returns Fees.Bill { Total: 5 }";
        var second = extra ? "Other.Revised returns Other.Bill { Total: 5, Extra: 10 }"
            : "Other.Revised returns Other.Bill { Total: 5 }";
        Assert.Equal((1, $"""
            Difference confirmed by replay.
            Input: flag = false
            {(reverse ? second : first)}
            {(reverse ? first : second)}
            What should the rule do for this input?
            """.ReplaceLineEndings("\n")), Compare("""
            import Contract
            shape Bill : Billable { Total: Integer }
            pure Original(flag: Boolean): Billable {
              return Bill { Total: 5 }
              verify "fee" { (false) is { Total: 5 } }
            }
            """, "Other.Revised", reverse));
    }

    [Fact]
    public void ShowsTheEmptyArgumentList()
    {
        Assert.Equal((1, """
            Difference confirmed by replay.
            Input: ()
            Fees.Original returns 1
            Fees.Revised returns 2
            What should the rule do for this input?
            """.ReplaceLineEndings("\n")), Compare("""
            pure Original(): Integer {
              return 1
              verify "fee" { () == 1 }
            }
            pure Revised(): Integer {
              return 2
              verify "fee" { () == 2 }
            }
            """));
    }

    [Theory]
    [InlineData("--bogus")]
    [InlineData("--", "unexpected")]
    public void RefusesExtraArguments(params string[] args)
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(_root, "Fees.trulic"), """
            module Fees
            pure Fee(): Integer {
              return 1
              verify "fee" { () == 1 }
            }
            """);
        var result = CheckCommandTests.RunIn(_root, ["compare", "rules", "Fees.Fee", "Fees.Fee", .. args]);
        Assert.Equal((2, "Invalid arguments. See trulic compare rules --help." + Environment.NewLine), result);
    }
}
