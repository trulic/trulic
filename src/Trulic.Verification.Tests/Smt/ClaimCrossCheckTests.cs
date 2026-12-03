using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The run checks every answer Z3 gives a forall claim (#1049): Z3's
/// counterexample is replayed, and a proven claim is sampled. A seeded
/// encoder fault (<see cref="SmtExprEncoder.SeedMultiplyFault"/>)
/// makes Z3 answer wrongly, and the run must say so.
/// </summary>
public sealed class ClaimCrossCheckTests
{
    private static ProofConjectureDispatcher.Output Run(string source) =>
        ProofConjectureDispatcher.Run([Parsed(source)], ["crosscheck.trulic"]);

    /// <summary>The fixture's module, once it parses and analyzes without an
    /// error.</summary>
    private static ModuleDecl Parsed(string source)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        return module;
    }

    private static VerificationResult Single(ProofConjectureDispatcher.Output output) =>
        Assert.Single(output.Results);

    [Fact]
    public void MoneyBackedAlias_TakesTheSameBound()
    {
        var module = Parsed("""
            module T

            type Money: Decimal

            pure StepDown(m: Money): Money
              verify "zero" { (0.0) == -1.0 }
              verify "a step down stays above minus one" forall (m) where m >= 0.0 {
                (m) >= -1.0
              }
            {
              return (m - 1.0).toDecimalExact();
            }
            """);
        var compiled = VerificationPipeline.CompileInMemory(
            VerificationPipeline.EmitAll([module], ["money-bound.trulic"]),
            VerificationPipeline.BuildReferences(), System.Threading.CancellationToken.None);
        try
        {
            Assert.Empty(compiled.Diagnostics);
            Assert.NotNull(compiled.Assembly);
        }
        finally { compiled.LoadContext?.Unload(); }

        var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        var result = ProofDischargeEngine.Discharge(Assert.Single(function.ForallBlocks), function, module);
        Assert.True(result.Outcome == ProofDischargeEngine.Outcome.Verified,
            $"{result}\n{System.Text.Json.JsonSerializer.Serialize(result)}");
        Assert.Equal(new ProofDischargeEngine.Result(ProofDischargeEngine.Outcome.Verified, null, null), result);
    }

    /// <summary>Authored inputs exercise the original claim through typed replay, without a solver.</summary>
    [Fact]
    public void MoneyDoubling_ReplaysTheConversionDefect_AndASafeZero()
    {
        var module = Parsed(@"
module T

type Money: Decimal

pure Total(m: Money): Money
  verify ""zero"" { (0.0) == 0.0 }
  verify ""a total is never negative"" forall (m) where m >= 0.0 {
    (m) >= 0.0
  }
{
  return (m * 2).toDecimalExact();
}
");
        var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        var proof = Assert.Single(function.ForallBlocks);
        var analysis = ModuleAnalysis.Build(module);
        var binding = Assert.Single(proof.Bindings);
        var type = Assert.IsType<TypeRef>(ForallBindingTypes.Resolved(binding, analysis.Typed));
        Assert.Equal("m", binding.Name);
        Assert.Equal("Money", type.Format());
        Assert.Equal("Decimal", analysis.BaseTypeName(type));
        Assert.Empty(analysis.AliasChecksOf(type));
        Assert.NotNull(proof.Where);

        const string maximum = "79228162514264337593543950335";
        const string defect = "defect (non-representable conversion): The exact value exceeds Decimal range.; m = " + maximum;
        var inputs = new[]
        {
            (Text: maximum, Value: decimal.MaxValue,
                Replay: new ConjectureSampler.ReplayResult(ConjectureSampler.ReplayKind.Falsified, defect),
                Check: new CrossCheck(CrossCheckKind.Confirmed, "Z3's counterexample fails when run: " + defect, Cases: 1)),
            (Text: "0", Value: 0m,
                Replay: new ConjectureSampler.ReplayResult(ConjectureSampler.ReplayKind.Held, "m = 0"),
                Check: new CrossCheck(CrossCheckKind.Disputed, "Z3's counterexample holds when run: m = 0"))
        };
        var workerStarts = 0;
        using var observedWorkers = SolverBounds.ObserveWorkerStartsForTests(() => workerStarts++);
        var judged = 0;
        foreach (var input in inputs)
        {
            var witness = new WitnessModel(WitnessKind.Shape, Fields: new System.Collections.Generic.Dictionary<string, WitnessModel>
            {
                ["m"] = new(WitnessKind.Primitive, PrimitiveValue: input.Text)
            });
            var (values, complete) = EquivalenceWitness.Values([(binding.Name, type)], analysis, witness);
            Assert.True(complete);
            Assert.NotNull(values);
            var value = Assert.Single(values);
            Assert.Equal("m", value.Key);
            Assert.Equal(input.Value, Assert.IsType<decimal>(value.Value));

            var rows = 0;
            using var observedRows = ConjectureSampler.ObserveJudgedRowsForTests(() => rows++);
            var replay = ConjectureSampler.Replay(proof, function, analysis, values);
            // A row starts only after the binding's checks and the original where clause admit the input.
            Assert.Equal(1, rows);
            judged += rows;
            Assert.Equal(input.Replay, replay);
            Assert.Equal(input.Check, ClaimCrossCheck.OfCounterexample(replay, complete));
            if (input.Value == 0m)
                Assert.Equal(0m, Assert.IsType<decimal>(
                    Assert.IsType<ConjectureSampler.CallOutcome.Returned>(ConjectureSampler.EvaluateCall(function, analysis, values)).Value));
        }
        Assert.Equal(2, inputs.Length);
        Assert.Equal(2, judged);
        Assert.Equal(0, workerStarts);
    }

    private const string Doubling = """
        module Test.CrossCheck

        pure Double(n: Integer): Integer
          verify "base" { (2) == 4 }
          verify "doubling equals self addition" forall (n) where n >= -1000 && n <= 1000 {
            (n) == n + n
          }
        {
          return n * 2;
        }
        """;

    private const string AddsTwo = """
        module Test.CrossCheck

        pure Double(n: Integer): Integer
          verify "base" { (2) == 4 }
          verify "doubling adds two" forall (n) where n >= -1000 && n <= 1000 {
            (n) == n + 2
          }
        {
          return n * 2;
        }
        """;

    [Fact]
    public void AProvenClaim_IsSampled_AndTheRunConfirmsIt()
    {
        var output = Run(Doubling);
        var result = Single(output);

        Assert.Equal(VerificationState.Verified, result.State);
        Assert.Null(result.SampledCases);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.Confirmed, check.Kind);
        Assert.True(check.Cases > 0);
        Assert.Empty(output.Diagnostics);
    }

    [Fact]
    public void AFalseClaim_ReplaysZ3sCounterexample_AndTheRunConfirmsIt()
    {
        var output = Run(AddsTwo);
        var result = Single(output);

        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal(VerificationFailureReason.ProofDisproven, result.Reason);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.Confirmed, check.Kind);
        Assert.Equal(1, check.Cases);
        Assert.StartsWith("Z3's counterexample fails when run: n = ", check.Detail, System.StringComparison.Ordinal);
        Assert.Empty(output.Diagnostics);
    }

    [Fact]
    public void ASeededFault_ThatProvesAFalseClaim_IsFailedByTheRun_WithTrulic3024()
    {
        ProofConjectureDispatcher.Output output;
        using (SmtExprEncoder.SeedMultiplyFault())
            output = Run(AddsTwo);
        var result = Single(output);

        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal(VerificationFailureReason.ToolchainDisagreement, result.Reason);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.Disputed, check.Kind);
        Assert.Null(check.Cases);
        Assert.Equal(check.Detail, result.Message);
        Assert.StartsWith("Z3 proved the claim, and the run falsifies it: counter-example at case ", check.Detail, System.StringComparison.Ordinal);
        var diagnostic = Assert.Single(output.Diagnostics);
        Assert.Equal(DiagnosticCodes.ToolchainDisagreement, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            $"Forall claim 'doubling adds two' on `Test.CrossCheck.Double`: Z3 and the run disagree, so the toolchain is wrong here: {check.Detail}. Report it with this claim; trulic.json cannot lower it",
            diagnostic.Message);
    }

    [Fact]
    public void ASeededFault_ThatFailsATrueClaim_LeavesItUnverified_WithTrulic3024()
    {
        ProofConjectureDispatcher.Output output;
        using (SmtExprEncoder.SeedMultiplyFault())
            output = Run(Doubling);
        var result = Single(output);

        Assert.Equal(VerificationState.Unverified, result.State);
        Assert.Equal(VerificationFailureReason.ToolchainDisagreement, result.Reason);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.Disputed, check.Kind);
        Assert.StartsWith("Z3's counterexample holds when run: n = ", check.Detail, System.StringComparison.Ordinal);
        Assert.Equal(check.Detail, result.Message);
        Assert.Null(result.Witness);
        var diagnostic = Assert.Single(output.Diagnostics);
        Assert.Equal(DiagnosticCodes.ToolchainDisagreement, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Theory]
    [InlineData("(s, n) == s")]
    [InlineData("(s, n) is { it(s, n) == s }")]
    public void AProvenClaimOverAStringBinding_IsNotRun_AndSaysWhy(string assertion)
    {
        // The sampler draws no raw `String`, so Z3 gives an input (D5), and
        // the interpreter cannot run a binding the sampler cannot draw.
        var output = Run(StringIdentity($$"""verify "identity" forall (s, n) { {{assertion}} }"""));
        var result = Single(output);

        Assert.Equal(VerificationState.Verified, result.State);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.NotRun, check.Kind);
        Assert.Null(check.Cases);
        Assert.Equal(
            "no sample ran in the claim's domain, and the interpreter cannot judge Z3's input: "
            + "binding `s` is `String`; raw String is not in the day-one generator set (#279)",
            check.Detail);
        Assert.Empty(output.Diagnostics);
    }

    [Fact]
    public void AProvenClaimOverAStringBindingWithAnEmptyDomain_HoldsVacuously_WithTrulic3025()
    {
        var output = Run(StringIdentity("""verify "never" forall (s, n) where n > 0 && n < 0 { (s, n) == s }"""));

        AssertVacuous(output, "never", "Same");
    }

    [Fact]
    public void AProvenClaimOverADecimalDomainFinerThanTheType_HoldsVacuously_WithTrulic3025()
    {
        // No `Decimal` lies strictly between 0 and 10^-28, though a Real does.
        var output = Run("""
            module Test.CrossCheck

            pure Same(d: Decimal): Decimal
              verify "base" { (1.5) == 1.5 }
              verify "finer" forall (d) where d > 0.0 && d < 0.0000000000000000000000000001 { (d) == d }
            {
              return d;
            }
            """);
        AssertVacuous(output, "finer", "Same");
    }

    [Fact]
    public void AProvenDecimalClaimNoSampleReaches_RunsZ3sDomainInput_AndTheRunConfirmsIt()
    {
        var output = Run("""
            module Test.CrossCheck

            pure Same(d: Decimal): Decimal
              verify "base" { (1.5) == 1.5 }
              verify "rare" forall (d) where d == 1234567.891 { (d) == d }
            {
              return d;
            }
            """);
        var result = Single(output);

        Assert.Equal(VerificationState.Verified, result.State);
        Assert.Equal(
            new CrossCheck(CrossCheckKind.Confirmed, "no sample ran in the domain, and Z3's input holds when run: d = 1234567.891", Cases: 1),
            result.CrossCheck);
        Assert.Empty(output.Diagnostics);
    }

    /// <summary>The claim stays proven, holds vacuously, and reports the
    /// error TRULIC3025.</summary>
    private static void AssertVacuous(ProofConjectureDispatcher.Output output, string claim, string function)
    {
        var result = Single(output);
        Assert.Equal(VerificationState.Verified, result.State);
        Assert.Equal(
            new CrossCheck(CrossCheckKind.EmptyDomain,
                "no input satisfies the claim's domain (its `where` clause, its bindings' checks and a row's preconditions)"),
            result.CrossCheck);
        var diagnostic = Assert.Single(output.Diagnostics);
        Assert.Equal(DiagnosticCodes.EmptyClaimDomain, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            $"Forall claim '{claim}' on `Test.CrossCheck.{function}` holds vacuously: no input satisfies the claim's domain "
            + "(its `where` clause, its bindings' checks and a row's preconditions). "
            + "Widen the `where` clause or the checks so that some input reaches a row",
            diagnostic.Message);
    }

    private static string StringIdentity(string claim) => $$"""
        module Test.CrossCheck

        pure Same(s: String, n: Integer): String
          verify "base" { (s: "a", n: 1) == "a" }
          {{claim}}
        {
          return s;
        }
        """;

    private static string Claim(string claim) => $$"""
        module Test.CrossCheck

        pure Double(n: Integer): Integer
          verify "base" { (2) == 4 }
          {{claim}}
        {
          return n * 2;
        }
        """;

    [Fact]
    public void AProvenClaimOverAnEmptyDomain_HoldsVacuously_WithTrulic3025()
    {
        var output = Run(Claim("""verify "never" forall (n) where n == n + 1 { (n) == 0 }"""));
        var result = Single(output);

        Assert.Equal(VerificationState.Verified, result.State);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.EmptyDomain, check.Kind);
        Assert.Null(check.Cases);
        var diagnostic = Assert.Single(output.Diagnostics);
        Assert.Equal(DiagnosticCodes.EmptyClaimDomain, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "Forall claim 'never' on `Test.CrossCheck.Double` holds vacuously: no input satisfies the claim's domain "
            + "(its `where` clause, its bindings' checks and a row's preconditions). "
            + "Widen the `where` clause or the checks so that some input reaches a row",
            diagnostic.Message);
    }

    [Fact]
    public void AProvenClaimNoSampleReaches_RunsZ3sDomainInput_AndTheRunConfirmsIt()
    {
        var output = Run(Claim("""verify "rare" forall (n) where n == 123456789 { (n) == n + n }"""));
        var result = Single(output);

        Assert.Equal(VerificationState.Verified, result.State);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.Confirmed, check.Kind);
        Assert.Equal(1, check.Cases);
        Assert.Equal("no sample ran in the domain, and Z3's input holds when run: n = 123456789", check.Detail);
        Assert.Empty(output.Diagnostics);
    }

    [Fact]
    public void ASeededFault_ThatProvesAFalseClaimNoSampleReaches_IsFailedByZ3sDomainInput_WithTrulic3024()
    {
        ProofConjectureDispatcher.Output output;
        using (SmtExprEncoder.SeedMultiplyFault())
            output = Run(Claim("""verify "rare" forall (n) where n == 123456789 { (n) == n + 2 }"""));
        var result = Single(output);

        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal(VerificationFailureReason.ToolchainDisagreement, result.Reason);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.Disputed, check.Kind);
        Assert.Equal("Z3 proved the claim, and its domain input fails when run: n = 123456789", check.Detail);
        Assert.Equal(DiagnosticCodes.ToolchainDisagreement, Assert.Single(output.Diagnostics).Code);
    }

    private static string Function(string signature, string body, string claim, string extra = "") => $$"""
        module Test.CrossCheck

        {{extra}}
        pure {{signature}}
          verify "base" { (6) == 0 }
          {{claim}}
        {
          {{body}}
        }
        """;

    [Fact]
    public void ASeededFault_WhoseCounterexampleTheRunPutsOutsideTheDomain_IsDisputed()
    {
        // The fault reads `n * 2 == 6` as `n + 2 == 6`, so Z3's counterexample
        // is n = 4, which the run's `where` excludes.
        ProofConjectureDispatcher.Output output;
        using (SmtExprEncoder.SeedMultiplyFault())
            output = Run(Function("Zero(n: Integer): Integer", "return 0;",
                """verify "one" forall (n) where n * 2 == 6 { (n) == 1 }"""));
        var result = Single(output);

        Assert.Equal(VerificationState.Unverified, result.State);
        Assert.Equal(VerificationFailureReason.ToolchainDisagreement, result.Reason);
        Assert.Equal(
            new CrossCheck(CrossCheckKind.Disputed, "Z3's counterexample is outside the claim's domain when run: n = 4"),
            result.CrossCheck);
        Assert.Equal(DiagnosticCodes.ToolchainDisagreement, Assert.Single(output.Diagnostics).Code);
    }

    [Fact]
    public void ASeededFault_WhoseCounterexampleEveryRowRejects_IsDisputed()
    {
        // The fault reads the check `n * 2 <= 10` as `n + 2 <= 10`, so Z3's
        // counterexample is in 6..8, which the run's check rejects.
        ProofConjectureDispatcher.Output output;
        using (SmtExprEncoder.SeedMultiplyFault())
            output = Run(Function("Small(n: Integer): Integer\n  rejects SizeError\n  check n * 2 <= 10 rejects SizeError.TooBig",
                "return 0;",
                """verify "one" forall (n) where n >= 6 && n <= 8 { (n) == 1 }""",
                "error SizeError {\n  TooBig\n}\n").Replace("verify \"base\" { (6) == 0 }",
                    "verify \"base\" { (1) == 0 }\n  verify \"big\" { (6) rejects SizeError.TooBig }", System.StringComparison.Ordinal));
        var result = Single(output);

        Assert.Equal(VerificationState.Unverified, result.State);
        var check = Assert.IsType<CrossCheck>(result.CrossCheck);
        Assert.Equal(CrossCheckKind.Disputed, check.Kind);
        Assert.StartsWith("every row rejects Z3's counterexample when run: n = ", check.Detail, System.StringComparison.Ordinal);
    }

    [Fact]
    public void AProvenClaimWhoseBodyRejectsEveryDomainInput_HoldsVacuously_WithTrulic3025()
    {
        // The body's landing rejects every n > 100, so no input reaches the
        // row: Z3 must count the body's rejections out of the domain, or its
        // domain input is one the run rejects, and the run would blame the
        // toolchain for a claim that is merely vacuous.
        var output = Run("""
            module Test.CrossCheck

            error PercentError {
              OutOfRange
            }

            type Percent: Integer
              check value >= 0 && value <= 100 rejects PercentError.OutOfRange

            pure AsPercent(n: Integer): Percent
              rejects PercentError
              verify "base" { (5) == 5 }
              verify "too big" { (101) rejects PercentError.OutOfRange }
              verify "over" forall (n) where n > 100 { (n) == 0 }
            {
              return n;
            }
            """);
        var result = Single(output);

        Assert.Equal(VerificationState.Verified, result.State);
        Assert.Equal(CrossCheckKind.EmptyDomain, result.CrossCheck?.Kind);
        Assert.Equal(DiagnosticCodes.EmptyClaimDomain, Assert.Single(output.Diagnostics).Code);
    }

    [Fact]
    public void ACachedDisputedClaim_KeepsItsCrossCheck_AndItsTrulic3024()
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "trulic-crosscheck-" + System.Guid.NewGuid().ToString("N"));
        try
        {
            var module = Parsed(AddsTwo);
            var hashes = LogicHasher.ComputeTargetHashes([module]);
            ProofConjectureDispatcher.Output first;
            using (SmtExprEncoder.SeedMultiplyFault())
            {
                var cache = ProofCache.ForRoot(root);
                first = ProofConjectureDispatcher.Run([module], ["crosscheck.trulic"], cache, hashes);
                cache.Flush();
            }
            // No fault now: only the cache can carry the dispute.
            var second = ProofConjectureDispatcher.Run([module], ["crosscheck.trulic"], ProofCache.ForRoot(root), hashes);

            Assert.Equal(Single(first).CrossCheck, Single(second).CrossCheck);
            Assert.Equal(CrossCheckKind.Disputed, Single(second).CrossCheck?.Kind);
            Assert.Equal(VerificationState.Failed, Single(second).State);
            Assert.Equal(DiagnosticCodes.ToolchainDisagreement, Assert.Single(second.Diagnostics).Code);
        }
        finally
        {
            if (System.IO.Directory.Exists(root)) System.IO.Directory.Delete(root, recursive: true);
        }
    }

    private static readonly ConjectureSampler.ReplayKind[] Kinds = System.Enum.GetValues<ConjectureSampler.ReplayKind>();

    /// <summary>Every run of Z3's counterexample, by kind and by whether the
    /// model gave every value, and what it says about Z3's answer.</summary>
    [Fact]
    public void ACounterexampleRun_MapsEveryKind()
    {
        var mapped = Kinds.SelectMany(kind => new[] { true, false }.Select(complete =>
            $"{kind} {(complete ? "complete" : "partial")} -> {ClaimCrossCheck.OfCounterexample(new(kind, "x"), complete).Kind}"));

        Assert.Equal(
            [
                "Falsified complete -> Confirmed", "Falsified partial -> Confirmed",
                "Held complete -> Disputed", "Held partial -> Disputed",
                "OutsideDomain complete -> Disputed", "OutsideDomain partial -> NotRun",
                "Unreached complete -> Disputed", "Unreached partial -> NotRun",
                "LandingThrew complete -> NotRun", "LandingThrew partial -> NotRun",
                "Unknown complete -> NotRun", "Unknown partial -> NotRun",
            ],
            mapped);
    }

    /// <summary>Every run of Z3's domain input, as for a counterexample.</summary>
    [Fact]
    public void ADomainInputRun_MapsEveryKind()
    {
        var mapped = Kinds.SelectMany(kind => new[] { true, false }.Select(complete =>
            $"{kind} {(complete ? "complete" : "partial")} -> {ClaimCrossCheck.OfDomainInput(new(kind, "x"), complete).Kind}"));

        Assert.Equal(
            [
                "Falsified complete -> Disputed", "Falsified partial -> Disputed",
                "Held complete -> Confirmed", "Held partial -> Confirmed",
                "OutsideDomain complete -> Disputed", "OutsideDomain partial -> NotRun",
                "Unreached complete -> Disputed", "Unreached partial -> NotRun",
                "LandingThrew complete -> NotRun", "LandingThrew partial -> NotRun",
                "Unknown complete -> NotRun", "Unknown partial -> NotRun",
            ],
            mapped);
    }

    /// <summary>Each answer Z3 gives about the domain, before any run.</summary>
    [Fact]
    public void ADomainAnswer_ThatIsNotAnInput_MapsWithoutARun()
    {
        var module = Parsed(Doubling);
        var analysis = ModuleAnalysis.Build(module);
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var block = fn.ForallBlocks.Single();

        Assert.Equal(CrossCheckKind.EmptyDomain, ClaimCrossCheck.CheckDomain(block, fn, analysis,
            new(ProofDischargeEngine.DomainAnswer.Empty, null, null), "none reached").Check.Kind);
        Assert.Equal(
            new CrossCheck(CrossCheckKind.NotRun, "no sample ran in the claim's domain (none reached), and Z3 could not find an input in it: timeout"),
            ClaimCrossCheck.CheckDomain(block, fn, analysis, new(ProofDischargeEngine.DomainAnswer.Unknown, null, "timeout"), "none reached").Check);
    }

    [Fact]
    public void AProvenClaimWhoseDomainHoldsOnlyUnderAFreeRounding_HoldsVacuously()
    {
        // `d * 3.0 == 1.0` holds in Z3 only when the product's rounding is
        // free: the host computes no such product. The domain query reads its
        // model against the host's rounding, so it finds the domain empty,
        // where Z3's first model alone would give an input the run excludes.
        var output = Run("""
            module Test.CrossCheck

            pure Same(d: Decimal): Decimal
              verify "base" { (1.5) == 1.5 }
              verify "third" forall (d) where d * 3.0 == 1.0 { (d) == d }
            {
              return d;
            }
            """);
        var result = Single(output);

        Assert.Equal(VerificationState.Verified, result.State);
        Assert.Equal(CrossCheckKind.EmptyDomain, result.CrossCheck?.Kind);
        Assert.Equal(DiagnosticCodes.EmptyClaimDomain, Assert.Single(output.Diagnostics).Code);
    }

    [Fact]
    public void AWhereClauseThatRejects_PutsZ3sCounterexampleOutsideTheDomain()
    {
        // The fault reads `Small(n * 2)` as `Small(n + 2)`, so Z3's
        // counterexample is n = 4. When run, `Small(8)` rejects inside the
        // `where` clause: the input is outside the domain, and no row ran.
        ProofConjectureDispatcher.Output output;
        using (SmtExprEncoder.SeedMultiplyFault())
            output = Run("""
                module Test.CrossCheck

                error SizeError {
                  TooBig
                }

                pure Small(n: Integer): Integer
                  rejects SizeError
                  check n <= 6 rejects SizeError.TooBig
                  verify "small" { (4) == 4 }
                  verify "big" { (7) rejects SizeError.TooBig }
                {
                  return n;
                }

                pure Zero(n: Integer): Integer
                  verify "base" { (1) == 0 }
                  verify "one" forall (n) where n >= 0 && n <= 10 && Small(n * 2) == 6 { (n) == 1 }
                {
                  return 0;
                }
                """);
        var result = output.Results.Single(r => r.EntryName == "forall_Zero_one");

        Assert.Equal(
            new CrossCheck(CrossCheckKind.Disputed, "Z3's counterexample is outside the claim's domain when run: n = 4"),
            result.CrossCheck);
    }

    [Fact]
    public void ADomainQueryZ3GivesUpOnUnderLoad_IsNotCached_SoTheNextRunAsksAgain()
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "trulic-crosscheck-" + System.Guid.NewGuid().ToString("N"));
        try
        {
            var module = Parsed(Claim("""verify "rare" forall (n) where n == 123456789 { (n) == n + n }"""));
            var hashes = LogicHasher.ComputeTargetHashes([module]);
            ProofConjectureDispatcher.Output first;
            using (SmtEncoder.LimitDomainQuery(1))
            {
                var cache = ProofCache.ForRoot(root);
                first = ProofConjectureDispatcher.Run([module], ["crosscheck.trulic"], cache, hashes);
                cache.Flush();
            }
            var second = ProofConjectureDispatcher.Run([module], ["crosscheck.trulic"], ProofCache.ForRoot(root), hashes);

            Assert.Equal(VerificationState.Unverified, Single(first).State);
            Assert.Equal(VerificationFailureReason.TimeoutInDischarge, Single(first).Reason);
            Assert.Empty(first.ClaimOutcomes);
            var given = Assert.IsType<CrossCheck>(Single(first).CrossCheck);
            Assert.Equal(CrossCheckKind.NotRun, given.Kind);
            Assert.Contains("Z3 could not find an input in it", given.Detail, System.StringComparison.Ordinal);
            Assert.Equal(
                new CrossCheck(CrossCheckKind.Confirmed, "no sample ran in the domain, and Z3's input holds when run: n = 123456789", Cases: 1),
                Single(second).CrossCheck);
        }
        finally
        {
            if (System.IO.Directory.Exists(root)) System.IO.Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("n * n == 2", "Unknown")]
    [InlineData("3 * n == 1", "Input")]
    [InlineData("n != n", "Empty")]
    public void RationalDomainQuery_RequiresAnExactInput(string predicate, string expected)
    {
        var module = Parsed($$"""
            module Test.RationalDomain
            pure Zero(n: Rational): Integer
              verify "zero" { (0) == 0 }
              verify "domain" forall (n) where {{predicate}} { (n) == 0 }
            { return 0; }
            """);
        var fn = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        var result = ProofDischargeEngine.FindDomainInput(Assert.Single(fn.ForallBlocks), fn, module, ModuleAnalysis.Build(module));
        Assert.Equal(expected, result.Answer.ToString());
        if (expected == "Unknown")
        {
            Assert.Null(result.Witness);
            Assert.Contains("algebraic Real assignments are not Rational witnesses", result.Detail, System.StringComparison.Ordinal);
        }
    }

    [Fact]
    public void DomainQuery_EncoderResourceLoss_IsUnknownAndTransient()
    {
        var module = Parsed("""
            module Test.RationalDomain
            pure Zero(n: Rational): Integer
              verify "zero" { (0) == 0 }
              verify "domain" forall (n) where n rounded Floor to 2000 == n { (n) == 0 }
            { return 0; }
            """);
        var fn = Assert.Single(module.Declarations.OfType<FunctionDecl>());
        var result = ProofDischargeEngine.FindDomainInput(Assert.Single(fn.ForallBlocks), fn, module, ModuleAnalysis.Build(module));
        Assert.Equal(ProofDischargeEngine.DomainAnswer.Unknown, result.Answer);
        Assert.True(result.Transient);
        Assert.Null(result.Witness);
    }

    [Theory]
    [InlineData(false, true, "Verified", "Confirmed")]
    [InlineData(true, false, "Failed", "Disputed")]
    [InlineData(true, true, "Unverified", "Disputed")]
    public void RationalAnswers_KeepMandatoryCrossChecks(bool fault, bool trueClaim, string state, string check)
    {
        var module = Parsed($$"""
            module Test.RationalCrossCheck
            pure Double(n: Rational): Rational
              verify "zero" { (0) == 0 }
              verify "law" forall (n) where n >= -100 && n <= 100 { (n) == n + {{(trueClaim ? "n" : "2")}} }
            { return n * 2; }
            """);
        ProofConjectureDispatcher.Output output;
        using (fault ? SmtExprEncoder.SeedMultiplyFault() : null)
            output = ProofConjectureDispatcher.Run([module], ["rational-crosscheck.trulic"]);
        var result = Single(output);
        Assert.Equal(state, result.State.ToString());
        Assert.Equal(check, result.CrossCheck?.Kind.ToString());
        Assert.Equal(fault ? VerificationFailureReason.ToolchainDisagreement : null, result.Reason);
        Assert.Equal(fault ? new[] { DiagnosticCodes.ToolchainDisagreement } : System.Array.Empty<string>(), output.Diagnostics.Select(d => d.Code));
    }

    [Theory]
    [InlineData(false, "Verified", "Confirmed")]
    [InlineData(true, "Failed", "Disputed")]
    public void RareRationalDomain_IsRunAtItsExactWitness(bool fault, string state, string check)
    {
        var module = Parsed($$"""
            module Test.RareRationalDomain
            pure Double(n: Rational): Rational
              verify "zero" { (0) == 0 }
              verify "rare" forall (n) where n == 1.0 / 1000033 { (n) == n + {{(fault ? "2" : "n")}} }
            { return n * 2; }
            """);
        ProofConjectureDispatcher.Output output;
        using (fault ? SmtExprEncoder.SeedMultiplyFault() : null)
            output = ProofConjectureDispatcher.Run([module], ["rare-rational.trulic"]);
        var result = Single(output);
        Assert.Equal(state, result.State.ToString());
        Assert.Equal(check, result.CrossCheck?.Kind.ToString());
        Assert.Equal(fault ? null : 1, result.CrossCheck?.Cases);
        Assert.Equal(fault ? new[] { DiagnosticCodes.ToolchainDisagreement } : System.Array.Empty<string>(), output.Diagnostics.Select(d => d.Code));
    }

    /// <summary>
    /// A resource loss reaches a replay two ways: outside the claim, where
    /// the replay's own catch reads it, and inside the claim, where
    /// <c>JudgeCase</c> catches it as an escaped case. Both keep the reason,
    /// and neither confirms nor disputes Z3.
    /// </summary>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2201:Do not raise reserved exception types",
        Justification = "Inject resource loss without exhausting the machine.")]
    public void ResourceLoss_NeverConfirmsAReplay()
    {
        var replays = System.Enum.GetValues<ConjectureSampler.ReplayKind>()
            .Select(kind => new ConjectureSampler.ReplayResult(kind, "resource loss", VerificationFailureReason.OperationalResourceFailure))
            .Concat(new System.Exception[] { new System.OutOfMemoryException("resource probe"), new System.TimeoutException("resource probe") }
                .SelectMany(loss => new[] { false, true }.Select(counted => ConjectureSampler.ReplayOf(
                    new ConjectureSampler.CaseVerdict(ConjectureSampler.CaseKind.Escaped, counted, loss), "n = 1"))));
        var count = 0;
        foreach (var replay in replays)
        foreach (var complete in new[] { false, true })
        {
            Assert.Equal(VerificationFailureReason.OperationalResourceFailure, replay.Reason);
            Assert.Equal(new CrossCheck(CrossCheckKind.NotRun, replay.Detail), ClaimCrossCheck.OfCounterexample(replay, complete));
            Assert.Equal(new CrossCheck(CrossCheckKind.NotRun, replay.Detail), ClaimCrossCheck.OfDomainInput(replay, complete));
            count++;
        }
        Assert.Equal(20, count);
    }

    [Fact]
    public void AnInterpreterLimitInsideTheClaim_IsNoResourceLoss()
    {
        var replay = ConjectureSampler.ReplayOf(new ConjectureSampler.CaseVerdict(
            ConjectureSampler.CaseKind.Escaped, true, new System.InvalidOperationException("unsupported probe")), "n = 1");

        Assert.Equal(new ConjectureSampler.ReplayResult(ConjectureSampler.ReplayKind.Unknown,
            "interpreter could not evaluate: InvalidOperationException: unsupported probe; n = 1"), replay);
    }

    /// <summary>
    /// A proof whose outcome query loses its resources credits no outcome,
    /// so the row is not cached: a later run asks again instead of reading
    /// a proof that credits nothing.
    /// </summary>
    [Fact]
    public void AResourceLossInTheOutcomeQuery_CachesNoProof()
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "trulic-reach-loss-" + System.Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(root);
        try
        {
            var module = Parsed(Doubling);
            var cache = ProofCache.ForRoot(root);
            var lost = 0;
            ProofConjectureDispatcher.Output output;
            using (SolverBounds.ObserveWorkerStartsForTests(() =>
            {
                if (!System.Environment.StackTrace.Contains(nameof(OutcomeReachability.ReachedByClaim), System.StringComparison.Ordinal)) return;
                lost++;
                throw new EncoderResourceException("outcome query probe");
            }))
                output = ProofConjectureDispatcher.Run([module], ["crosscheck.trulic"], cache);
            cache.Flush();

            Assert.Equal(1, lost);
            Assert.Equal(VerificationState.Verified, Single(output).State);
            Assert.Empty(ProofCache.LoadAllEntries(root));
        }
        finally { System.IO.Directory.Delete(root, recursive: true); }
    }

    private sealed class RowFailure(System.Func<System.Exception> raise)
    {
        private int _raised;

        public bool Armed { get; set; } = true;

        public int Raised => System.Threading.Volatile.Read(ref _raised);

        public System.IDisposable Observe() => ConjectureSampler.ObserveJudgedRowsForTests(() =>
        {
            if (!Armed) return;
            System.Threading.Interlocked.Increment(ref _raised);
            throw raise();
        });
    }

    private static ModuleDecl LawModule(string numeric, string law) => Parsed($$"""
        module Test.RunLoss
        pure F(n: {{numeric}}): {{numeric}}
          verify "zero" { (0) == 0 }
          verify "law" forall (n){{law}}
        { return n; }
        """);

    [Theory]
    [InlineData("Integer")]
    [InlineData("Rational")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2201:Do not raise reserved exception types",
        Justification = "Inject an allocation failure inside the run without exhausting the host.")]
    public void AnExceptionInsideTheRun_KeepsItsKindInTheReplay(string numeric)
    {
        var kinds = new (string Name, System.Func<System.Exception>? Raise, ConjectureSampler.ReplayKind? Kind, VerificationFailureReason? Reason)[]
        {
            ("none", null, ConjectureSampler.ReplayKind.Held, null),
            ("allocation", () => new System.OutOfMemoryException("allocation stopped"), ConjectureSampler.ReplayKind.Unknown, VerificationFailureReason.OperationalResourceFailure),
            ("timeout", () => new System.TimeoutException("time stopped"), ConjectureSampler.ReplayKind.Unknown, VerificationFailureReason.OperationalResourceFailure),
            ("cancellation", () => new System.OperationCanceledException("run cancelled"), null, null),
            ("defect", () => new System.DivideByZeroException("divided by zero"), ConjectureSampler.ReplayKind.Falsified, null),
            ("unsupported", () => new System.InvalidOperationException("unsupported value"), ConjectureSampler.ReplayKind.Unknown, null),
        };
        var byKind = new System.Collections.Generic.Dictionary<string, int>(System.StringComparer.Ordinal);
        foreach (var (name, raise, kind, reason) in kinds)
        {
            var module = LawModule(numeric, " { (n) == n }");
            var failure = new RowFailure(raise ?? (() => new System.InvalidOperationException("unarmed"))) { Armed = raise is not null };
            using var observed = failure.Observe();
            var function = Assert.Single(module.Declarations.OfType<FunctionDecl>());
            var analysis = ModuleAnalysis.Build(module);
            object one = numeric == "Integer" ? System.Numerics.BigInteger.One : new Trulic.Runtime.Rational(1);
            var assignment = new System.Collections.Generic.Dictionary<string, object> { ["n"] = one };
            if (kind is null)
            {
                Assert.Throws<System.OperationCanceledException>(() => ConjectureSampler.Replay(function.ForallBlocks.Single(), function, analysis, assignment));
            }
            else
            {
                var replay = ConjectureSampler.Replay(function.ForallBlocks.Single(), function, analysis, assignment);
                Assert.Equal(kind, replay.Kind);
                Assert.Equal(reason, replay.Reason);
                byKind[replay.Kind + "/" + replay.Reason] = byKind.GetValueOrDefault(replay.Kind + "/" + replay.Reason) + 1;
            }
            Assert.Equal(raise is null ? 0 : 1, failure.Raised);
        }
        Assert.Equal(new System.Collections.Generic.Dictionary<string, int>(System.StringComparer.Ordinal)
        {
            ["Held/"] = 1,
            ["Unknown/OperationalResourceFailure"] = 2,
            ["Falsified/"] = 1,
            ["Unknown/"] = 1,
        }, byKind);
    }

    public static TheoryData<string, string> RunLossRoutes()
    {
        var routes = new TheoryData<string, string>();
        foreach (var numeric in new[] { "Integer", "Rational" })
        foreach (var route in new[] { "domain input", "counterexample" })
            routes.Add(numeric, route);
        return routes;
    }

    [Theory]
    [MemberData(nameof(RunLossRoutes))]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2201:Do not raise reserved exception types",
        Justification = "Inject an allocation failure inside the run without exhausting the host.")]
    public void AnAllocationFailureInsideTheRun_IsAResourceLoss_AndIsNotCached(string numeric, string route)
    {
        var domain = route == "domain input";
        var module = LawModule(numeric, domain ? " where n == 123456789 { (n) == n }" : " { (n) == n + 1 }");
        var failure = new RowFailure(() => new System.OutOfMemoryException("allocation stopped"));
        using var observed = failure.Observe();
        var hashes = LogicHasher.ComputeTargetHashes([module]);
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "trulic-run-loss-" + System.Guid.NewGuid().ToString("N"));
        try
        {
            var cache = ProofCache.ForRoot(root);
            var first = ProofConjectureDispatcher.Run([module], ["run-loss.trulic"], cache, hashes);
            cache.Flush();
            Assert.Equal(1, failure.Raised);
            var lost = Single(first);
            Assert.Equal(VerificationState.Unverified, lost.State);
            Assert.Equal(VerificationFailureReason.OperationalResourceFailure, lost.Reason);
            Assert.Null(lost.Witness);
            Assert.Null(lost.ProofEvidence);
            Assert.Equal(CrossCheckKind.NotRun, lost.CrossCheck?.Kind);
            Assert.Contains("OutOfMemoryException: allocation stopped", lost.Message, System.StringComparison.Ordinal);
            Assert.Empty(first.ClaimOutcomes);

            failure.Armed = false;
            var workers = 0;
            ProofConjectureDispatcher.Output second;
            using (SolverBounds.ObserveWorkerStartsForTests(() => System.Threading.Interlocked.Increment(ref workers)))
                second = ProofConjectureDispatcher.Run([module], ["run-loss.trulic"], ProofCache.ForRoot(root), hashes);
            Assert.True(workers > 0, "the lost claim was answered from the cache");
            var healthy = Single(second);
            Assert.Equal(domain ? VerificationState.Verified : VerificationState.Failed, healthy.State);
            Assert.Equal(CrossCheckKind.Confirmed, healthy.CrossCheck?.Kind);
            Assert.Equal(domain ? null : VerificationFailureReason.ProofDisproven, healthy.Reason);
            Assert.Equal(!domain, healthy.Witness is not null);
            Assert.Equal(domain ? 1 : 0, second.ClaimOutcomes.Count);
            Assert.Equal(1, failure.Raised);
        }
        finally
        {
            if (System.IO.Directory.Exists(root)) System.IO.Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("Integer")]
    [InlineData("Rational")]
    public void AnOutcomeQueryStoppedByResources_KeepsTheProof_AndTheNextRunCreditsIt(string numeric)
    {
        var module = LawModule(numeric, " { (n) == n }");
        var hashes = LogicHasher.ComputeTargetHashes([module]);
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "trulic-credit-loss-" + System.Guid.NewGuid().ToString("N"));
        try
        {
            var stopped = 0;
            var cache = ProofCache.ForRoot(root);
            ProofConjectureDispatcher.Output first;
            using (SolverBounds.ObserveWorkerStartsForTests(() =>
            {
                if (!new System.Diagnostics.StackTrace().ToString().Contains("ReachedByClaim", System.StringComparison.Ordinal)) return;
                System.Threading.Interlocked.Increment(ref stopped);
                throw new EncoderResourceException("outcome query stopped");
            }))
                first = ProofConjectureDispatcher.Run([module], ["credit-loss.trulic"], cache, hashes);
            cache.Flush();
            Assert.Equal(1, stopped);
            var proven = Single(first);
            Assert.Equal(VerificationState.Verified, proven.State);
            Assert.Null(proven.SampledCases);
            Assert.Equal(CrossCheckKind.Confirmed, proven.CrossCheck?.Kind);
            Assert.Equal(VerificationFailureReason.OperationalResourceFailure, proven.Reason);
            Assert.Equal("the proof holds, and the outcome query stopped, so the claim credits no outcome: outcome query stopped", proven.Message);
            Assert.Empty(first.ClaimOutcomes);
            Assert.Empty(first.Diagnostics);

            ProofConjectureDispatcher.Output Again(out int workers)
            {
                var started = 0;
                var reopened = ProofCache.ForRoot(root);
                ProofConjectureDispatcher.Output output;
                using (SolverBounds.ObserveWorkerStartsForTests(() => System.Threading.Interlocked.Increment(ref started)))
                    output = ProofConjectureDispatcher.Run([module], ["credit-loss.trulic"], reopened, hashes);
                reopened.Flush();
                workers = started;
                return output;
            }
            var second = Again(out var secondWorkers);
            Assert.True(secondWorkers > 0, "the claim with no outcome credit was answered from the cache");
            Assert.Equal(VerificationState.Verified, Single(second).State);
            Assert.Null(Single(second).Reason);
            Assert.Single(second.ClaimOutcomes);

            var third = Again(out var thirdWorkers);
            Assert.Equal(0, thirdWorkers);
            Assert.Equal(VerificationState.Verified, Single(third).State);
            Assert.Null(Single(third).Reason);
            Assert.Equal(second.ClaimOutcomes.Single().Value, third.ClaimOutcomes.Single().Value);
        }
        finally
        {
            if (System.IO.Directory.Exists(root)) System.IO.Directory.Delete(root, recursive: true);
        }
    }
}
