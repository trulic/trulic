using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

public class RationalVerificationPipelineTests
{
    [Fact]
    public void ExplicitCheckedElements_CompileProveAndExecute()
    {
        var directory = Path.Combine(Path.GetTempPath(), "checked-elements-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "Elements.trulic"), """
                module ExplicitCheckedElements
                type Amount: Rational check value >= 0 rejects OutOfRange("negative")
                  verify "domain" {
                    (1) == 1
                    (-1) rejects OutOfRange
                  }
                pure Normalize(xs: List<Rational>): List<Amount>
                  verify "both paths" { ([-1, 1 / 3]) == [0, 1 / 3] }
                { return xs.map(x => if (x >= 0) { Amount(x) } else { Amount(0) }); }
                """);
            var run = VerifyRunner.Run(directory);
            Assert.DoesNotContain(run.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
            Assert.Equal(3, run.Results.Count(row => row.Claim == ModuleVcClaim.None));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    public static IEnumerable<object[]> NumericPatternCells =>
        from type in Trulic.Compiler.Analysis.SymbolTable.BuiltInTypeNames
            .Where(Trulic.Compiler.Analysis.Binding.ConversionLattice.IsNumeric)
        from alias in new[] { false, true }
        from table in new[] { false, true }
        select new object[] { type, alias, table };

    [Fact]
    public void NumericPatternPopulation_IsTheWholeNumericCross() =>
        Assert.Equal(12, NumericPatternCells.Count());

    [Theory]
    [MemberData(nameof(NumericPatternCells))]
    public void NumericPatterns_CompileVerifyAndExecute(string type, bool alias, bool table)
    {
        var declaration = alias ? "type Number: " + type : "";
        var parameter = alias ? "Number" : type;
        var expression = table
            ? "table (x) { (< 0) => -1, (0) => 0, (_) => 1 }"
            : "match x { < 0 => -1, 0 => 0, _ => 1 }";
        var directory = Path.Combine(Path.GetTempPath(), "numeric-pattern-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "Pattern.trulic"), $$"""
                module NumericPatternAcceptance
                {{declaration}}
                pure Sign(x: {{parameter}}): Integer
                  verify "all arms" {
                    (-1) == -1
                    (0) == 0
                    (1) == 1
                  }
                { return {{expression}}; }
                """);
            var run = VerifyRunner.Run(directory);
            Assert.DoesNotContain(run.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            Assert.Equal(3, run.Results.Count(row => row.Claim == ModuleVcClaim.None));
            Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void ExactEntitlementAndSettlement_CompileProveAndExecute()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rational-verification-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "Allocation.trulic"), """
                module RationalAllocation
                type Positive: Rational check value > 0.0 rejects OutOfRange("not positive")
                  verify "domain" {
                    (1.0) == 1.0
                    (0.0) rejects OutOfRange
                  }
                type Settleable: Rational check value >= 0.0 && value <= 1000.0 rejects OutOfRange("outside settlement")
                  verify "domain" {
                    (0.0) == 0.0
                    (-1.0) rejects OutOfRange
                    (1001.0) rejects OutOfRange
                  }
                type Money: Decimal check value >= 0.0 rejects OutOfRange("negative money")
                  verify "domain" {
                    (0.0) == 0.0
                    (-1.0) rejects OutOfRange
                  }
                pure Share(amount: Rational, weight: Rational, total: Positive): Rational
                  verify "third" { (1.0, 1.0, 3.0) == 1.0 / 3.0 }
                { return amount * weight / total; }
                pure Conserves(amount: Rational, weight: Rational, total: Positive): Boolean
                  verify "third" { (1.0, 1.0, 3.0) == true }
                  verify "exact" forall (amount, weight, total) { (amount, weight, total) == true }
                { return Share(amount, weight, total) * total == amount * weight; }
                pure Settle(amount: Settleable): Money
                  verify "cent" { (1.0 / 3.0) == Money(0.33) }
                { return (amount rounded Floor by 0.01).toDecimalExact(); }
                """);
            var run = VerifyRunner.Run(directory);
            Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            var executed = run.Results.Where(r => r.EntryName is "Share_third" or "Conserves_third" or "Settle_cent").ToArray();
            Assert.Equal(3, executed.Length);
            Assert.All(executed, row => Assert.Equal(VerificationState.Verified, row.State));
            Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}

