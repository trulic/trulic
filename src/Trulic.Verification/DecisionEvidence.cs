using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Trulic.Compiler.Analysis;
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
    internal IReadOnlySet<string>? ExampleReferences { get; init; }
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
            result.ReviewObservation = (Value(context.AliasArgument), Digest(new { alias.Rejection, Result = Value(alias.Value) }));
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
        var outputs = roots.Select(i => new { calls[i].Exit, Result = Value(context.ResultAt(i)), calls[i].RejectionType });
        result.ReviewObservation = (Digest(inputs), Digest(new { Values = outputs, result.Deliveries, result.FlowTrace }));
    }

    private sealed class ObservationTooDeepException : Exception;

    private static string TypeName(Type type) => type.IsGenericType
        ? type.GetGenericTypeDefinition().FullName + "<" + string.Join(",", type.GetGenericArguments().Select(TypeName)) + ">"
        : type.FullName ?? type.Name;

    // Generated records hide protected fields in display text. Digest their stored values before the assembly unloads.
    private static string Value(object? value, int depth = 0)
    {
        if (value is null) return Digest("absent");
        var type = value.GetType();
        if (depth >= 64) throw new ObservationTooDeepException();
        string Nested(object? item) => Value(item, depth + 1);
        switch (value)
        {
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
        if (value is IEnumerable items && (generic == typeof(TrulicList<>) || generic == typeof(TrulicMap<,>)))
            return Digest(new { name, Elements = items.Cast<object?>().Select(item => Value(item, depth + 1)) });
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
                .Select(f => new { f.Name, Value = Value(f.GetValue(value), depth + 1) });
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
        IReadOnlySet<string>? landingFailures, Lazy<Trulic.Compiler.Docs.DocDiagnosticRedaction> redaction, AnalysisResult analysis,
        Lazy<IReadOnlyDictionary<string, ulong>> hashes)
    {
        if (!IsSpecification(target.Owner)) return null;
        if (target.Owner.Kind == SyntaxKind.ExampleBlock)
        {
            var module = analysis.Hir.First(m => m.Name == target.Module);
            var example = module.Declarations.OfType<BoundRecordDecl>().SelectMany(r => r.Examples)
                .FirstOrDefault(e => e.Syntax == target.Owner);
            if (example is null) return new([null], false, false, null);
            var fingerprint = LogicHasher.ExampleJudgementHash(example, target.Module + "." + target.Declaration,
                module.Analysis, hashes.Value, out _, out var references, out _, includeNestedReferences: true);
            var at = example.Location;
            var dynamicValue = ManifestSurface.ValueJudgements(module).Any(j => j.ExampleName is not null && j.At == at);
            var evaluated = results.SingleOrDefault(r => r.TargetFunction == target.Module + "." + target.Declaration &&
                r.Line == at.Line && r.Column == at.Column && VerifyEntryNaming.IsValueJudgement(r.EntryName));
            var success = !dynamicValue || evaluated?.State == VerificationState.Verified;
            return new([success ? new RowEvidence(Digest("example"), Digest(fingerprint), "example") : null],
                false, evaluated is { State: not VerificationState.Verified }, null) { ExampleReferences = references };
        }
        var rows = target.Owner.Kind == SyntaxKind.VerifyBlock
            ? target.Owner.ChildNodes(SyntaxKind.VerifyRow).ToArray() : History(target.Owner).ToArray();
        var evidence = new RowEvidence?[rows.Length];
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
            failed |= landing || matches.Any(m => m.State == VerificationState.Failed);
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
                        redaction.Value.ProtectsResult(target.Module, location, detail, null, null, generated: true)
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
        return new(evidence, sampled, failed, counterexample);
    }
}
