using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using System.Text.Json;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

public class SampledEquivalenceTests
{
    [Fact]
    public void WitnessStrings_RenderAsTrulicSourceAcrossUnicodeAndEscapes()
    {
        Assert.Equal("\"Malmö\"", EquivalenceWitness.Literal("Malmö", "String"));
        Assert.Equal("\"😀\\n\\\"\\\\\"", EquivalenceWitness.Literal("😀\n\"\\", "String"));
    }

    [Fact]
    public void WitnessValueWithoutSourceSyntax_HasANonEmptyDisplayOnlyForm()
    {
        var module = TrulicParser.Parse("module Probe.Display pure F(id: Uuid): Uuid { return id }");
        var hir = HirBinder.Bind(module, [module]);
        var function = Assert.Single(hir.DeclarationsOf<BoundFunctionDecl>());
        var shown = Assert.Single(EquivalenceWitness.NamedValues(function, hir.Analysis,
            new Dictionary<string, object> { ["id"] = Guid.Parse("00000000-0000-0000-0000-000000000001") }));

        Assert.Equal("\"00000000-0000-0000-0000-000000000001\"", shown.Display);
    }

    [Fact]
    public void RejectionOutcome_DisplaysTheObservedDecimalPayload()
    {
        var module = TrulicParser.Parse("module Probe.Decimal error RateError { Off(Value: Decimal) } "
            + "pure F(n: Integer): Integer rejects RateError { return n }");
        var analysis = ModuleAnalysis.Build(module, [module]);
        var function = Assert.Single(module.Declarations.OfType<Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax>());
        var kind = Assert.Single(RejectionChannels.Of(function, analysis.RejectionDomains).Kinds);
        var outcome = new ConjectureSampler.SubjectOutcome(
            ConjectureSampler.SubjectOutcomeKind.Rejected,
            new ConjectureSampler.VariantValue(kind.Identity, "Off", [new System.Numerics.BigInteger(2)]));

        Assert.Equal("RateError.Off(2)",
            EquivalenceWitness.Rejection((ConjectureSampler.VariantValue)outcome.Value!, kind, aliasOwner: null));
    }

    [Fact]
    public void RejectionOutcome_DisplaysAPayloadWithoutClaimingSource()
    {
        var module = TrulicParser.Parse("module Probe.Display error E { Bad(Id: Uuid) } "
            + "pure F(id: Uuid): Uuid rejects E { return id }");
        var analysis = ModuleAnalysis.Build(module, [module]);
        var function = Assert.Single(module.Declarations.OfType<Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax>());
        var kind = Assert.Single(RejectionChannels.Of(function, analysis.RejectionDomains).Kinds);
        var id = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var outcome = new ConjectureSampler.SubjectOutcome(
            ConjectureSampler.SubjectOutcomeKind.Rejected,
            new ConjectureSampler.VariantValue(kind.Identity, "Bad", [id]));

        Assert.Equal(
            "E.Bad(\"00000000-0000-0000-0000-000000000001\")",
            EquivalenceWitness.Rejection((ConjectureSampler.VariantValue)outcome.Value!, kind, aliasOwner: null));
    }

    [Fact]
    public void ExceptionBeforeTheFirstDraw_RecordsOneLostAttemptThatTheRatchetReads()
    {
        var module = TrulicParser.Parse("module Probe.LostSample pure Compute(n: Integer): Integer { return n }");
        var hir = HirBinder.Bind(module, [module]);
        var function = Assert.Single(hir.DeclarationsOf<BoundFunctionDecl>());

        var result = ConjectureSampler.SampleEquivalence(function, function, hir, hir, EquivalenceSeeds.None, 1285, 10,
            default, () => throw new InvalidOperationException("seeded sampler failure"));

        Assert.Equal((1, 0, 0, 1), (result.Sampling!.Attempted, result.Sampling.Compared,
            result.Sampling.Excluded, result.Sampling.Lost));
        var sampling = result.Sampling;
        var persisted = new Trulic.Compiler.Docs.DocMutationVariant(
            "Probe.LostSample.Compute", ["Probe.LostSample.Compute"], "ArithmeticSwap", "+ -> -", 1,
            Trulic.Compiler.Docs.DocMutationVerdict.Indistinguishable,
            Trulic.Compiler.Docs.DocEquivalenceVerdict.Refused, result.DiagnosticCode, result.Cause,
            result.Witness, result.Row,
            new Trulic.Compiler.Docs.DocSamplingEvidence(sampling.Seed, sampling.Requested, sampling.Attempted,
                sampling.Compared, sampling.Excluded, sampling.Lost, sampling.RequiredBoundaryCases,
                sampling.BoundariesComplete, sampling.BoundaryInputs!, sampling.InputDigest!, sampling.ParameterDomains!,
                sampling.Limitation, sampling.ProverDiagnosticCode, sampling.ProverCause), InDenominator: true);
        var variants = new[] { persisted };
        var entry = new MutationRatchet.Entry("0000000000000001", "0000000000000002",
            Trulic.Compiler.Docs.DocMutationCounts.Of(variants), variants);
        var text = MutationRatchet.Write(new Dictionary<string, MutationRatchet.Entry>
        {
            ["Probe.LostSample.Compute"] = entry,
        });

        Assert.Null(MutationRatchet.Read(text).Problem);
    }

    private static EquivalenceAssessment Check(string source, string original, string replacement,
        IEquivalenceProver? prover = null, CancellationToken cancellationToken = default)
    {
        var module = TrulicParser.Parse(source.Replace("BODY", original, StringComparison.Ordinal));
        var candidate = TrulicParser.Parse(source.Replace("BODY", replacement, StringComparison.Ordinal));
        foreach (var parsed in new[] { module, candidate })
            Assert.DoesNotContain(SemanticAnalyzer.Analyze([parsed]).Diagnostics,
                diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var variant = new MutationVariant(candidate, module.Name + ".Compute", MutationOp.ArgumentTransposition,
            new SourceLocation(4, 1), null, original, replacement);
        return new EquivalenceChecker(prover).Check(module, [module], variant, cancellationToken);
    }

    // A rejection a handling match takes is the arm's value, not the caller's
    // rejection: the two arms tell the variants apart at every n <= 0.
    [Fact]
    public void AHandledRejection_IsComparedThroughTheArmThatTakesIt()
    {
        const string source = """
            module Probe.SampledHandled
            error Fault { Low }
            pure Inner(n: Integer): Integer
              rejects Fault
              check n > 0 rejects Fault.Low
            {
              return n;

              verify "inner" {
                (1) == 1
                (0) rejects Fault.Low
              }
            }
            pure Compute(n: Integer): Integer
            {
              BODY

              verify "one" { (1) == 1 }
            }
            """;
        var result = Check(source, "return match Inner(n) { Low => 0\n v => v };",
            "return match Inner(n) { Low => 1\n v => v };", new RefusingProver());
        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
    }

    [Fact]
    public void ANumberInTheRule_DoesNotStopTheSampleOfABoolean()
    {
        const string source = """
            module Probe.SampledFlag
            pure Compute(flag: Boolean, n: Integer): Boolean
            {
              BODY

              verify "one" { (true, 1) == false }
            }
            """;
        var result = Check(source, "return flag && n > 10;", "return flag && n >= 10;", new RefusingProver());
        Assert.Equal((EquivalenceVerdict.Disproved, 0), (result.Verdict, result.Sampling!.Lost));
    }

    // Two variants that return the same value but emit different events are
    // not equivalent.
    [Fact]
    public void EmittedEvents_TellTwoVariantsApart()
    {
        const string source = """
            module Probe.SampledEvents
            union Audit {
              Approved
              Denied
            }
            pure Compute(n: Integer): Integer
            {
              BODY

              verify "one" { (1) == 1 emits [Audit.Denied] }
            }
            """;
        var result = Check(source,
            "if (n > 10) { emit Audit.Approved; } else { emit Audit.Denied; } return n;",
            "if (n >= 10) { emit Audit.Approved; } else { emit Audit.Denied; } return n;", new RefusingProver());
        Assert.NotEqual(EquivalenceVerdict.EquivalentByExhaustion, result.Verdict);
    }

    // Two cases of a type union that hold equal values are different values.
    [Fact]
    public void TypeUnionCases_ThatHoldEqualValues_AreDifferent()
    {
        const string source = """
            module Probe.SampledTypeCases
            type Dollars: Integer
            type Cents: Integer
            union Money(Dollars, Cents)
            pure Compute(n: Integer): Money
            {
              BODY

              verify "one" { (1) == Dollars(1) }
            }
            """;
        var result = Check(source,
            "if (n > 0) { return Dollars(n); } return Cents(n);",
            "if (n >= 0) { return Dollars(n); } return Cents(n);", new RefusingProver());
        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
    }

    // An enum member held as a type case is a different value from the
    // union's inline case of the same name.
    [Fact]
    public void AHeldEnumMember_DiffersFromTheInlineCaseOfItsName()
    {
        const string source = """
            module Probe.SampledHeldEnum
            enum Color { Off }
            union Paint(Color) { Off }
            pure Compute(n: Integer): Paint
            {
              BODY

              verify "one" { (1) == Paint.Off }
            }
            """;
        var result = Check(source,
            "if (n > 0) { return Paint.Off; } return Color.Off;",
            "if (n >= 0) { return Paint.Off; } return Color.Off;", new RefusingProver());
        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
    }

    [Theory]
    [InlineData("Option<Integer>", "Some(1)", "if (n > 0) { return Some(n); } return None;", "if (n >= 0) { return Some(n); } return None;")]
    [InlineData("Map<String, Integer>", "Map { \"a\": 1 }", "if (n > 0) { return Map { \"a\": 1 }; } return Map { \"a\": 2 };", "if (n >= 0) { return Map { \"a\": 1 }; } return Map { \"a\": 2 };")]
    public void OptionAndMapResults_AreCompared(string type, string expected, string original, string replacement)
    {
        var source = """
            module Probe.SampledContainers
            pure Compute(n: Integer): TYPE
            {
              BODY

              verify "one" { (1) == EXPECTED }
            }
            """.Replace("TYPE", type, StringComparison.Ordinal).Replace("EXPECTED", expected, StringComparison.Ordinal);
        var result = Check(source, original, replacement, new RefusingProver());
        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.Equal(0, result.Sampling!.Lost);
    }

    // A function whose parameter has checks still gets the row that pins the
    // difference.
    [Fact]
    public void ACheckedParameter_StillOffersTheRow()
    {
        const string source = """
            module Probe.SampledCheckedParameter
            error AmountError { Negative }
            type Amount: Integer
              check value >= 0 rejects AmountError.Negative
            pure Compute(n: Amount): Integer
            {
              BODY

              verify "zero" { (0) == 0 }
            }
            """;
        var result = Check(source, "let raw: Integer = n; if (raw == 5) { return 1; } return 0;",
            "let raw: Integer = n; return 0;", new RefusingProver());
        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.NotNull(result.Row);
    }

    [Theory]
    [InlineData("100000000000000000000000000001.0")]
    [InlineData("0.00000000000000000000000000001")]
    public void RationalSourceBoundaries_RetainEveryDigit(string literal)
    {
        const string source = """
            module RationalBoundarySamples
            pure Compute(n: Rational): Integer
            {
              BODY

              verify "zero" { (0.0) == 0 }
            }
            """;
        var result = Check(source, "if (n == " + literal + ") { return 1; } return 0;",
            "return 0;", new RefusingProver());
        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.NotNull(result.Sampling);
        Assert.Equal(0, result.Sampling.Lost);
        Assert.NotNull(result.Row);
    }

    private const string DecimalSource = """
        module Probe.SampledDecimal
        pure Compute(n: Decimal): Rational
        {
          BODY

          verify "zero" { (0.0) == 0.0 }
        }
        """;

    private sealed class RefusingProver : IEquivalenceProver
    {
        public EquivalenceAssessment Check(ParsedModule module, IReadOnlyList<ParsedModule> modules,
            MutationVariant variant, CancellationToken cancellationToken) => EquivalenceAssessment.Refused("TRULIC3015", "solver unknown");
    }

    private sealed class IncorrectProver : IEquivalenceProver
    {
        public EquivalenceAssessment Check(ParsedModule module, IReadOnlyList<ParsedModule> modules,
            MutationVariant variant, CancellationToken cancellationToken) => new(EquivalenceVerdict.Proved);
    }

    [Fact]
    public void RepeatedInputsCannotHideAFalseEquivalenceProof()
    {
        var result = Check(DecimalSource, "return n / 3.0;", "return n / 4.0;", new IncorrectProver());
        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.Equal(DiagnosticCodes.ToolchainDisagreement, result.DiagnosticCode);
        Assert.Equal("(1.0) == (1.0 / 3.0)", result.Row);
        Assert.Equal(0, result.Sampling!.Lost);
    }

    [Fact]
    public void AnInputThatOnlyAnUnreadCheckRejects_IsNoDisagreement()
    {
        const string source = """
            module Probe.SampledUnread
            error E { Negative }
            shape Bag {
              Count: Integer
              check [Count].all(x => x >= 0) rejects E.Negative
            }
            pure Compute(q: Bag): Integer
            {
              BODY

              verify "one" { (Bag { Count: 1 }) == 1 }
            }
            """;

        var same = Check(source, "return q.Count;", "return q.Count < 0 ? 7 : q.Count;");
        Assert.Equal(EquivalenceVerdict.Refused, same.Verdict);
        Assert.NotEqual(DiagnosticCodes.ToolchainDisagreement, same.DiagnosticCode);
        Assert.True(same.Sampling!.Compared > 0);

        Assert.Equal(EquivalenceVerdict.Disproved, Check(source, "return q.Count;", "return q.Count + 1;").Verdict);
    }

    private sealed class ResourceProver : IEquivalenceProver
    {
        public EquivalenceAssessment Check(ParsedModule module, IReadOnlyList<ParsedModule> modules,
            MutationVariant variant, CancellationToken cancellationToken) =>
            new(EquivalenceVerdict.Refused, DiagnosticCodes.ProofUndischarged, "encoding budget exhausted",
                Reason: VerificationFailureReason.OperationalResourceFailure);
    }

    [Fact]
    public void OperationalAbort_CannotBecomeSampledEquivalence()
    {
        var result = Check(DecimalSource, "return n;", "return n;", new ResourceProver());
        Assert.Equal(EquivalenceVerdict.Refused, result.Verdict);
        Assert.Equal(VerificationFailureReason.OperationalResourceFailure, result.Reason);
        Assert.Null(result.Sampling);
        Assert.Null(result.Witness);
    }

    [Fact]
    public void AgreementOnEverySampleLeavesASolverRefusalUnresolved()
    {
        var first = Check(DecimalSource, "return n / 3.0;", "return n / 3.0;", new RefusingProver());
        var second = Check(DecimalSource, "return n / 3.0;", "return n / 3.0;", new RefusingProver());
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(first), System.Text.Json.JsonSerializer.Serialize(second));
        Assert.Equal(EquivalenceVerdict.Refused, first.Verdict);
        Assert.Equal(new EquivalenceSamplingEvidence(1285, 1000, 1000, 1000, 0, 0,
            first.Sampling!.RequiredBoundaryCases, true, ProverDiagnosticCode: "TRULIC3015", ProverCause: "solver unknown",
            BoundaryInputs: first.Sampling.BoundaryInputs, InputDigest: first.Sampling.InputDigest, ParameterDomains: first.Sampling.ParameterDomains), first.Sampling);
        Assert.True(first.Sampling.RequiredBoundaryCases > 1);
        Assert.Equal("TRULIC3006", first.DiagnosticCode);
    }

    [Fact]
    public void DifferentSampledValue_ReportsTheInputAndOriginalExpectedSide()
    {
        var result = Check(DecimalSource, "return n / 3.0;", "return n / 4.0;", new RefusingProver());
        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.NotNull(result.Witness);
        Assert.Equal("(1.0) == (1.0 / 3.0)", result.Row);
        Assert.Equal(0, result.Sampling!.Lost);
        Assert.True(result.Sampling.Compared > 0);
    }

    [Fact]
    public void RefusedAliasDisproof_OffersACompleteConstructorRow()
    {
        const string original = """
            module Probe.SampledAlias
            type Ratio: Decimal
              check value <= 1.0 rejects TooLarge
              verify "ratio" {
                (0.0) == 0.0
                (2.0) rejects TooLarge
              }
            """;
        var module = TrulicParser.Parse(original);
        var candidate = TrulicParser.Parse(original.Replace("value <= 1.0", "value <= 2.0", StringComparison.Ordinal));
        foreach (var parsed in new[] { module, candidate })
            Assert.DoesNotContain(SemanticAnalyzer.Analyze([parsed]).Diagnostics,
                diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var variant = new MutationVariant(candidate, module.Name + ".Ratio", MutationOp.RelationalSwap,
            new SourceLocation(3, 9), null, "<=", ">=", MutationSubjectKind.TypeAlias);

        var result = new EquivalenceChecker(new RefusingProver()).Check(module, [module], variant, default);

        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.Equal("(1.1) rejects TooLarge", result.Row);
    }

    [Theory]
    [InlineData("return (n * 2.0).toDecimalExact() / 2.0;", "return (n * 2.0).toDecimalExact() / 2.0;", "Refused")]
    [InlineData("return (n * 2.0).toDecimalExact() / 2.0;", "return n;", "Disproved")]
    [InlineData("return n;", "return (n * 2.0).toDecimalExact() / 2.0;", "Disproved")]
    public void SharedFaultsAgree_AndAsymmetricFaultsDistinguish(string original, string candidate, string verdict)
    {
        var result = Check(DecimalSource, original, candidate, new RefusingProver());
        Assert.Equal(verdict, result.Verdict.ToString());
        Assert.Equal(0, result.Sampling!.Lost);
    }

    [Fact]
    public void SharedFaultInRejectionPayload_IsComparedAsAFault()
    {
        const string source = """
            module Probe.SampledPayloadFault
            error Fault { Stop(Value: Rational) }
            pure Compute(n: Decimal): Rational
              rejects Fault
              check n == 0.0 rejects Fault.Stop(BODY)
            {
              return n

              verify "zero" { (0.0) == 0.0 }
              verify "stop" { (3.0) rejects Fault.Stop(3.0) }
            }
            """;
        var shared = Check(source, "(n * 2.0).toDecimalExact() / 2.0", "(n * 2.0).toDecimalExact() / 2.0", new RefusingProver());
        Assert.Equal(EquivalenceVerdict.Refused, shared.Verdict);
        Assert.Equal(1000, shared.Sampling!.Compared);
        Assert.Equal(0, shared.Sampling.Lost);
        foreach (var (left, right) in new[] { ("(n * 2.0).toDecimalExact() / 2.0", "n"), ("n", "(n * 2.0).toDecimalExact() / 2.0") })
        {
            var changed = Check(source, left, right, new RefusingProver());
            Assert.Equal(EquivalenceVerdict.Disproved, changed.Verdict);
            Assert.Equal(0, changed.Sampling!.Lost);
        }
    }

    [Fact]
    public void ComparedStringLiteral_ReachesEitherParameterAndRejectionPayload()
    {
        var source = """
            module Probe.SampledStrings
            error Fault { Stop(Detail: String) }
            pure Compute(a: String, b: String): Integer
              rejects Fault
              check a != "needle" || b != "needle" rejects Fault.Stop(a)
            {
              BODY

              verify "ordinary" { ("ok", "ok") == 0 }
              verify "stop" { ("needle", "needle") rejects Fault.Stop("needle") }
            }
            """;
        var original = "return 0;";
        var module = TrulicParser.Parse(source.Replace("BODY", original, StringComparison.Ordinal));
        var changed = TrulicParser.Parse(source.Replace("BODY", original, StringComparison.Ordinal)
            .Replace("rejects Fault.Stop(a)", "rejects Fault.Stop(\"changed\")", StringComparison.Ordinal));
        foreach (var parsed in new[] { module, changed })
            Assert.DoesNotContain(SemanticAnalyzer.Analyze([parsed]).Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var variant = new MutationVariant(changed, module.Name + ".Compute", MutationOp.ArgumentTransposition,
            new SourceLocation(4, 1), null, "a", "changed");
        var result = new EquivalenceChecker().Check(module, [module], variant, default);
        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.Equal("a = \"needle\", b = \"needle\"", result.Witness);
        Assert.Equal(0, result.Sampling!.Lost);
    }

    [Theory]
    [InlineData("input.Amount == 73.0", "73")]
    [InlineData("input.Name == \"needle\"", "needle")]
    public void RecordFields_IncludeBodyConstantsAndStringLiterals(string condition, string witness)
    {
        const string source = """
            module Probe.SampledRecord
            shape Input {
              Amount: Decimal
              Name: String
            }
            pure Compute(input: Input): Integer
            {
              BODY

              verify "ordinary" { (Input { Amount: 0.0, Name: "ok" }) == 0 }
            }
            """;
        var result = Check(source,
            "if (" + condition + ") { return 1; } return 0;",
            "return 0;", new RefusingProver());
        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.Contains(witness, result.Witness, StringComparison.Ordinal);
        Assert.Equal(0, result.Sampling!.Lost);
        Assert.Equal(0, result.Sampling.Excluded);
    }

    [Fact]
    public void MoreBoundariesThanTheBudget_AreSampledAndReportedAsIncomplete()
    {
        const string source = """
            module Probe.SampledBudget
            pure Compute(name: String, other: String): Integer
            {
              BODY

              verify "ordinary" { ("ok", "ok") == 0 }
            }
            """;
        var body = "return match name { " + string.Join("\n", Enumerable.Range(0, 1000).Select(index => $"\"name{index}\" => 0")) + "\n _ => 0 };";
        var result = Check(source, body, body, new RefusingProver());
        Assert.Equal((EquivalenceVerdict.Refused, 499, 1000, 1000, false),
            (result.Verdict, result.Sampling!.RequiredBoundaryCases, result.Sampling.Attempted, result.Sampling.Compared,
                result.Sampling.BoundariesComplete));
        Assert.Matches(@"^the 1000-case budget tries 499 of \d{4} boundary assignments$", result.Sampling.Limitation);
    }

    // The sampler draws no value of a trait.
    [Fact]
    public void UnsupportedInputDomain_CannotBecomeEquivalent()
    {
        var source = """
            module Probe.SampledUnsupported
            trait Held { Size: Integer }
            shape Box : Held { Size: Integer }
            pure Compute(held: Held, n: Integer): Integer
            {
              BODY

              verify "one" { (Box { Size: 2 }, 1) == 1 }
            }
            """;
        var result = Check(source, "return n;", "return n;", new RefusingProver());
        Assert.Equal(EquivalenceVerdict.Refused, result.Verdict);
        Assert.Equal("Z3 did not prove it: solver unknown; equivalence sampling cannot draw `held`: no generator exists yet for a value "
            + "of type `Held`", result.Cause);
        Assert.Equal(0, result.Sampling!.Compared);
        Assert.False(result.Sampling.BoundariesComplete);
    }

    [Fact]
    public void Cancellation_PropagatesBeforeSampling()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => Check(DecimalSource, "return n / 3.0;", "return n / 3.0;",
            new RefusingProver(), cancellation.Token));
    }

    [Fact]
    public void UnsupportedInterpreter_CannotAgreeWithItself()
    {
        // The Core-IR evaluator refuses the Text projection of a list.
        const string body = "let shown = [n].Text; return n;";
        var result = Check(DecimalSource, body, body, new RefusingProver());
        Assert.Equal(EquivalenceVerdict.Refused, result.Verdict);
        Assert.Equal(1, result.Sampling!.Lost);
        Assert.Equal(0, result.Sampling.Compared);
        Assert.False(result.Sampling.BoundariesComplete);
    }

    [Fact]
    public void ExternTaint_PreventsSamplingEvenAfterUnknown()
    {
        var library = TrulicParser.Parse("""
            extern module Lib.Host impl "Host.impl.cs"
            public extern Magic(n: Decimal): Decimal
            """);
        var module = TrulicParser.Parse("""
            module Probe.SampledExtern
            import Lib.Host
            pure Compute(n: Decimal): Rational
              rejects ExternFault
            {
              if (n == 0.0) { return 0.0 } return Magic(n)

              verify "zero" { (0.0) == 0.0 }
            }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([library, module]).Diagnostics,
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var variant = new MutationVariant(module, module.Name + ".Compute", MutationOp.ArgumentTransposition,
            new SourceLocation(4, 1), null, "same", "same");
        var result = new EquivalenceChecker(new RefusingProver()).Check(module, [library, module], variant, default);
        Assert.Equal(EquivalenceVerdict.Refused, result.Verdict);
        Assert.Equal("TRULIC3013", result.DiagnosticCode);
        Assert.Null(result.Sampling);
        Assert.Equal(MutationVariantOutcome.Indistinguishable, MutationOutcomePolicy.FromPolicy(
            MutationOutcomePolicy.ApplyEquivalence(Trulic.Verification.MutationPolicy.MutationOutcome.Indistinguishable, result.Verdict)));
    }

    [Fact]
    public void ImportedBody_ResolvesItsOwnPrivateHelper()
    {
        var library = TrulicParser.Parse("""
            module Lib.Scope
            private pure Helper(n: Decimal): Rational
            {
              return n / 3.0

              verify "zero" { (0.0) == 0.0 }
            }
            pure Route(n: Decimal): Rational
            {
              return Helper(n)

              verify "zero" { (0.0) == 0.0 }
            }
            """);
        const string source = """
            module Probe.SampledScope
            import Lib.Scope { Route }
            private pure Helper(n: Decimal): Rational
            {
              return n / 4.0

              verify "zero" { (0.0) == 0.0 }
            }
            pure Compute(n: Decimal): Rational
            {
              return TARGET(n)

              verify "zero" { (0.0) == 0.0 }
            }
            """;
        var original = TrulicParser.Parse(source.Replace("TARGET", "Route", StringComparison.Ordinal));
        var candidate = TrulicParser.Parse(source.Replace("TARGET", "Helper", StringComparison.Ordinal));
        foreach (var module in new[] { original, candidate })
            Assert.DoesNotContain(SemanticAnalyzer.Analyze([library, module]).Diagnostics,
                diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var variant = new MutationVariant(candidate, original.Name + ".Compute", MutationOp.ArgumentTransposition,
            new SourceLocation(8, 1), null, "Route", "Helper");
        var result = new EquivalenceChecker(new RefusingProver()).Check(original, [library, original], variant, default);
        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.NotNull(result.Witness);
        Assert.Equal(0, result.Sampling!.Lost);
    }

    [Fact]
    public void ImportedRejectionPayload_UsesItsDeclaringModule()
    {
        var library = TrulicParser.Parse("""
            module Lib.Payload
            error Fault { Stop(Value: Rational) }
            private pure Helper(n: Decimal): Rational
            {
              return n / 3.0

              verify "zero" { (0.0) == 0.0 }
            }
            pure Route(n: Decimal): Rational
              rejects Fault
              check n == 0.0 rejects Fault.Stop(Helper(n))
            {
              return n

              verify "zero" { (0.0) == 0.0 }
              verify "stop" { (3.0) rejects Fault.Stop(1.0) }
            }
            """);
        const string source = """
            module Probe.SampledPayload
            import Lib.Payload { Route, Fault }
            private pure Helper(n: Decimal): Rational
            {
              return n / 4.0;

              verify "zero" { (0.0) == 0.0 }
            }
            pure Compute(n: Decimal): Rational
              rejects Fault
              CHECK
            {
              return BODY;

              verify "zero" { (0.0) == 0.0 }
              verify "stop" { (12.0) rejects Fault.Stop(4.0) }
            }
            """;
        var original = TrulicParser.Parse(source.Replace("CHECK", "", StringComparison.Ordinal).Replace("BODY", "Route(n)", StringComparison.Ordinal));
        var candidate = TrulicParser.Parse(source.Replace("CHECK", "check n == 0.0 rejects Fault.Stop(Helper(n))", StringComparison.Ordinal)
            .Replace("BODY", "n", StringComparison.Ordinal));
        foreach (var module in new[] { original, candidate })
            Assert.DoesNotContain(SemanticAnalyzer.Analyze([library, module]).Diagnostics,
                diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var variant = new MutationVariant(candidate, original.Name + ".Compute", MutationOp.ArgumentTransposition,
            new SourceLocation(8, 1), null, "Route", "local");
        var result = new EquivalenceChecker(new RefusingProver()).Check(original, [library, original], variant, default);
        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.Equal(0, result.Sampling!.Lost);
    }

    [Fact]
    public void DuplicateConcreteRanks_DestroyAllThreeHistoricalEquivalences()
    {
        var path = Path.Combine(Trulic.Testing.GoldenFile.RepoRoot(), "src/Trulic.Compiler/Analysis/ConversionLatticePolicy.trulic");
        var source = File.ReadAllText(path);
        Assert.NotEqual(source, source.Replace("\"Decimal\" => 2", "\"Decimal\" => 1", StringComparison.Ordinal));
        var parsed = SourceModule.Parse(source.Replace("\"Decimal\" => 2", "\"Decimal\" => 1", StringComparison.Ordinal));
        var module = parsed.Module;
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var selected = MutationVariantGenerator.Generate(parsed).Where(variant =>
            (variant.TargetFqn.EndsWith(".NumericJoin", StringComparison.Ordinal) &&
                (variant.Op == MutationOp.ParameterTransposition || variant.Original == "<")) ||
            (variant.TargetFqn.EndsWith(".ScalarStep", StringComparison.Ordinal) && variant.Original == ">")).ToArray();
        Assert.Equal(3, selected.Length);
        foreach (var variant in selected)
        {
            var assessment = new EquivalenceChecker().Check(module, [module], variant, default);
            Assert.Equal(EquivalenceVerdict.Disproved, assessment.Verdict);
            Assert.NotNull(assessment.Witness);
            Assert.Null(assessment.Sampling);
            Assert.NotNull(assessment.Row);
        }
    }
    [Fact]
    public void RefusedDecimalDivision_UsesDeterministicSampling()
    {
        var module = TrulicParser.Parse("""
            module Probe.NoDifferenceFound
            pure Divide(n: Decimal): Rational
            {
              return n / 3.0

              verify "zero" { (0.0) == 0.0 }
            }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var variant = new MutationVariant(module, module.Name + ".Divide", MutationOp.ArgumentTransposition,
            new SourceLocation(4, 1), null, "same", "same");
        var result = new EquivalenceChecker(new RefusingProver()).Check(module, [module], variant, default);
        Assert.Equal("Refused", result.Verdict.ToString());
    }

    [Fact]
    public void EveryCurrentAcceptance_IsMeasuredWithoutDeletingMigrationEvidence()
    {
        var root = Trulic.Testing.GoldenFile.RepoRoot();
        string[] paths = ["examples/PropertyVerification.trulic", "patterns/money.trulic",
            "src/Trulic.Compiler/Analysis/ConversionLatticePolicy.trulic", "src/Trulic.Compiler/Analysis/ScalarArithmeticPolicy.trulic"];
        var sources = paths.Select(path => SourceModule.Parse(File.ReadAllText(Path.Combine(root, path)))).ToArray();
        var modules = sources.Select(source => source.Module).ToArray();
        Assert.DoesNotContain(SemanticAnalyzer.Analyze(modules).Diagnostics,
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        using var population = JsonDocument.Parse(File.ReadAllText(Path.Combine(root,
            "src/Trulic.Verification.Tests/Mutation/EquivalenceMigration.json")));
        Assert.Equal(6, Assert.Single(population.RootElement.GetProperty("RetiredRows").EnumerateArray()).GetInt32());
        var cases = population.RootElement.GetProperty("Cases").EnumerateArray().ToArray();
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 7, 8, 9, 10, 11, 12, 13 },
            cases.Select(row => row.GetProperty("HistoricalRow").GetInt32()).Order());
        Assert.Equal(12, cases.Select(row => (row.GetProperty("Target").GetString(), row.GetProperty("Op").GetString(),
            row.GetProperty("Edit").GetString(), row.GetProperty("Occurrence").GetInt32())).Distinct().Count());
        var measured = new List<(string Target, string Verdict)>();
        foreach (var acceptance in cases)
        {
            var target = acceptance.GetProperty("Target").GetString()!;
            var module = Assert.Single(modules, module => target.StartsWith(module.Name + ".", StringComparison.Ordinal));
            var variants = MutationVariantGenerator.Generate(module, modules, sources[Array.IndexOf(modules, module)]);
            var identities = MutationRatchet.Identities(variants);
            var originalEdit = acceptance.GetProperty("Edit").GetString()!;
            var edit = target.EndsWith(".NumericResult", StringComparison.Ordinal) || target.EndsWith(".SumResult", StringComparison.Ordinal)
                ? originalEdit.Replace(": String", ": NumericKind", StringComparison.Ordinal) : originalEdit;
            var identity = (acceptance.GetProperty("Op").GetString(), edit, acceptance.GetProperty("Occurrence").GetInt32());
            var variant = Assert.Single(variants, variant => variant.TargetFqn == target && identities[variant] == identity);
            var assessment = new EquivalenceChecker().Check(module, modules, variant, default);
            Assert.True(assessment.Verdict is EquivalenceVerdict.Proved or EquivalenceVerdict.EquivalentByExhaustion,
                target + " " + edit + ": " + assessment);
            Assert.Equal(acceptance.GetProperty("ExpectedVerdict").GetString(), assessment.Verdict.ToString());
            if (assessment.Sampling is { } sampling)
            {
                Assert.Equal(1000, sampling.Attempted);
                Assert.Equal(1000, sampling.Compared);
                Assert.Equal(0, sampling.Excluded);
                Assert.Equal(0, sampling.Lost);
                Assert.True(sampling.BoundariesComplete);
            }
            measured.Add((target, assessment.Verdict.ToString()));
        }
        Assert.Equal(12, measured.Count);
        Assert.Equal(8, measured.Select(row => row.Target).Distinct().Count());
        Assert.Equal(2, measured.Count(row => row.Verdict == "Proved"));
        Assert.Equal(10, measured.Count(row => row.Verdict == "EquivalentByExhaustion"));
    }

    [Fact]
    public void ExhaustionChecksDistinctNamesEvenWithoutAnyLiteral()
    {
        const string source = """
            module Probe.Names
            pure Compute(a: String, b: String): String
            {
              BODY

              verify "same" { ("a", "a") == "a" }
            }
            """;
        var result = Check(source, "return a;", "return b;", new RefusingProver());
        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.NotNull(result.Row);
        Assert.Null(result.Sampling);
    }

    [Fact]
    public void AProductAboveTheLimitGetsNoExhaustiveCredit()
    {
        const string source = """
            module Probe.ManyNames
            pure Compute(a: String, b: String, c: String, d: String, e: String, f: String): String
            {
              BODY

              verify "first" { ("a", "b", "c", "d", "e", "f") == "a" }
            }
            """;
        var result = Check(source, "return a;", "return a;", new RefusingProver());
        Assert.Equal(EquivalenceVerdict.Refused, result.Verdict);
        Assert.Equal(1000, result.Sampling!.Compared);
    }

    [Fact]
    public void EqualityAccepts_ExhaustsEveryPairOfNames()
    {
        var path = Path.Combine(Trulic.Testing.GoldenFile.RepoRoot(), "src", "Trulic.Compiler", "Analysis", "ConversionLatticePolicy.trulic");
        var parsed = SourceModule.Parse(File.ReadAllText(path));
        var variant = Assert.Single(MutationVariantGenerator.Generate(parsed), v =>
            v.TargetFqn.EndsWith(".EqualityAccepts", StringComparison.Ordinal) && v.Op == MutationOp.ParameterTransposition);
        var assessment = new EquivalenceChecker().Check(parsed.Module, [parsed.Module], variant, default);
        Assert.Equal(EquivalenceVerdict.EquivalentByExhaustion, assessment.Verdict);
        Assert.Null(assessment.Sampling);
    }
}
