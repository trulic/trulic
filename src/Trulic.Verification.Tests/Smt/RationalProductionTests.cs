using Xunit;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;

namespace Trulic.Verification.Tests.Smt;

public class RationalProductionTests
{
    [Fact]
    public void Inhabitation_NeedsOneDefinedWitnessNotUniversalArithmetic()
    {
        var module = TrulicParser.Parse("""
            module DefinedExistential
            type Small: Integer check value * value <= 100 rejects OutOfRange("large")
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var result = Assert.Single(ModuleVcGenerator.Run([module], ["existential.trulic"]).Results,
            row => row.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(VerificationState.Verified, result.State);
        Assert.NotNull(result.Witness);
    }

    [Theory]
    [InlineData("Integer", "r")]
    [InlineData("Decimal", "r")]
    [InlineData("Integer", "r / 2")]
    [InlineData("Decimal", "r / 2")]
    [InlineData("Integer", "r rounded Floor to 0")]
    [InlineData("Decimal", "r rounded Floor to 0")]
    public void NumericSlot_RefusesImplicitRationalRepresentation(string representation, string term)
    {
        var module = TrulicParser.Parse($$"""
            module RationalSlotEvidence
            pure Constant(x: {{representation}}): Integer
              verify "zero" { (0) == 1 }
              verify "constant" forall (r: Rational) { ({{term}}) == 1 }
            { return 1; }
            """);
        Assert.Contains(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        var result = ProofDischargeEngine.Discharge(function.ForallBlocks[0], function, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, result.Outcome);
    }

    [Theory]
    [InlineData("")]
    [InlineData("when x.toDecimalExact() >= 0.0")]
    [InlineData("when x.toDecimalExact() == 0.0")]
    public void TransitionInvariant_CannotProvePastAnUnsafeConversion(string guard)
    {
        var module = TrulicParser.Parse($$"""
            module RationalInvariantConversion
            error Failure { Guard }
            type Nonnegative: Rational check value >= 0.0 rejects OutOfRange("negative")
            union Phase { Open }
            shape Wallet {
              Status: Phase
              Balance: Decimal
              check Balance >= 0.0 rejects Negative
              example Zero { Status: Phase.Open, Balance: 0.0 }
              transitions on Status {
                Set(x: Nonnegative) {
                  Open => Open {{guard}} with { Balance: x.toDecimalExact() }
                  {{(guard.Length > 0 ? "otherwise rejects Failure.Guard" : "")}}
                }
                verify "zero" { Set(Wallet.Zero, 0.0) is { Balance: 0.0 } }
              }
            }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var result = Assert.Single(ModuleVcGenerator.Run([module], ["invariant.trulic"]).Results,
            row => row.Claim == ModuleVcClaim.InvariantPreservation);
        Assert.Equal(VerificationState.Refused, result.State);
    }

    [Fact]
    public void GenericSeed_CannotProvePastAnUnsafeConversion()
    {
        var module = TrulicParser.Parse("""
            module RationalSeedConversion
            shape Wallet<T> {
              Balance: Decimal
              check Balance >= 0.0 rejects Negative
              transitions {
                init { Balance: (100000000000000000000000000000.0).toDecimalExact() }
              }
            }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var result = Assert.Single(ModuleVcGenerator.Run([module], ["seed.trulic"]).Results,
            row => row.EntryName.StartsWith("vc.seed.", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Unverified, result.State);
    }

    [Fact]
    public void StructuredWitness_ReplaysEveryRationalField()
    {
        var module = TrulicParser.Parse("""
            module RationalStructuredWitness
            shape Pair {
              Amount: Rational
              Rate: Rational
              Reserve: Rational
            }
            pure Product(pair: Pair): Rational
              verify "zero" { (Pair { Amount: 0.0, Rate: 1.0, Reserve: 1.0 }) == 0.0 }
              verify "wrong product" forall (pair) where pair.Amount == 1.0 && pair.Rate == 1.0 { (pair) == 0.0 }
            { return pair.Amount * pair.Rate; }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        var result = ProofDischargeEngine.Discharge(function.ForallBlocks[0], function, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, result.Outcome);
        var pair = Assert.IsType<WitnessModel>(result.Witness!.Fields!["pair"]);
        Assert.Equal(new[] { "Amount", "Rate", "Reserve" }, pair.Fields!.Keys.Order());
    }
    [Theory]
    [InlineData("Integer", "value > 9223372036854775807", VerificationState.Failed)]
    [InlineData("Decimal", "3 * value == 1.0", VerificationState.Failed)]
    [InlineData("Rational", "3 * value == 1.0", VerificationState.Verified)]
    [InlineData("Rational", "value > 79228162514264337593543950335.0", VerificationState.Verified)]
    public void Inhabitation_UsesTheActualNumericDomain(string type, string condition, VerificationState expected)
    {
        var module = TrulicParser.Parse($$"""
            module NumericInhabitation
            type Restricted: {{type}} check {{condition}} rejects OutOfRange("outside")
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var result = Assert.Single(ModuleVcGenerator.Run([module], ["domains.trulic"]).Results,
            row => row.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(expected, result.State);
    }
    [Theory]
    [InlineData("0.00000000000000000000000000001")]
    [InlineData("-0.00000000000000000000000000001")]
    public void DecimalContextLiteral_RequiresExactRepresentation(string literal)
    {
        var module = TrulicParser.Parse($$"""
            module RationalLiteralRepresentation
            pure Value(x: Rational): Decimal
              verify "invalid literal" { (0.0) == 0.0 }
              verify "sign" forall (x) { (x) != 0.0 }
            { return {{literal}}; }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        Assert.Equal(ProofDischargeEngine.Outcome.Refused,
            ProofDischargeEngine.Discharge(function.ForallBlocks[0], function, module).Outcome);
        var sample = ConjectureSampler.Sample(function.ForallBlocks[0], function, module, 123, 20);
        Assert.Equal(ConjectureSampler.Outcome.Failed, sample.Outcome);
        Assert.Equal(1, sample.CasesRun);
        Assert.Contains("non-representable conversion", sample.Detail, StringComparison.Ordinal);
    }
    [Fact]
    public void AliasLanding_CannotProvePastAnUnsafeRepresentationConversion()
    {
        var module = TrulicParser.Parse("""
            module RationalUnsafeLanding
            type Nonnegative: Rational check value >= 0.0 rejects OutOfRange("negative")
            type Money: Decimal check value >= 0.0 rejects OutOfRange("negative")
            pure Settle(x: Nonnegative): Money
              verify "zero" { (0.0) == Money(0.0) }
            { return x.toDecimalExact(); }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var result = Assert.Single(ModuleVcGenerator.Run([module], ["unsafe.trulic"]).Results,
            row => row.Claim == ModuleVcClaim.AliasLanding);
        Assert.Equal(VerificationState.Refused, result.State);
    }
    public static IEnumerable<object[]> RoundingCells
    {
        get
        {
            var inputs = new[] { "-0.25", "-0.15", "-0.05", "0.0", "0.05", "0.15", "0.25" };
            var expectations = new Dictionary<string, string[]>
            {
                ["Floor"] = ["-0.3", "-0.2", "-0.1", "0.0", "0.0", "0.1", "0.2"],
                ["Ceiling"] = ["-0.2", "-0.1", "0.0", "0.0", "0.1", "0.2", "0.3"],
                ["Truncate"] = ["-0.2", "-0.1", "0.0", "0.0", "0.0", "0.1", "0.2"],
                ["Away"] = ["-0.3", "-0.2", "-0.1", "0.0", "0.1", "0.2", "0.3"],
                ["HalfUp"] = ["-0.3", "-0.2", "-0.1", "0.0", "0.1", "0.2", "0.3"],
                ["HalfDown"] = ["-0.2", "-0.1", "0.0", "0.0", "0.0", "0.1", "0.2"],
                ["HalfEven"] = ["-0.2", "-0.2", "0.0", "0.0", "0.0", "0.2", "0.2"],
            };
            foreach (var (mode, values) in expectations)
            {
                Assert.Equal(inputs.Length, values.Length);
                for (var index = 0; index < inputs.Length; index++)
                    yield return [mode, inputs[index], values[index]];
            }
        }
    }

    [Theory]
    [MemberData(nameof(RoundingCells))]
    public void GridRounding_ProvesEverySignedMode(string mode, string input, string expected)
    {
        var module = TrulicParser.Parse($$"""
            module RationalRoundingProof
            pure Settle(x: Rational): Rational
              verify "zero" { (0.0) == 0.0 }
              verify "point" forall (x) where x == {{input}} { (x) == {{expected}} }
            { return x rounded {{mode}} by 0.1; }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        Assert.Equal(ProofDischargeEngine.Outcome.Verified,
            ProofDischargeEngine.Discharge(function.ForallBlocks[0], function, module).Outcome);
    }

    [Theory]
    [InlineData(false, ProofDischargeEngine.Outcome.Verified)]
    [InlineData(true, ProofDischargeEngine.Outcome.Refused)]
    public void HugeValue_IsLegalUntilExplicitBoundedConversion(bool convert, ProofDischargeEngine.Outcome expected)
    {
        const string huge = "10000000000000000000000000000000000000001.0";
        var expression = convert ? $"(x * {huge}).toDecimalExact()" : $"x * {huge}";
        var module = TrulicParser.Parse($$"""
            module RationalHugeProof
            pure Huge(x: Rational): {{(convert ? "Decimal" : "Rational")}}
              verify "zero" { (0.0) == 0.0 }
              verify "positive" forall (x) where x == 1.0 { (x) > 0.0 }
            { return {{expression}}; }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        Assert.Equal(expected, ProofDischargeEngine.Discharge(function.ForallBlocks[0], function, module).Outcome);
    }
    [Fact]
    public void RationalDomain_IsRealWithoutDecimalBounds()
    {
        using var context = new Microsoft.Z3.Context();
        Assert.Equal(context.RealSort, SmtTypeMapping.SortFor(context, "Rational"));
        Assert.Null(SmtTypeMapping.DecimalDomain("Rational"));
        Assert.NotNull(SmtTypeMapping.DecimalDomain("Decimal"));
    }

    [Theory]
    [InlineData("x * 3 / 3", ProofDischargeEngine.Outcome.Verified)]
    [InlineData("x * 3 / 2", ProofDischargeEngine.Outcome.Failed)]
    public void ActualRationalClaim_HasExactOutcome(string expression, ProofDischargeEngine.Outcome expected)
    {
        var module = TrulicParser.Parse($$"""
            module RationalClaims
            pure Identity(x: Rational): Rational
              verify "example" { (0.0) == 0.0 }
              verify "identity" forall (x) { (x) == x }
            { return {{expression}}; }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        var result = ProofDischargeEngine.Discharge(function.ForallBlocks[0], function, module);
        Assert.Equal(expected, result.Outcome);
    }
    [Theory]
    [InlineData("x * x == 2.0", ProofDischargeEngine.Outcome.Unverified)]
    [InlineData("3 * x == 1.0", ProofDischargeEngine.Outcome.Failed)]
    public void Counterexample_RequiresRationalInputs(string predicate, ProofDischargeEngine.Outcome expected)
    {
        var module = TrulicParser.Parse($$"""
            module RationalWitness
            pure Predicate(x: Rational): Boolean
              verify "example" { (0.0) == false }
              verify "absence" forall (x) { (x) == false }
            { return {{predicate}}; }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        var result = ProofDischargeEngine.Discharge(function.ForallBlocks[0], function, module);
        Assert.Equal(expected, result.Outcome);
    }

    [Theory]
    [InlineData("x / 3 * 3 == x", ConjectureSampler.Outcome.Verified)]
    [InlineData("x != 1.0 / 1000003.0", ConjectureSampler.Outcome.Failed)]
    public void Sampler_UsesExactFractionsAndRareDenominators(string predicate, ConjectureSampler.Outcome expected)
    {
        var module = TrulicParser.Parse($$"""
            module RationalSamples
            pure Property(x: Rational): Boolean
              verify "example" { (0.0) == true }
              verify "property" forall (x) { (x) == true }
            { return {{predicate}}; }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        var result = ConjectureSampler.Sample(function.ForallBlocks[0], function, module, 123, 200);
        Assert.Equal(expected, result.Outcome);
        Assert.Equal(123UL, result.Seed);
        Assert.True(result.CasesRun > 0);
        if (expected == ConjectureSampler.Outcome.Verified) Assert.Equal(200, result.CasesRun);
    }

    [Theory]
    [InlineData("value * value == 2.0", VerificationState.Unverified)]
    [InlineData("3 * value == 1.0", VerificationState.Verified)]
    public void Inhabitation_RequiresRationalWitness(string condition, VerificationState expected)
    {
        var module = TrulicParser.Parse($$"""
            module RationalInhabitation
            type Restricted: Rational check {{condition}} rejects OutOfRange("outside the check")
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var result = Assert.Single(ModuleVcGenerator.Run([module], ["RationalInhabitation.trulic"]).Results,
            r => r.Claim == ModuleVcClaim.CheckSatisfiability);
        Assert.Equal(expected, result.State);
    }

    [Theory]
    [InlineData("(x rounded Floor by 0.01).toDecimalExact()", ProofDischargeEngine.Outcome.Verified)]
    [InlineData("x.toDecimalExact()", ProofDischargeEngine.Outcome.Refused)]
    public void DecimalConversion_RequiresExactRepresentation(string expression, ProofDischargeEngine.Outcome expected)
    {
        var module = TrulicParser.Parse($$"""
            module RationalSettlement
            pure Settle(x: Rational): Decimal
              verify "example" { (0.0) == 0.0 }
              verify "nonnegative" forall (x) where x >= 0.0 && x <= 1000.0 { (x) >= 0.0 }
            { return {{expression}}; }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        Assert.Equal(expected, ProofDischargeEngine.Discharge(function.ForallBlocks[0], function, module).Outcome);
    }

    [Fact]
    public void Sampler_ExecutesExplicitExactSettlement()
    {
        var module = TrulicParser.Parse("""
            module RationalSampleSettlement
            pure Settle(x: Rational): Decimal
              verify "example" { (0.0) == 0.0 }
              verify "grid" forall (x) where x >= -1000.0 && x <= 1000.0 { (x) == (x rounded Floor by 0.01).toDecimalExact() }
            { return (x rounded Floor by 0.01).toDecimalExact(); }
            """);
        var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        var result = ConjectureSampler.Sample(function.ForallBlocks[0], function, module, 123, 200);
        Assert.Equal(ConjectureSampler.Outcome.Verified, result.Outcome);
        Assert.Equal(199, result.CasesRun);
    }

    [Theory]
    [InlineData("amount * rate", VerificationState.Verified)]
    [InlineData("0.0 - amount * rate", VerificationState.Failed)]
    public void NonnegativeProduct_LandsFromTypedInputChecks(string expression, VerificationState expected)
    {
        var module = TrulicParser.Parse($$"""
            module RationalProductLanding
            type Nonnegative: Rational check value >= 0.0 rejects OutOfRange("negative")
            pure Product(amount: Nonnegative, rate: Nonnegative): Nonnegative
              verify "zero" { (0.0, 0.0) == Nonnegative(0.0) }
            { return {{expression}}; }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var result = Assert.Single(ModuleVcGenerator.Run([module], ["product.trulic"]).Results,
            r => r.Claim == ModuleVcClaim.AliasLanding);
        Assert.Equal(expected, result.State);
    }

    [Fact]
    public void VariablePositiveDivisor_ConservesExactAmount()
    {
        var module = TrulicParser.Parse("""
            module RationalConservation
            type Positive: Rational check value > 0.0 rejects OutOfRange("not positive")
            pure Share(amount: Rational, weight: Rational, total: Positive): Boolean
              verify "third" { (1.0, 1.0, 3.0) == true }
              verify "conservation" forall (amount, weight, total) {
                (amount, weight, total) == true
              }
            { let share = amount * weight / total; return share * total == amount * weight; }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        Assert.Equal(ProofDischargeEngine.Outcome.Verified,
            ProofDischargeEngine.Discharge(function.ForallBlocks[0], function, module).Outcome);
    }
}


