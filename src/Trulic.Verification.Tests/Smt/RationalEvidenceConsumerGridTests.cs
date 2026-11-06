using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public class RationalEvidenceConsumerGridTests
{
    [Fact]
    public void DroppedPathConstraint_CannotCertifyARationalRowWitness()
    {
        var module = TrulicParser.Parse("""
            module RationalPathEvidence
            pure Compute(code: String, x: Rational): Integer
              verify "zero" { ("a", 0.0) == 0 }
            {
              if (code.startsWith("a") && !code.startsWith("a")) {
                return table (x) { (_) => 1 };
              }
              return 0;
            }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var result = Assert.Single(ModuleVcGenerator.Run([module], ["path.trulic"]).Results,
            row => row.Claim == ModuleVcClaim.DecisionTableReachability);
        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, result.Reason);
    }
    [Theory]
    [InlineData("x == 0.0 && x.toDecimalExact() == 0.0")]
    [InlineData("!(x != 0.0 || x.toDecimalExact() != 0.0)")]
    public void ShortCircuitGuard_ProtectsExactConversion(string guard)
    {
        var module = TrulicParser.Parse($$"""
            module GuardedConversion
            pure Compute(x: Rational): Integer
              verify "zero" { (0.0) == 1 }
            {
              if ({{guard}}) { return table (x) { (_) => 1 }; }
              return 0;
            }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var results = ModuleVcGenerator.Run([module], ["guard.trulic"]).Results;
        var tables = results.Where(r => r.Claim is ModuleVcClaim.DecisionTableReachability
            or ModuleVcClaim.DecisionTableCoverage).ToArray();
        Assert.Equal(2, tables.Length);
        Assert.All(tables, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    public static IEnumerable<object[]> Cells =>
        from predicate in new[] { "x * x == 2.0", "3 * x == 1.0" }
        from consumer in new[] { "alias", "match", "table", "reach", "rejection", "transition" }
        select new object[] { predicate, consumer };

    [Theory]
    [MemberData(nameof(Cells))]
    public void AlgebraicOnlyModels_AreNeverConcreteEvidence(string predicate, string consumer)
    {
        var definition = consumer switch
        {
            "alias" => $$"""
                type Nonroot: Rational check !({{predicate.Replace("x", "value", StringComparison.Ordinal)}}) rejects OutOfRange("root")
                pure Compute(x: Rational): Nonroot
                  verify "zero" { (0.0) == Nonroot(0.0) }
                { return x; }
                """,
            "match" => $$"""
                pure Compute(x: Rational): Boolean
                  verify "zero" { (0.0) == false }
                { return match x { _ when !({{predicate}}) => false }; }
                """,
            "table" => $$"""
                pure Compute(x: Rational): Integer
                  verify "zero" { (0.0) == 0 }
                {
                  if ({{predicate}}) { return table (x) { (< 0.0) => 1 }; }
                  return 0;
                }
                """,
            "reach" => $$"""
                pure Compute(x: Rational): Integer
                  verify "zero" { (0.0) == 0 }
                {
                  if ({{predicate}}) { return table (x) { (_) => 1 }; }
                  return 0;
                }
                """,
            "rejection" => $$"""
                error Failure { Root }
                pure Compute(x: Rational): Boolean
                  rejects Failure
                  verify "zero" {
                    (0.0) == false
                    (1.0 / 3.0) rejects Failure.Root
                  }
                { if ({{predicate}}) { reject Failure.Root; } return false; }
                """,
            "transition" => $$"""
                error Failure { Root }
                union State {
                  Start
                  Done
                  transitions {
                    Move(x: Rational) {
                      Start => Done when {{predicate}}
                      otherwise rejects Failure.Root
                    }
                    verify "move" {
                      Move(Start, 0.0) rejects Failure.Root
                      Move(Start, 1.0 / 3.0) == Done
                    }
                  }
                }
                """,
            _ => throw new InvalidOperationException(),
        };
        var module = TrulicParser.Parse("module RationalEvidenceGrid\n" + definition);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var claim = consumer switch
        {
            "alias" => ModuleVcClaim.AliasLanding,
            "match" => ModuleVcClaim.MatchExhaustivenessUnderGuards,
            "reach" => ModuleVcClaim.DecisionTableReachability,
            "rejection" => ModuleVcClaim.RejectionCompleteness,
            "transition" => ModuleVcClaim.TransitionArrowReachability,
            _ => ModuleVcClaim.DecisionTableCoverage,
        };
        var results = ModuleVcGenerator.Run([module], ["grid.trulic"]).Results;
        var result = Assert.Single(results, r => r.Claim == claim);
        var algebraic = predicate.StartsWith("x", StringComparison.Ordinal);
        var expected = consumer switch
        {
            "rejection" => algebraic ? VerificationState.Refused : VerificationState.Verified,
            "reach" or "transition" => algebraic ? VerificationState.Unverified : VerificationState.Verified,
            _ => algebraic ? VerificationState.Unverified : VerificationState.Failed,
        };
        Assert.Equal(expected, result.State);
    }
}

