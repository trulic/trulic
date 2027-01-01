using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using Trulic.Runtime;
using Trulic.Runtime.Internal;
using Trulic.Verification.Internal;
using static Trulic.Verification.DecisionFingerprintBuilder;

namespace Trulic.Verification;

internal sealed record RowEvidence(string Inputs, string Observations, string Strength);

internal sealed record DecisionEvidence(RowEvidence?[] Rows, bool Sampled, bool Failed, string? Counterexample)
{
    /// <summary>The worst result of the rows, and the result of each row.</summary>
    internal ClaimResult Result { get; private init; } = new ClaimResult.NoResult();
    internal (ClaimResult Result, VerificationResult? Run)[] Runs { get; private init; } = [];

    internal bool Complete => Rows.Length != 0 && Rows.All(row => row is not null);

    // Only the subject's top-level calls describe the observation. Nested calls can change in an equivalent rewrite.
    internal static void Observe(VerificationResult result, CapturingRunContext context)
    {
        if (result.State != VerificationState.Verified) return;
        try { ObserveSubject(result, context); }
        catch (ObservationTooDeepException) { result.ReviewObservation = null; }
    }

    private static void ObserveSubject(VerificationResult result, CapturingRunContext context)
    {
        if (context.AliasResult is { } alias)
        {
            result.ReviewObservation = new(Value(context.AliasArgument), Digest(new { alias.Rejection, Result = Value(alias.Value) }));
            return;
        }
        if (result is not { Calls: { } calls, Subject: { } span } ||
            span.From < 0 || span.From >= span.To || span.To > calls.Count) return;
        var roots = Enumerable.Range(span.From, span.To - span.From).Where(i => calls[i].Parent < 0).ToArray();
        if (roots.Length == 0 || roots.Any(i => calls[i].Exit is null)) return;
        var inputs = roots.Select(i => new
        {
            Arguments = context.ArgumentsAt(i).Select(a => Value(a)),
            Capabilities = calls[i].Capabilities.Select(c => new { c.Name, Value = Value(context.CapabilityAt(i, c.Name)) }),
        });
        // A call's rejection type names the generated assembly, which differs in each process. The value states the type.
        var outputs = roots.Select(i => new { calls[i].Exit, Result = Value(context.ResultAt(i)) });
        result.ReviewObservation = new(Digest(inputs), Digest(new { Values = outputs, result.Deliveries, result.FlowTrace }));
    }

    private sealed class ObservationTooDeepException : Exception;

    private static string TypeName(Type type) => type.IsGenericType
        ? type.GetGenericTypeDefinition().FullName + "<" + string.Join(",", type.GetGenericArguments().Select(TypeName)) + ">"
        : type.FullName ?? type.Name;

    private enum Observation { Approval, Scenario, ReplayInput, ReplayOutput }

    internal static string ScenarioValue(object? value) => Value(value, Observation.Scenario);

    internal static string ReplayInputIdentity(object? value) => Value(value, Observation.ReplayInput);

    internal static string ReplayIdentity(object? value) => Value(value, Observation.ReplayOutput);

    // Generated records hide protected fields in display text. Digest their stored values before the assembly unloads.
    private static string Value(object? value, Observation observation = Observation.Approval, int depth = 0)
    {
        if (value is null) return Digest("absent");
        var type = value.GetType();
        if (depth >= 64) throw new ObservationTooDeepException();
        var replay = observation is Observation.ReplayInput or Observation.ReplayOutput;
        string Nested(object? item) => Value(item, observation, depth + 1);
        IEnumerable<KeyValuePair<string, string>> Fields(IReadOnlyList<string> names, object?[] fields) =>
            names.Select((name, i) => new KeyValuePair<string, string>(name, Nested(fields[i]))).OrderBy(f => f.Key, StringComparer.Ordinal);
        // An authored 20.010 answers a question about 20.01. Approval still records the original representation.
        if (observation != Observation.Approval && value is decimal amount) return Digest(Rational.FromDecimal(amount).ToString());
        switch (value)
        {
            // Replay compares named fields across declarations. Approval fingerprints keep the original layout.
            case EvaluatedRecord record when replay:
                return Digest(new { record.Declaration, Fields = Fields(record.FieldNames, record.Values) });
            case EvaluatedCase variant when replay:
                return Digest(new { variant.Owner, variant.CaseName, Fields = Fields(variant.FieldNames, variant.Values) });
            case EvaluatedTypeUnion { CaseType: null } union when replay:
                return Nested(union.Value);
            case EvaluatedRejectionUnion rejection when replay:
                return Nested(rejection.Kind);
            case EvaluatedEnum member when replay:
                return Digest(new { member.Declaration, member.Member });
            case EvaluatedAlias alias when replay:
                return Nested(alias.Value);
            case EvaluatedRecord record:
                return Digest(new { record.Declaration, record.FieldNames, Fields = record.Values.Select(Nested) });
            case EvaluatedCase variant:
                return Digest(new { variant.Owner, variant.CaseName, variant.FieldNames, Fields = variant.Values.Select(Nested) });
            case EvaluatedAlias alias:
                return Digest(new { alias.Declaration, Held = Nested(alias.Value) });
            case EvaluatedTypeUnion union:
                return Digest(new { union.Declaration, union.CaseTag, Held = Nested(union.Value) });
            case EvaluatedRejectionUnion rejection:
                return Digest(new { rejection.Union, Held = Nested(rejection.Kind) });
            case EvaluatedTransitionRejection transition:
                return Digest(new { transition.Command, State = Nested(transition.State), Error = Nested(transition.RejectedError) });
            case EvaluatedInlineRejection error:
                return Digest(new { error.Owner, error.Variant, error.Message });
            case EvaluatedEnum member:
                return Digest(new { member.Declaration, member.Member, member.Value });
        }
        var name = TypeName(type);
        var generic = type.IsGenericType ? type.GetGenericTypeDefinition() : null;
        if (value is IEnumerable items && (generic == typeof(TrulicList<>) || generic == typeof(TrulicSet<>) || generic == typeof(TrulicMap<,>)))
        {
            var elements = items.Cast<object?>().Select(Nested);
            // A change to case order must replay the same members. The returned order remains observable.
            if (observation == Observation.ReplayInput && generic == typeof(TrulicSet<>))
                elements = elements.Order(StringComparer.Ordinal);
            return Digest(new { name, Elements = elements });
        }
        if (generic == typeof(DomainOutcome<>))
            return Digest(new
            {
                name,
                Result = Nested(type.GetProperty("Result")!.GetValue(value)),
                Intents = ((IEnumerable)type.GetProperty("Intents")!.GetValue(value)!).Cast<object?>().Select(Nested),
            });
        if (type.Assembly.IsCollectible || generic == typeof(Option<>) || generic == typeof(Result<,>) ||
            generic == typeof(KeyValuePair<,>) || generic == typeof(TransitionRejection<,>.NotAllowed) ||
            generic == typeof(TransitionRejection<,>.Rejected))
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            var fields = type.GetFields(flags).OrderBy(f => f.Name, StringComparer.Ordinal)
                .Select(f => new { f.Name, Value = Nested(f.GetValue(value)) });
            return Digest(new { name, Fields = fields });
        }
        return Digest(new { name, Text = TrulicRender.DescribeNested(value) });
    }

    internal static bool Marked(BoundForall claim) => claim.Syntax.ChildNode(SyntaxKind.DecisionGroup) is not null ||
        claim.Rows.Any(row => row.Syntax.ChildNode(SyntaxKind.DecisionGroup) is not null);

    internal sealed class Samples(int rows)
    {
        private bool _truncated;
        private string? _arguments;
        private string? _output;
        private readonly bool[] _incomplete = new bool[rows];
        internal SampleObservation?[] Observations { get; } = new SampleObservation?[rows];

        internal void Begin() => (_arguments, _output, _truncated) = (null, null, false);

        internal void Observe(object?[] arguments, object? output)
        {
            try
            {
                _arguments = Digest(arguments.Select(a => Value(a)));
                _output = Value(output);
            }
            catch (ObservationTooDeepException) { _truncated = true; }
        }

        internal void Accept(int row, object?[] values, object? outcome)
        {
            if (_incomplete[row]) return;
            try
            {
                if (_truncated) throw new ObservationTooDeepException();
                var previous = Observations[row];
                Observations[row] = new(
                    Digest(new { previous?.Inputs, Binders = values.Select(v => Value(v)), Arguments = _arguments }),
                    Digest(new { previous?.Outputs, Result = _output ?? Value(outcome) }));
            }
            catch (ObservationTooDeepException)
            {
                Observations[row] = null;
                _incomplete[row] = true;
            }
        }
    }

    internal static DecisionEvidence? For(DecisionTarget target, bool restricted, IReadOnlyList<VerificationResult> results,
        IReadOnlySet<string>? landingFailures, DecisionExamples examples, AnalysisResult analysis)
    {
        if (!IsSpecification(target.Owner)) return null;
        if (target.Owner.Kind == SyntaxKind.ExampleBlock)
        {
            var module = analysis.Hir.First(m => m.Name == target.Module);
            var at = SyntaxView.Of(target.Owner)?.Location ?? target.Owner.Location;
            var dynamicValue = ManifestSurface.ValueJudgements(module).Any(j => j.ExampleName is not null && j.At == at);
            var evaluated = results.SingleOrDefault(r => r.TargetFunction == target.Module + "." + target.Declaration &&
                r.Line == at.Line && r.Column == at.Column && VerifyEntryNaming.IsValueJudgement(r.EntryName));
            var success = !dynamicValue || evaluated?.State == VerificationState.Verified;
            var fault = evaluated is { State: not VerificationState.Verified };
            return new([success ? new RowEvidence(Digest("example"), Digest("valid"), "example") : null], false, fault, null)
            {
                Result = success ? new ClaimResult.Verified() : fault ? new ClaimResult.Failed() : new ClaimResult.NoResult(),
            };
        }
        var rows = DecisionExamples.Rows(target.Owner).ToArray();
        var evidence = new RowEvidence?[rows.Length];
        VerificationState? worst = null;
        var runs = new (ClaimResult Result, VerificationResult? Run)[rows.Length];
        var missing = rows.Length == 0;
        var landed = false;
        var sampled = false;
        var failed = false;
        string? counterexample = null;
        for (var index = 0; index < rows.Length; index++)
        {
            var row = rows[index];
            var claim = row.FirstAncestor(SyntaxKind.VerifyForallBlock) ?? row;
            var location = SyntaxView.Of(claim)?.Location ?? claim.Location;
            var matches = results.Where(r => r.Line == location.Line && r.Column == location.Column &&
                r.Claim == ModuleVcClaim.None && VerificationStatePolicy.IsForall(r) == (claim.Kind == SyntaxKind.VerifyForallBlock) &&
                CheckOwners.DeclarationTarget(r.TargetFunction) == target.Module + "." + target.Declaration).ToArray();
            var landing = matches.Any(r => landingFailures?.Contains(VerifyRun.ClaimKey(r.TargetFunction, r.EntryName)) == true);
            landed |= landing;
            failed |= landing || matches.Any(m => m.State == VerificationState.Failed);
            var run = matches.Length == 1 ? matches[0] : null;
            runs[index] = (landing ? new ClaimResult.Failed() : run is null ? new ClaimResult.NoResult()
                : VerificationStatePolicy.IsForall(run) ? DocClaimStatusMap.ForallResult(run.State, run.SampledCases)
                : DocClaimStatusMap.RowResult(run.State), run);
            if (run is not null) worst = worst is { } other ? DocClaimStatusMap.Worse(other, run.State) : run.State;
            missing |= run is null;
            if (landing) continue;
            if (matches.Length != 1 || matches[0].State != VerificationState.Verified) continue;
            var result = matches[0];
            if (VerificationStatePolicy.IsForall(result))
            {
                if (result.SampledCases is <= 0) continue;
                if (result.SampledCases is null)
                {
                    evidence[index] = new(Digest("universal"), Digest(result.State), "proof");
                    continue;
                }
                sampled = true;
                if (result.Sample?.ReviewCounterexample is { } detail)
                {
                    failed = true;
                    counterexample = restricted ||
                        examples.Hides(target.Module, location, detail, generated: true)
                        ? "The review sample found a counterexample."
                        : $"The review sample failed ({detail}).";
                    continue;
                }
                var assertions = claim.ChildNodes(SyntaxKind.VerifyRow).ToArray();
                if (result.Sample?.Observations is not { } samples || samples.Length != assertions.Length || samples.Length == 0)
                    continue;
                var selected = row == claim ? samples : samples.Where((_, i) => assertions[i] == row).ToArray();
                if (selected.Length == 0 || selected.Any(s => s is null)) continue;
                evidence[index] = new(Digest(selected.Select(s => s!.Inputs)), Digest(selected.Select(s => s!.Outputs)), "sample");
                continue;
            }

            if (result.ReviewObservation is not { } observation) continue;
            evidence[index] = new(observation.Inputs, observation.Outputs, "example");
        }
        return new(evidence, sampled, failed, counterexample)
        {
            Result = landed || worst == VerificationState.Failed ? new ClaimResult.Failed()
                : missing || worst is not { } state ? new ClaimResult.NoResult()
                : runs.Length == 1 ? runs[0].Result : DocClaimStatusMap.RowResult(state),
            Runs = runs,
        };
    }
}
