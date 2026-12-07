using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests;

public class WeightedSettlementTests
{
    public static IEnumerable<object[]> NumericAliasCells =>
        from type in new[] { "Integer", "Decimal", "Rational" }
        from depth in new[] { 0, 1, 2 }
        from operation in new[] { "+", "-", "*", "/", "negate", "round", "decimal", "integer", "equal", "order", "identity" }
        select new object[] { type, depth, operation };

    [Fact]
    public void NumericAliasAxes_CoverTheNumericScalarPopulation()
    {
        Assert.Equal(new[] { "Decimal", "Integer", "Rational" },
            Trulic.Compiler.Analysis.SymbolTable.BuiltInTypeNames
                .Where(Trulic.Compiler.Analysis.Binding.ConversionLattice.IsNumeric).Order(StringComparer.Ordinal));
        Assert.Equal(99, NumericAliasCells.Count());
    }

    [Theory]
    [MemberData(nameof(NumericAliasCells))]
    public void NumericAliasOperations_CompileAndExecuteExactly(string type, int depth, string operation)
    {
        var (expression, expected) = operation switch
        {
            "identity" => ("x", "2"),
            "+" => ("x + 2", "4"),
            "-" => ("x - 2", "0"),
            "*" => ("x * 2", "4"),
            "/" => ("x / 2", "1"),
            "negate" => ("-x", "-2"),
            "round" => ("x rounded Floor by 0.3", "1.8"),
            "decimal" => ("x.toDecimalExact()", "2"),
            "integer" => ("x.toIntegerExact()", "2"),
            "equal" => ("if (x == q) { 1 } else { 0 }", "1"),
            "order" => ("if (x < q) { 1 } else { 0 }", "1"),
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        if (operation is "equal" or "order")
            expression = expression.Replace("x", "x" + string.Concat(Enumerable.Repeat(".Value", depth)), StringComparison.Ordinal);
        var directory = Path.Combine(Path.GetTempPath(), "rational-alias-operation-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var parameter = depth == 0 ? type : "Level" + depth;
            var aliases = depth == 0 ? "" : "type Level1: " + type + (depth == 2 ? "\ntype Level2: Level1" : "");
            var compare = operation is "equal" or "order";
            var extraParameter = compare ? ", q: Rational" : "";
            var rows = compare
                ? operation == "equal" ? "(2, 2.0) == 1\n(3, 2.0) == 0" : "(2, 2.5) == 1\n(3, 2.5) == 0"
                : "(2) == " + expected;
            var path = Path.Combine(directory, "Alias.trulic");
            File.WriteAllText(path, $$"""
                module NumericAliasOperation
                {{aliases}}
                pure Calculate(x: {{parameter}}{{extraParameter}}): Rational
                  verify "exact" { {{rows}} }
                { return {{expression}}; }
                """);
            var result = VerifyRunner.RunFiles([path]);
            var errors = result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.True(errors.Length == 0, string.Join("\n", errors.Select(diagnostic => diagnostic.ToString())));
            Assert.NotEmpty(result.Results);
            Assert.All(result.Results, row => Assert.Equal(VerificationState.Verified, row.State));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData("Entitlement(total, secondWeight, divisor) rounded Floor by 0.01", false)]
    [InlineData("total - first + 0.001", true)]
    public void AllocationControls_RefuseLostRemaindersAndOffGridLandings(string second, bool offGrid)
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", "WeightedSettlement.trulic"));
        source = Change(source, "let second = total - first;", "let second = " + second + ";");
        if (!offGrid)
        {
            // A failed concrete row would stop the claim on Allocate from running.
            source = source.Replace("Second: 6.67,", "Second: 6.66,", StringComparison.Ordinal);
            source = Change(source, "First: 0.0, Second: 0.01, ExactFirst: 0.005",
                "First: 0.0, Second: 0.0, ExactFirst: 0.005");
            source = Change(source, """verify "conservation" forall (total, firstWeight, secondWeight)""",
                """verify "conservation" forall (total, firstWeight, secondWeight) where total.Value == 0.01 && firstWeight == 1.0 && secondWeight == 1.0""");
        }
        var directory = Path.Combine(Path.GetTempPath(), "settlement-control-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Control.trulic");
            File.WriteAllText(path, source);
            var result = VerifyRunner.RunFiles([path]);
            Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code.StartsWith("TRULIC2", StringComparison.Ordinal)
                && diagnostic.Severity == DiagnosticSeverity.Error);
            var landings = result.Results.Where(row => row.Claim == ModuleVcClaim.AliasLanding
                && row.TargetFunction == "Examples.WeightedSettlement.Allocate").ToArray();
            Assert.Equal(2, landings.Length);
            Assert.Equal(offGrid ? 1 : 2, landings.Count(row => row.State == VerificationState.Verified));
            Assert.Equal(offGrid ? 1 : 0, landings.Count(row => row.State == VerificationState.Failed));
            var conservation = Assert.Single(result.Results, row => row.EntryName == "forall_Allocate_conservation");
            Assert.Equal(offGrid ? VerificationState.Unverified : VerificationState.Failed, conservation.State);
            if (!offGrid)
                Assert.Equal(CrossCheckKind.Confirmed, conservation.CrossCheck?.Kind);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static string Change(string source, string before, string after)
    {
        var parts = source.Split(before, StringSplitOptions.None);
        Assert.Equal(2, parts.Length);
        return string.Join(after, parts);
    }

    [Fact]
    public void AllocationMutations_AreRetypedAndKilledByTheBusinessRows()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "examples", "WeightedSettlement.trulic");
        var baseline = Trulic.Verification.Mutation.MutationBaseline.Run([path]);
        Assert.True(baseline.IsOk, baseline.IsError ? baseline.Error.ToString() : "");
        using var runner = new Trulic.Verification.Mutation.MutationRunner();
        var report = runner.Run(baseline.Value, new Trulic.Verification.Mutation.MutationRunOptions
        {
            MaxDegreeOfParallelism = 1,
            TargetFilter = target => target is "Examples.WeightedSettlement.Entitlement" or "Examples.WeightedSettlement.Allocate",
        });
        var arithmetic = Assert.Single(report.Variants, variant => variant.Variant.TargetFqn == "Examples.WeightedSettlement.Entitlement"
            && variant.Variant.Op == Trulic.Compiler.Analysis.Mutation.MutationOp.ArithmeticSwap && variant.Variant.Original == "*");
        Assert.Equal(Trulic.Verification.Mutation.MutationVariantOutcome.DistinguishedByAnalysis, arithmetic.Outcome);
        Assert.False(arithmetic.CountsInDenominator);
        Assert.Equal(0, arithmetic.ExecutedRowCount);
        var rounding = Assert.Single(report.Variants, variant => variant.Variant.TargetFqn == "Examples.WeightedSettlement.Allocate"
            && variant.Variant.Op == Trulic.Compiler.Analysis.Mutation.MutationOp.RoundingModeFlip);
        Assert.Equal(Trulic.Verification.Mutation.MutationVariantOutcome.DistinguishedByRowFailure, rounding.Outcome);
        var census = string.Join(", ", report.Variants.GroupBy(variant => variant.Outcome)
            .OrderBy(group => group.Key).Select(group => group.Key + "=" + group.Count()));
        Assert.Equal("DistinguishedByRowFailure=8, DistinguishedByAnalysis=10", census);
        var survivors = report.Variants.Where(variant => variant.Outcome == Trulic.Verification.Mutation.MutationVariantOutcome.Indistinguishable).ToArray();
        Assert.True(survivors.Length == 0, string.Join("\n", survivors.Select(variant => variant.Variant.ToString())));
    }

    [Fact]
    public void ActualAllocation_ProvesAndExecutesItsContract()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "examples", "WeightedSettlement.trulic");
        var result = VerifyRunner.RunFiles([path]);
        var errors = result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join("\n", errors.Select(diagnostic => diagnostic.ToString())));
        Assert.NotEmpty(result.Results);
        Assert.All(result.Results, row => Assert.Null(row.SampledCases));
        var failures = result.Results.Where(row => row.State != VerificationState.Verified).ToArray();
        Assert.True(failures.Length == 0, string.Join("\n", failures.Select(row => row.EntryName + ": " + row.State + " " + row.Message)));
        Assert.Equal(3, result.Results.Count(row => row.EntryName.StartsWith("forall_", StringComparison.Ordinal)));
        foreach (var name in new[] { "forall_Allocate_conservation", "forall_Entitlement_variable_divisor" })
        {
            var claim = Assert.Single(result.Results, row => row.EntryName == name);
            Assert.Equal(CrossCheckKind.Confirmed, claim.CrossCheck?.Kind);
            Assert.True(claim.CrossCheck?.Cases > 0);
        }
        Assert.Equal(2, result.Results.Count(row => row.Claim == ModuleVcClaim.AliasLanding
            && row.TargetFunction == "Examples.WeightedSettlement.Allocate"));
    }
}
