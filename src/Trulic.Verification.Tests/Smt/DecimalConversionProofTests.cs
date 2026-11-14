using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Trulic.Verification.Mutation;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Trulic.Verification.Tests.Smt;

public sealed class DecimalConversionProofTests(ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    internal const string Source = """
        module T
        pure Double(a: Decimal): Decimal
          verify "zero" { (0.0) == 0.0 }
          verify "a double is never negative" forall (a) where a >= 0.0 { (a) >= 0.0 }
        { return (a * 2).toDecimalExact(); }
        """;

    private const string TwoBindings = """
        module T
        pure Double(a: Decimal, b: Decimal): Decimal
          verify "zero" { (0.0, 0.0) == 0.0 }
          verify "nonnegative" forall (a, b) where a >= 0.0 && b >= 0.0 { (a, b) >= 0.0 }
        { return (a * 2 + b).toDecimalExact(); }
        """;

    internal static (ProofDischargeEngine.Result Result, ConjectureSampler.ReplayResult Replay) ConfirmedConversion(string source = Source,
        Dictionary<string, object>? input = null)
    {
        input ??= new Dictionary<string, object> { ["a"] = decimal.MaxValue };
        var fixture = Fixture(source);
        Assert.Empty(fixture.Errors);
        var (function, analysis, _) = fixture;
        var witness = new WitnessModel(WitnessKind.Shape, Fields: input.ToDictionary(p => p.Key,
            p => new WitnessModel(WitnessKind.Primitive, PrimitiveValue: Convert.ToString(p.Value, CultureInfo.InvariantCulture))));
        var replay = ConjectureSampler.Replay(function.ForallBlocks[0], function, analysis, input);
        var crossCheck = ClaimCrossCheck.ReplayCounterexample(function.ForallBlocks[0], function, analysis, witness).Check;
        var result = new ProofDischargeEngine.Result(ProofDischargeEngine.Outcome.Failed,
            "non-representable conversion is reachable — counter-example: " + string.Join(", ", witness.Fields!.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key} = {p.Value.PrimitiveValue}")), null,
            Reason: VerificationFailureReason.ProofDisproven, Witness: witness, CrossCheck: crossCheck);
        ReachableDefect.IsFailedByZ3(result, DefectKind.NonRepresentableConversion);
        Assert.Equal(ConjectureSampler.ReplayKind.Falsified, replay.Kind);
        Assert.Equal("Z3's counterexample fails when run: " + replay.Detail, crossCheck.Detail);
        return (result, replay);
    }

    private static (FunctionDecl Function, ModuleAnalysis Analysis, Diagnostic[] Errors) Fixture(string source)
    {
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        return (module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0), ModuleAnalysis.Build(module), errors);
    }

    internal static void AssertResult(ProofDischargeEngine.Result result, string source,
        Func<ConjectureSampler.ReplayResult, ConjectureSampler.ReplayResult>? observeReplay = null,
        Func<IReadOnlyDictionary<string, object>, IReadOnlyDictionary<string, object>>? observeInput = null) =>
        DecimalConversionProof.AssertResult(result, Evidence(result, source, observeInput), observeReplay);

    private static DecimalConversionProof.FixtureEvidence Evidence(ProofDischargeEngine.Result result, string source,
        Func<IReadOnlyDictionary<string, object>, IReadOnlyDictionary<string, object>>? observeInput = null)
    {
        var (function, analysis, errors) = Fixture(source);
        var block = function.ForallBlocks[0];
        var names = block.Bindings.Select(b => b.Name).ToArray();
        var slots = block.Bindings.Select(b => (b.Name, ForallBindingTypes.Resolved(b, analysis.Typed)!));
        var (values, complete) = EquivalenceWitness.Values(slots, analysis, result.Witness);
        var observedValues = values is null || observeInput is null ? values : observeInput(values);
        var actual = errors.Length == 0 && result.Outcome == ProofDischargeEngine.Outcome.Failed && complete && values is not null
            ? ConjectureSampler.Replay(block, function, analysis, values)
            : (ConjectureSampler.ReplayResult?)null;
        return new(source, errors, names, values, complete, observedValues, actual);
    }

    internal static void AssertDispatcher(VerificationResult result, string source)
    {
        var proof = new ProofDischargeEngine.Result(ProofDischargeEngine.Outcome.Failed, result.Message, null,
            Reason: result.Reason, Witness: result.Witness, CrossCheck: result.CrossCheck);
        var evidence = result.State == VerificationState.Failed && result.SampledCases is null
            ? Evidence(proof, source)
            : new DecimalConversionProof.FixtureEvidence(source, [], [], null, false, null, null);
        DecimalConversionProof.AssertDispatcher(result, evidence);
    }

    [Fact]
    public void AConfirmedConversion_IsAdmissible()
    {
        var (result, replay) = ConfirmedConversion();
        output.WriteLine(JsonSerializer.Serialize(new { Source, result, replay }, Json));
        AssertResult(result, Source);
        foreach (var text in new[] { decimal.MaxValue.ToString(CultureInfo.InvariantCulture) + ".0", decimal.MaxValue.ToString(CultureInfo.InvariantCulture) + "/1" })
        {
            var sameValue = result with
            {
                Witness = result.Witness! with { Fields = new Dictionary<string, WitnessModel> { ["a"] = new(WitnessKind.Primitive, text) } },
                Detail = "non-representable conversion is reachable — counter-example: a = " + text,
            };
            AssertResult(sameValue, Source);
        }
    }

    private static ProofDischargeEngine.Result Refusal => new(ProofDischargeEngine.Outcome.Refused,
        DecimalConversionProof.UnknownDetail, null, Reason: VerificationFailureReason.DefectFreedomUnproven);

    private static void Rejected(string dimension, Action assertion)
    {
        var failure = Assert.Throws<DecimalConversionProof.Violation>(assertion);
        Assert.True(dimension == failure.Dimension, $"Expected {dimension}; received {failure.Dimension}\n{failure.Message}");
        Assert.Contains("\"result\":", failure.Message, StringComparison.Ordinal);
        Assert.Contains("\"source\":", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryProofOutcome_HasAnExactDecision()
    {
        var good = ConfirmedConversion().Result;
        var accepted = 0;
        var rejected = 0;
        foreach (var outcome in Enum.GetValues<ProofDischargeEngine.Outcome>())
        {
            var result = outcome == ProofDischargeEngine.Outcome.Refused ? Refusal : good with { Outcome = outcome };
            if (outcome is ProofDischargeEngine.Outcome.Refused or ProofDischargeEngine.Outcome.Failed)
            {
                AssertResult(result, Source);
                accepted++;
            }
            else
            {
                Rejected("outcome", () => AssertResult(result, Source));
                rejected++;
            }
        }
        Assert.Equal(5, Enum.GetValues<ProofDischargeEngine.Outcome>().Length);
        Assert.Equal(2, accepted);
        Assert.Equal(3, rejected);
        Rejected("outcome", () => AssertResult(good with { Outcome = (ProofDischargeEngine.Outcome)int.MaxValue }, Source));
    }

    [Fact]
    public void EveryReason_IsCheckedForBothBranches()
    {
        var good = ConfirmedConversion().Result;
        var reasons = Enum.GetValues<VerificationFailureReason>().Select(r => (VerificationFailureReason?)r).Append(null).Append((VerificationFailureReason)int.MaxValue).ToArray();
        foreach (var result in new[] { Refusal, good })
        {
            var accepted = 0;
            var rejected = 0;
            foreach (var reason in reasons)
            {
                var changed = result with { Reason = reason };
                if (reason == result.Reason) { AssertResult(changed, Source); accepted++; }
                else { Rejected("reason", () => AssertResult(changed, Source)); rejected++; }
            }
            Assert.Equal(1, accepted);
            Assert.Equal(reasons.Length - 1, rejected);
        }
        output.WriteLine($"Reason population: {reasons.Length} per branch; exactly one accepted, {reasons.Length - 1} rejected per branch.");
    }

    [Fact]
    public void EveryDefectAndCrossCheckKind_HasAnExactDecision()
    {
        var good = ConfirmedConversion().Result;
        var defectsAccepted = 0;
        var defectsRejected = 0;
        foreach (var kind in Enum.GetValues<DefectKind>())
        {
            var changed = good with { Detail = good.Detail!.Replace(DefectKind.NonRepresentableConversion.Label(), kind.Label(), StringComparison.Ordinal) };
            if (kind == DefectKind.NonRepresentableConversion) { AssertResult(changed, Source); defectsAccepted++; }
            else { Rejected("failure-detail", () => AssertResult(changed, Source)); defectsRejected++; }
        }
        Assert.Equal(4, Enum.GetValues<DefectKind>().Length);
        Assert.Equal(1, defectsAccepted);
        Assert.Equal(3, defectsRejected);
        var accepted = 0;
        var rejected = 0;
        foreach (var kind in Enum.GetValues<CrossCheckKind>())
        {
            var changed = good with { CrossCheck = good.CrossCheck! with { Kind = kind } };
            if (kind == CrossCheckKind.Confirmed) { AssertResult(changed, Source); accepted++; }
            else { Rejected("crosscheck-kind", () => AssertResult(changed, Source)); rejected++; }
        }
        Assert.Equal(4, Enum.GetValues<CrossCheckKind>().Length);
        Assert.Equal(1, accepted);
        Assert.Equal(3, rejected);
    }

    [Fact]
    public void EveryReplayKind_HasAnExactDecision()
    {
        var good = ConfirmedConversion().Result;
        var accepted = 0;
        var rejected = 0;
        foreach (var kind in Enum.GetValues<ConjectureSampler.ReplayKind>())
        {
            if (kind == ConjectureSampler.ReplayKind.Falsified) { AssertResult(good, Source, r => r with { Kind = kind }); accepted++; }
            else { Rejected("replay-kind", () => AssertResult(good, Source, r => r with { Kind = kind })); rejected++; }
        }
        Assert.Equal(6, Enum.GetValues<ConjectureSampler.ReplayKind>().Length);
        Assert.Equal(1, accepted);
        Assert.Equal(5, rejected);
    }

    [Theory]
    [InlineData("missing", "witness-shape")]
    [InlineData("shape-payload", "witness-shape")]
    [InlineData("null-fields", "witness-shape")]
    [InlineData("empty", "witness-names")]
    [InlineData("extra", "witness-names")]
    [InlineData("renamed", "witness-names")]
    [InlineData("truncated", "witness-names")]
    [InlineData("null-value", "witness-value")]
    [InlineData("child-payload", "witness-value")]
    [InlineData("unbuildable", "witness-build")]
    [InlineData("outside-decimal", "witness-build")]
    [InlineData("fractional", "witness-build")]
    [InlineData("detail-input", "failure-detail")]
    [InlineData("generic-assertion", "failure-detail")]
    [InlineData("missing-crosscheck", "crosscheck")]
    [InlineData("crosscheck-input", "crosscheck-detail")]
    [InlineData("crosscheck-defect", "crosscheck-detail")]
    public void CorruptEvidence_IsRejectedAtItsDimension(string cell, string dimension)
    {
        var good = ConfirmedConversion().Result;
        var w = good.Witness!;
        var fields = new Dictionary<string, WitnessModel>(w.Fields!);
        var changed = cell switch
        {
            "missing" => good with { Witness = null },
            "shape-payload" => good with { Witness = w with { PrimitiveValue = "noise" } },
            "null-fields" => good with { Witness = w with { Fields = null } },
            "empty" => good with { Witness = w with { Fields = new Dictionary<string, WitnessModel>() } },
            "extra" => good with { Witness = w with { Fields = new Dictionary<string, WitnessModel>(fields) { ["b"] = fields["a"] } } },
            "renamed" => good with { Witness = w with { Fields = new Dictionary<string, WitnessModel> { ["m"] = fields["a"] } } },
            "truncated" => good with { Witness = w with { Fields = new Dictionary<string, WitnessModel>(fields) { ["…"] = new(WitnessKind.Primitive, "one omitted") } } },
            "null-value" => good with { Witness = w with { Fields = new Dictionary<string, WitnessModel> { ["a"] = new(WitnessKind.Primitive) } } },
            "child-payload" => good with { Witness = w with { Fields = new Dictionary<string, WitnessModel> { ["a"] = fields["a"] with { Elements = [] } } } },
            "unbuildable" => good with { Witness = w with { Fields = new Dictionary<string, WitnessModel> { ["a"] = new(WitnessKind.Primitive, "not a number") } } },
            "outside-decimal" => good with { Witness = w with { Fields = new Dictionary<string, WitnessModel> { ["a"] = new(WitnessKind.Primitive, "79228162514264337593543950336") } } },
            "fractional" => good with { Witness = w with { Fields = new Dictionary<string, WitnessModel> { ["a"] = new(WitnessKind.Primitive, "1/3") } } },
            "detail-input" => good with { Detail = "non-representable conversion is reachable — counter-example: a = 1" },
            "generic-assertion" => good with { Detail = "assertion row 1 is falsifiable — counter-example: a = 1" },
            "missing-crosscheck" => good with { CrossCheck = null },
            "crosscheck-input" => good with { CrossCheck = good.CrossCheck! with { Detail = good.CrossCheck.Detail.Replace(decimal.MaxValue.ToString(CultureInfo.InvariantCulture), "0", StringComparison.Ordinal) } },
            "crosscheck-defect" => good with { CrossCheck = good.CrossCheck! with { Detail = good.CrossCheck.Detail.Replace("non-representable conversion", "division by zero", StringComparison.Ordinal) } },
            _ => throw new ArgumentOutOfRangeException(nameof(cell)),
        };
        Rejected(dimension, () => AssertResult(changed, Source));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(2)]
    public void ReplayCount_MustBeExactlyOne(int? cases)
    {
        var good = ConfirmedConversion().Result;
        Rejected("crosscheck-count", () => AssertResult(good with { CrossCheck = good.CrossCheck! with { Cases = cases } }, Source));
    }

    [Fact]
    public void EveryWitnessKind_IsCheckedAtBothLevels()
    {
        var good = ConfirmedConversion().Result;
        var accepted = 0;
        var rejected = 0;
        foreach (var kind in Enum.GetValues<WitnessKind>())
        {
            var top = good with { Witness = good.Witness! with { Kind = kind } };
            if (kind == WitnessKind.Shape) { AssertResult(top, Source); accepted++; }
            else { Rejected("witness-shape", () => AssertResult(top, Source)); rejected++; }
            var child = good with { Witness = good.Witness! with { Fields = new Dictionary<string, WitnessModel> { ["a"] = good.Witness.Fields!["a"] with { Kind = kind } } } };
            if (kind == WitnessKind.Primitive) { AssertResult(child, Source); accepted++; }
            else { Rejected("witness-value", () => AssertResult(child, Source)); rejected++; }
        }
        Assert.Equal(4, Enum.GetValues<WitnessKind>().Length);
        Assert.Equal(2, accepted);
        Assert.Equal(6, rejected);
    }

    [Fact]
    public void Refusal_RequiresTheWholeMessageAndAbsentEvidence()
    {
        AssertResult(Refusal, Source);
        foreach (var detail in new[] { null, "", DecimalConversionProof.UnknownDetail + " extra", DecimalConversionProof.UnknownDetail.Replace("Decimal", "Integer", StringComparison.Ordinal), DecimalConversionProof.UnknownDetail.Split(';')[0] })
            Rejected("refusal-detail", () => AssertResult(Refusal with { Detail = detail }, Source));
        var good = ConfirmedConversion().Result;
        Rejected("refusal-witness", () => AssertResult(Refusal with { Witness = good.Witness }, Source));
        Rejected("refusal-crosscheck", () => AssertResult(Refusal with { CrossCheck = good.CrossCheck }, Source));
    }

    [Fact]
    public void CompleteTwoBindingEvidence_IsAccepted_AndNeitherBindingCanDisappear()
    {
        var good = ConfirmedConversion(TwoBindings, new() { ["a"] = decimal.MaxValue, ["b"] = 0m }).Result;
        AssertResult(good, TwoBindings);
        var rejected = 0;
        foreach (var name in new[] { "a", "b" })
        {
            var fields = new Dictionary<string, WitnessModel>(good.Witness!.Fields!);
            fields.Remove(name);
            Rejected("witness-names", () => AssertResult(good with { Witness = good.Witness with { Fields = fields } }, TwoBindings));
            rejected++;
            Rejected("witness-input", () => AssertResult(good, TwoBindings,
                observeInput: values => new Dictionary<string, object>(values) { [name] = (decimal)values[name] + (name == "a" ? -1m : 1m) }));
        }
        Assert.Equal(2, rejected);
    }

    [Fact]
    public void ActualReplay_RejectsHeldOutsideDomainOtherDefectsAndFalseAssertions()
    {
        var good = ConfirmedConversion().Result;
        Rejected("replay-kind", () => AssertResult(good, Source.Replace("(a * 2).toDecimalExact()", "a", StringComparison.Ordinal)));
        Rejected("replay-kind", () => AssertResult(good, Source.Replace("where a >= 0.0", "where a < 0.0", StringComparison.Ordinal)));
        const string integerOverflow = """
            module T
            pure Double(a: Integer): Integer
              verify "zero" { (0) == 0 }
              verify "nonnegative" forall (a) where a >= 0 { (a) >= 0 }
            { return a * 2; }
            """;
        var otherDefect = good with
        {
            Detail = "non-representable conversion is reachable — counter-example: a = 9223372036854775807",
            Witness = good.Witness! with { Fields = new Dictionary<string, WitnessModel> { ["a"] = new(WitnessKind.Primitive, "9223372036854775807") } },
        };
        Rejected("replay-defect", () => AssertResult(otherDefect, integerOverflow));
        var falseAssertion = Source.Replace("(a * 2).toDecimalExact()", "a", StringComparison.Ordinal).Replace("{ (a) >= 0.0 }", "{ (a) < 0.0 }", StringComparison.Ordinal);
        Rejected("replay-defect", () => AssertResult(good, falseAssertion));
        var invalid = Source.Replace("  verify \"zero\" { (0.0) == 0.0 }", "", StringComparison.Ordinal);
        var failure = Assert.Throws<DecimalConversionProof.Violation>(() => AssertResult(good, invalid));
        Assert.Equal("fixture", failure.Dimension);
        using var evidence = JsonDocument.Parse(failure.Message[(failure.Message.IndexOf('\n', StringComparison.Ordinal) + 1)..]);
        Assert.Equal(JsonValueKind.Null, evidence.RootElement.GetProperty("actual").ValueKind);
    }

    [Fact]
    public void ObservedReplay_CannotChangeReasonDefectInputOrOtherEvidence()
    {
        var good = ConfirmedConversion().Result;
        Rejected("witness-input", () => AssertResult(good, Source,
            observeInput: values => new Dictionary<string, object>(values) { ["a"] = decimal.MaxValue - 1 }));
        Rejected("replay-reason", () => AssertResult(good, Source, r => r with { Reason = VerificationFailureReason.OperationalResourceFailure }));
        Rejected("replay-defect", () => AssertResult(good, Source, r => r with { Detail = "a = 0" }));
        Rejected("replay-input", () => AssertResult(good, Source, r => r with { Detail = r.Detail.Replace(decimal.MaxValue.ToString(CultureInfo.InvariantCulture), "0", StringComparison.Ordinal) }));
        Rejected("replay-evidence", () => AssertResult(good, Source, r => r with { Detail = r.Detail.Replace("The exact value", "Other evidence", StringComparison.Ordinal) }));
        var failure = Record.Exception(() => AssertResult(good, Source, _ => throw new XunitException("negative control")));
        Assert.IsType<XunitException>(failure);
        Assert.IsNotType<DecimalConversionProof.Violation>(failure);
    }

    private static VerificationResult Dispatch(ProofDischargeEngine.Result result) => new("forall_Double_v", "test.trulic", 1, 1,
        VerificationState.Failed, result.Detail, Reason: result.Reason, Witness: result.Witness, CrossCheck: result.CrossCheck);

    [Fact]
    public void DispatcherBranches_AreIndependentOfTheNextQuery()
    {
        var good = ConfirmedConversion().Result;
        var sampled = new VerificationResult("forall_Double_v", "test.trulic", 1, 1, VerificationState.Failed,
            ConfirmedConversion().Replay.Detail.Replace("defect (non-representable conversion): ", "defect (non-representable conversion) at case 0: ", StringComparison.Ordinal)
                + ProofConjectureDispatcher.Z3RefusalMarker + DecimalConversionProof.UnknownDetail + ")",
            Reason: VerificationFailureReason.ProofDisproven, SampledCases: 1);
        AssertDispatcher(Dispatch(good), Source);
        AssertResult(Refusal, Source);
        AssertDispatcher(sampled, Source);
        AssertResult(good, Source);
        var rejectedStates = 0;
        foreach (var state in Enum.GetValues<VerificationState>())
        {
            if (state == VerificationState.Failed) continue;
            Rejected("dispatcher-state", () => AssertDispatcher(Dispatch(good) with { State = state }, Source));
            Rejected("dispatcher-state", () => AssertDispatcher(sampled with { State = state }, Source));
            rejectedStates += 2;
        }
        Assert.Equal(4, Enum.GetValues<VerificationState>().Length);
        Assert.Equal(6, rejectedStates);
        Rejected("dispatcher-state", () => AssertDispatcher(sampled with { State = (VerificationState)int.MaxValue }, Source));
        foreach (var count in new[] { -1, 0 }) Rejected("sample-count", () => AssertDispatcher(sampled with { SampledCases = count }, Source));
        Rejected("sample-reason", () => AssertDispatcher(sampled with { Reason = VerificationFailureReason.TimeoutInDischarge }, Source));
        Rejected("sample-payload", () => AssertDispatcher(sampled with { Witness = good.Witness }, Source));
        Rejected("sample-payload", () => AssertDispatcher(sampled with { CrossCheck = good.CrossCheck }, Source));
        Rejected("sample-defect", () => AssertDispatcher(sampled with { Message = "assertion fails" }, Source));
        foreach (var ordinal in new[] { "-1", "unknown", "" })
            Rejected("sample-case", () => AssertDispatcher(sampled with { Message = sampled.Message!.Replace("case 0:", "case " + ordinal + ":", StringComparison.Ordinal) }, Source));
        Rejected("sample-refusal", () => AssertDispatcher(sampled with { Message = sampled.Message!.Replace(DecimalConversionProof.UnknownDetail, "timeout", StringComparison.Ordinal) }, Source));
    }

    [Fact]
    public void EveryReplayReason_IsRejected_ExceptAbsentReason()
    {
        var good = ConfirmedConversion().Result;
        AssertResult(good, Source);
        var rejected = 0;
        foreach (var reason in Enum.GetValues<VerificationFailureReason>())
        {
            Rejected("replay-reason", () => AssertResult(good, Source, r => r with { Reason = reason }));
            rejected++;
        }
        Assert.Equal(Enum.GetValues<VerificationFailureReason>().Length, rejected);
    }

    [Fact]
    public void UnrelatedPayload_IsRejectedInBothBranches()
    {
        foreach (var result in new[] { Refusal, ConfirmedConversion().Result })
        {
            foreach (var changed in new[]
            {
                result with { RefusedAt = new SourceLocation(1, 1) },
                result with { ReachedExtern = "other" },
                result with { ProofEvidence = new(ProofEvidenceAvailability.Available, []) },
            }) Rejected("payload", () => AssertResult(changed, Source));
        }
    }
}
