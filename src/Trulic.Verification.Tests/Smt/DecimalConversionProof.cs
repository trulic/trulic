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
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Xunit.Sdk;

namespace Trulic.Verification.Tests.Smt;

internal static class DecimalConversionProof
{
    internal const string UnknownDetail = "defect-freedom could not be established — the solver could not bound an intermediate to the Decimal range; bound the input with a `where` clause on the claim or a `check` precondition so `Verified` can promise defect-freedom (ADR-0009)";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    internal sealed class Violation(string dimension, string evidence) : XunitException(dimension + "\n" + evidence)
    {
        internal string Dimension { get; } = dimension;
    }

    /// <summary>The Decimal conversion contract from ADR-0009: exact unknown-definedness refusal, or a complete counterexample confirmed on the same fixture.</summary>
    internal static void AssertResult(ProofDischargeEngine.Result result, string source,
        Func<ConjectureSampler.ReplayResult, ConjectureSampler.ReplayResult>? observeReplay = null,
        Func<IReadOnlyDictionary<string, object>, IReadOnlyDictionary<string, object>>? observeInput = null)
    {
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        var function = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        var block = function.ForallBlocks[0];
        var analysis = ModuleAnalysis.Build(module);
        var names = block.Bindings.Select(b => b.Name).ToArray();
        var slots = block.Bindings.Select(b => (b.Name, ForallBindingTypes.Resolved(b, analysis.Typed)!));
        var (values, complete) = EquivalenceWitness.Values(slots, analysis, result.Witness);
        ConjectureSampler.ReplayResult? actual = null;
        ConjectureSampler.ReplayResult? observed = null;
        var observedValues = values is null || observeInput is null ? values : observeInput(values);

        string Evidence() => JsonSerializer.Serialize(new { source, result, errors, names, values, observedValues, complete, actual, observed }, Json);
        void Require(bool holds, string dimension)
        {
            if (!holds) throw new Violation(dimension, Evidence());
        }

        Require(errors.Length == 0, "fixture");
        if (result.Outcome == ProofDischargeEngine.Outcome.Failed && complete && values is not null)
            actual = ConjectureSampler.Replay(block, function, analysis, values);
        Require(result.Outcome is ProofDischargeEngine.Outcome.Refused or ProofDischargeEngine.Outcome.Failed, "outcome");
        Require(result.RefusedAt is null && result.ReachedExtern is null && result.ProofEvidence is null, "payload");
        if (result.Outcome == ProofDischargeEngine.Outcome.Refused)
        {
            Require(result.Reason == VerificationFailureReason.DefectFreedomUnproven, "reason");
            Require(result.Detail == UnknownDetail, "refusal-detail");
            Require(result.Witness is null, "refusal-witness");
            Require(result.CrossCheck is null, "refusal-crosscheck");
            return;
        }

        Require(result.Reason == VerificationFailureReason.ProofDisproven, "reason");
        var witness = result.Witness;
        Require(witness is { Kind: WitnessKind.Shape, Fields: not null, PrimitiveValue: null, VariantName: null, Elements: null }, "witness-shape");
        var fields = witness!.Fields!;
        Require(fields.Keys.Order(StringComparer.Ordinal).SequenceEqual(names.Order(StringComparer.Ordinal)), "witness-names");
        Require(fields.Values.All(v => v is { Kind: WitnessKind.Primitive, PrimitiveValue: not null, VariantName: null, Fields: null, Elements: null }), "witness-value");
        Require(complete && values is not null, "witness-build");
        Require(observedValues is not null && observedValues.Keys.Order(StringComparer.Ordinal).SequenceEqual(names.Order(StringComparer.Ordinal)), "witness-input");
        try
        {
            Require(names.All(n => RoundingTieGridTests.Q.Parse(fields[n].PrimitiveValue!).Equals(
                RoundingTieGridTests.Q.Parse(FormattableString.Invariant($"{observedValues![n]}")))), "witness-input");
        }
        catch (XunitException failure) when (failure is not Violation)
        {
            throw new Violation("witness-input", Evidence() + "\n" + failure.Message);
        }
        var shown = string.Join(", ", names.Order(StringComparer.Ordinal).Select(n => $"{n} = {fields[n].PrimitiveValue}"));
        Require(result.Detail == $"non-representable conversion is reachable — counter-example: {shown}", "failure-detail");

        // Contract tests can corrupt the observation after the actual fixture has run.
        observed = observeReplay is null ? actual : observeReplay(actual!.Value);
        Require(observed is { Kind: ConjectureSampler.ReplayKind.Falsified }, "replay-kind");
        var replay = observed.GetValueOrDefault();
        Require(replay.Reason is null, "replay-reason");
        Require(replay.Detail.StartsWith("defect (non-representable conversion): ", StringComparison.Ordinal), "replay-defect");
        var input = string.Join(", ", names.Select(n => FormattableString.Invariant($"{n} = {values![n]}")));
        Require(replay.Detail.EndsWith("; " + input, StringComparison.Ordinal), "replay-input");
        Require(observed == actual, "replay-evidence");
        Require(result.CrossCheck is not null, "crosscheck");
        var check = result.CrossCheck!;
        Require(check.Kind == CrossCheckKind.Confirmed, "crosscheck-kind");
        Require(check.Cases == 1, "crosscheck-count");
        Require(check.Detail == "Z3's counterexample fails when run: " + actual!.Value.Detail, "crosscheck-detail");
        try { ReachableDefect.IsFailedByZ3(result, DefectKind.NonRepresentableConversion); }
        catch (XunitException failure) { throw new Violation("reachable-defect", Evidence() + "\n" + failure.Message); }
    }

    internal static void AssertDispatcher(VerificationResult result, string source)
    {
        void Require(bool holds, string dimension)
        {
            if (!holds) throw new Violation(dimension, JsonSerializer.Serialize(new { source, result }, Json));
        }
        Require(result.State == VerificationState.Failed, "dispatcher-state");
        if (result.SampledCases is { } cases)
        {
            Require(cases > 0, "sample-count");
            Require(result.Reason == VerificationFailureReason.ProofDisproven, "sample-reason");
            Require(result.Witness is null && result.CrossCheck is null, "sample-payload");
            const string prefix = "defect (non-representable conversion) at case ";
            Require(result.Message?.StartsWith(prefix, StringComparison.Ordinal) == true, "sample-defect");
            var colon = result.Message!.IndexOf(": ", prefix.Length, StringComparison.Ordinal);
            Require(colon >= prefix.Length && int.TryParse(result.Message.AsSpan(prefix.Length, colon - prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out _), "sample-case");
            Require(result.Message!.EndsWith(ProofConjectureDispatcher.Z3RefusalMarker + UnknownDetail + ")", StringComparison.Ordinal), "sample-refusal");
            return;
        }
        AssertResult(new(ProofDischargeEngine.Outcome.Failed, result.Message, null,
            Reason: result.Reason, Witness: result.Witness, CrossCheck: result.CrossCheck), source);
        ReachableDefect.IsFailedByZ3(result, DefectKind.NonRepresentableConversion);
    }
}
