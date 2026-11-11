using Xunit;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;

namespace Trulic.Verification.Tests.Smt;

public class RationalProductionTests
{
    [Theory]
    [InlineData("Rational", "x != 0.0", "1.0 / x")]
    [InlineData("Integer", "x < 9223372036854775807", "x + 1")]
    [InlineData("Integer", "true", "x.toDecimalExact()")]
    [InlineData("Rational", "x >= -100 && x <= 100 && x == x rounded Floor to 0", "x.toIntegerExact()")]
    public void ReachedTable_UsesPrecedingGuardsForDefinedness(string type, string guard, string initializer)
    {
        var module = TrulicParser.Parse($$"""
            module ReachedTable
            pure F(x: {{type}}): Integer
              verify "positive" { (1) == 1 }
            {
              if ({{guard}}) {
                let y = {{initializer}};
                return table (y) {
                  (< 0) => -1
                  (>= 0) => 1
                };
              }
              return 0;
            }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var rows = ModuleVcGenerator.Run([module], ["reached.trulic"]).Results;
        Assert.Equal(3, rows.Count);
        Assert.Equal(ModuleVcClaim.DecisionTableCoverage, rows[0].Claim);
        Assert.Equal(2, rows.Count(r => r.Claim == ModuleVcClaim.DecisionTableReachability));
        Assert.All(rows, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    [Theory]
    [InlineData("List<Rational>", "List<Money>")]
    [InlineData("Option<Rational>", "Option<Money>")]
    [InlineData("Map<String, Rational>", "Map<String, Money>")]
    [InlineData("Map<Rational, String>", "Map<Money, String>")]
    public void StoredContainerLanding_CannotSkipMandatoryProof(string source, string target)
    {
        var module = TrulicParser.Parse($$"""
            module ContainerLanding
            type Money: Rational check value == value rounded Floor by 0.01 rejects OutOfRange("grid")
            pure F(xs: {{source}}): {{target}}
              verify "empty" { ({{(source.StartsWith("List", StringComparison.Ordinal) ? "[]" : source.StartsWith("Option", StringComparison.Ordinal) ? "None" : "Map {}")}}) == {{(source.StartsWith("List", StringComparison.Ordinal) ? "[]" : source.StartsWith("Option", StringComparison.Ordinal) ? "None" : "Map {}")}} }
            { return xs; }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var results = ModuleVcGenerator.Run([module], ["container.trulic"]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var landing = Assert.Single(results.Results, row => row.Claim == ModuleVcClaim.AliasLanding);
        Assert.Equal(VerificationState.Refused, landing.State);
        Assert.Equal(VerificationFailureReason.RefusedOperator, landing.Reason);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticCodes.UnprovenLanding, Assert.Single(results.Diagnostics).Code);
    }

    public static IEnumerable<object[]> ContainerLandingCells =>
        from type in SymbolTable.BuiltInTypeNames.Where(Trulic.Compiler.Analysis.Binding.ConversionLattice.IsNumeric)
        from carrier in new[] { "List", "Option", "MapValue", "MapKey", "Nested" }
        from slot in new[] { "return", "let", "argument", "field" }
        from outerAlias in new[] { false, true }
        from stored in new[] { false, true }
        select new object[] { type, carrier, slot, outerAlias, stored };

    [Fact]
    public void ContainerLandingPopulation() => Assert.Equal(240, ContainerLandingCells.Count());

    [Theory]
    [MemberData(nameof(ContainerLandingCells))]
    public void StoredContainerLanding_AllCheckedSlotsDecline(string type, string carrier, string slot, bool outerAlias, bool stored)
    {
        string Wrap(string element) => carrier switch {
            "MapValue" => $"Map<String, {element}>", "MapKey" => $"Map<{element}, String>",
            "Nested" => $"List<Option<{element}>>", _ => $"{carrier}<{element}>" };
        var empty = carrier switch { "Option" => "None", "MapValue" or "MapKey" => "Map {}", _ => "[]" };
        var target = outerAlias ? "Wrapped" : Wrap("Money");
        var constructed = carrier switch { "Option" => "Some(1)", "MapValue" => "Map { \"a\": 1 }",
            "MapKey" => "Map { 1: \"a\" }", "Nested" => "[Some(1)]", _ => "[1]" };
        var expression = stored ? "xs" : constructed;
        var returnType = slot == "field" ? "Holder" : target;
        var expectedValue = stored ? empty : constructed;
        var expected = slot == "field" ? $"Holder {{ Items: {expectedValue} }}" : expectedValue;
        var body = slot switch {
            "let" => $"let ys: {target} = {expression}; return ys;",
            "argument" => $"return Accept({expression});", "field" => $"return Holder {{ Items: {expression} }};", _ => $"return {expression};" };
        var module = TrulicParser.Parse($$"""
            module ContainerSlots
            type Money: {{type}} check value >= 0 rejects OutOfRange("negative")
            type Wrapped: {{Wrap("Money")}}
            shape Holder { Items: {{target}} }
            pure Accept(xs: {{target}}): {{target}} verify "empty" { ({{empty}}) == {{empty}} } { return xs; }
            pure F(xs: {{Wrap(type)}}): {{returnType}} verify "empty" { ({{empty}}) == {{expected}} } { {{body}} }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var run = ModuleVcGenerator.Run([module], ["slots.trulic"]);
        if (stored)
        {
            var landing = Assert.Single(run.Results, row => row.Claim == ModuleVcClaim.AliasLanding);
            Assert.Equal(VerificationState.Refused, landing.State);
            Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticCodes.UnprovenLanding, Assert.Single(run.Diagnostics).Code);
        }
        else
        {
            Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
            Assert.Empty(run.Diagnostics);
        }
    }

    [Theory]
    [InlineData("x / x > 0", "x", "Rational", 2)]
    [InlineData("x.toIntegerExact() >= 0", "x", "Rational", 1)]
    [InlineData("x + 1 > 0", "x", "Integer", 1)]
    [InlineData("x >= 0", "x + 1", "Integer", 1)]
    public void ReachedTable_GuardCannotJustifyItsOwnDefect(string guard, string initializer, string type, int reachable)
    {
        var module = TrulicParser.Parse($$"""
            module UnsafeTable
            pure F(x: {{type}}): Integer verify "one" { (1) == 1 } {
              if ({{guard}}) {
                let y = {{initializer}};
                return table (y) {
                  (< 0) => -1
                  (>= 0) => 1
                };
              }
              return 0;
            }
            """);
        var rows = ModuleVcGenerator.Run([module], ["unsafe.trulic"]).Results;
        Assert.Equal(3, rows.Count);
        var coverage = Assert.Single(rows, row => row.Claim == ModuleVcClaim.DecisionTableCoverage);
        Assert.Equal(VerificationState.Refused, coverage.State);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, coverage.Reason);
        var reachability = rows.Where(row => row.Claim == ModuleVcClaim.DecisionTableReachability).ToArray();
        Assert.Equal(2, reachability.Length);
        Assert.Equal(reachable, reachability.Count(row => row.State == VerificationState.Verified));
        Assert.Equal(2 - reachable, reachability.Count(row => row.State == VerificationState.Refused));
    }

    [Theory]
    [InlineData("Integer")]
    [InlineData("Decimal")]
    [InlineData("Rational")]
    public void RefinedMatch_ComponentCoverageRetainsDomainForAnalysisRejectedGuards(string type)
    {
        var module = TrulicParser.Parse($$"""
            module RefinedMatch
            type Nonzero: {{type}} check value != 0 rejects OutOfRange("zero")
            pure F(x: Nonzero): Integer verify "one" { (1) == 1 } {
              return match x {
                _ when 1 / x < 0 => -1
                _ when 1 / x > 0 => 1
              };
            }
            """);
        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;
        Assert.Equal(2, diagnostics.Count);
        for (var i = 0; i < diagnostics.Count; i++)
        {
            var diagnostic = diagnostics[i];
            Assert.Equal("TRULIC2097", diagnostic.Code);
            Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal($"Non-exhaustive match on 'x': arm {i + 1} carries a guard, so it cannot close the match — when the guard is false no arm matches. Add an unguarded wildcard (_) catch-all arm.", diagnostic.Message);
            Assert.Equal(i + 5, diagnostic.Location.Line);
            Assert.Equal(5, diagnostic.Location.Column);
        }
        var rows = ModuleVcGenerator.Run([module], ["refined-match.trulic"]).Results;
        var coverage = Assert.Single(rows, row => row.Claim == ModuleVcClaim.MatchExhaustivenessUnderGuards);
        Assert.Equal(VerificationState.Verified, coverage.State);
    }

    [Theory]
    [InlineData("Integer")]
    [InlineData("Decimal")]
    [InlineData("Rational")]
    public void RefinedTransition_ReciprocalFallthroughUsesTheInputDomain(string type)
    {
        var module = TrulicParser.Parse($$"""
            module RefinedTransition
            type Nonzero: {{type}} check value != 0 rejects OutOfRange("zero")
            error Failure { Missing }
            union Job {
              Candidate
              Negative
              Positive
              transitions {
                Route(x: Nonzero) {
                  Candidate => Negative when 1 / x < 0
                  Candidate => Positive when 1 / x > 0
                  otherwise rejects Failure.Missing
                }
                verify "signs" {
                  Route(Candidate, -1) == Negative
                  Route(Candidate, 1) == Positive
                }
              }
            }
            """);
        var run = ModuleVcGenerator.Run([module], ["refined-transition.trulic"]);
        var rows = run.Results.Where(row => row.Claim is ModuleVcClaim.TransitionArrowReachability or ModuleVcClaim.TransitionFallthrough).ToArray();
        Assert.Equal(3, rows.Length);
        Assert.Equal(2, rows.Count(row => row.State == VerificationState.Verified));
        var fallthrough = Assert.Single(rows, row => row.Claim == ModuleVcClaim.TransitionFallthrough);
        Assert.Equal(VerificationState.Failed, fallthrough.State);
        Assert.Equal(VerificationFailureReason.TransitionArrowUnreachable, fallthrough.Reason);
    }

    public static IEnumerable<object[]> ConversionTagGridModes =>
        Enum.GetNames<Trulic.Runtime.TrulicRounding>().Select(mode => new object[] { mode });

    [Theory]
    [MemberData(nameof(ConversionTagGridModes))]
    public void DecimalConversionTag_CannotChangeSiblingBranchGrid(string mode)
    {
        var module = TrulicParser.Parse($$"""
            module GridTag
            pure F(x: Rational, flag: Boolean): Rational
              verify "rounding is observable" forall(x) where 3 * x == 1 { (x, false) == x }
            {
              if (flag) { return x.toDecimalExact(); }
              return x rounded {{mode}} to 28;
            }
            """);
        var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        var result = ProofDischargeEngine.Discharge(function.ForallBlocks[0], function, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, result.Outcome);
        Assert.NotNull(result.Witness);
    }

    [Fact]
    public void InlineContainerBuilder_RetainsItsExistingElementProof()
    {
        var module = TrulicParser.Parse("""
            module InlineBuilder
            type Positive: Integer check value > 0 rejects OutOfRange("positive")
            type Positives: List<Positive>
            pure F(): Positives verify "one" { () == [1] } { return [1]; }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var run = ModuleVcGenerator.Run([module], ["inline.trulic"]);
        Assert.DoesNotContain(run.Results, row => row.State != VerificationState.Verified);
        Assert.Empty(run.Diagnostics);
    }

    [Theory]
    [InlineData("Rational", "> 0", "x != 0 && 1 / x > 0", 1)]
    [InlineData("Rational", "0", "x.toIntegerExact() == 0", 0)]
    [InlineData("Integer", "0", "x + 1 == 1", 0)]
    public void ReachedTable_PriorArmCompanionRunsOnlyAfterItsPattern(string type, string pattern, string guard, int input)
    {
        var module = TrulicParser.Parse($$"""
            module CompanionTable
            pure F(x: {{type}}): Integer verify "first" { ({{input}}) == 1 } {
              return match x {
                {{pattern}} when {{guard}} => 1
                _ => table (x) {
                  (< 0) => -1
                  (>= 0) => 0
                }
              };
            }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var rows = ModuleVcGenerator.Run([module], ["companion.trulic"]).Results;
        Assert.Equal(3, rows.Count);
        Assert.All(rows, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    [Fact]
    public void UntaggedRealDiagnostic_DoesNotInventALanguageRepresentation()
    {
        using var context = new Microsoft.Z3.Context();
        var encoder = new SmtExprEncoder(context);
        var exception = encoder.MismatchedOrderingSorts("<", context.MkReal("1/3"), context.MkTrue());
        Assert.Equal("`<` compares `Real (untyped numeric term)` on one side and `Boolean` on the other, and this tier encodes no common sort for the two", exception.Message);
    }

    [Fact]
    public void LandingBudgetLoss_RetainsTheMandatoryProofError()
    {
        var module = TrulicParser.Parse("""
            module LandingBudget
            type Fine: Rational check value == value rounded Floor to 10000000 rejects OffGrid
            pure F(x: Rational): Fine verify "one" { (1) == 1 } { return x; }
            """);
        var run = ModuleVcGenerator.Run([module], ["landing-budget.trulic"]);
        Assert.Equal(2, run.Results.Count);
        Assert.All(run.Results, row => {
            Assert.Equal(VerificationState.Unverified, row.State);
            Assert.Equal(VerificationFailureReason.OperationalResourceFailure, row.Reason);
            Assert.Null(row.Witness);
            Assert.Null(row.ProofEvidence);
        });
        var diagnostic = Assert.Single(run.Diagnostics);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticCodes.UnprovenLanding, diagnostic.Code);
        Assert.Equal(Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Theory]
    [InlineData(10000000)]
    [InlineData(2147483647)]
    public void ExtremeGrid_EncodingBudgetIsOperationalWithoutSampling(int precision)
    {
        var module = TrulicParser.Parse($$"""
            module GridBudget
            pure Fine(x: Rational): Rational
              verify "identity" forall(x) { (x) == x }
            { return x rounded HalfUp to {{precision}}; }
            """);
        var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        var result = ProofDischargeEngine.Discharge(function.ForallBlocks[0], function, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Unverified, result.Outcome);
        Assert.Equal(VerificationFailureReason.OperationalResourceFailure, result.Reason);
        Assert.Null(result.ProofEvidence);
    }

    [Fact]
    public void ExtremeGrid_AlreadyIntegralOperandNeedsNoHugeNumeral()
    {
        var module = TrulicParser.Parse("""
            module ExtremeGrid
            pure One(n: Integer): Rational
              verify "one" forall(n) { (n) == 1.0 }
            { return 1.0 rounded Floor to 2147483647; }
            """);
        var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        var result = ProofDischargeEngine.Discharge(function.ForallBlocks[0], function, module);
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, result.Outcome);
    }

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
        ReachableDefect.IsFailedByZ3(
            ProofDischargeEngine.Discharge(function.ForallBlocks[0], function, module), DefectKind.NonRepresentableConversion);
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
    [InlineData(true, ProofDischargeEngine.Outcome.Failed)]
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
        var result = ProofDischargeEngine.Discharge(function.ForallBlocks[0], function, module);
        Assert.Equal(expected, result.Outcome);
        if (expected == ProofDischargeEngine.Outcome.Failed)
            ReachableDefect.IsFailedByZ3(result, DefectKind.NonRepresentableConversion);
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
    [InlineData("x.toDecimalExact()", ProofDischargeEngine.Outcome.Failed)]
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
        var result = ProofDischargeEngine.Discharge(function.ForallBlocks[0], function, module);
        Assert.Equal(expected, result.Outcome);
        if (expected == ProofDischargeEngine.Outcome.Failed)
            ReachableDefect.IsFailedByZ3(result, DefectKind.NonRepresentableConversion);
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
