using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Trulic.Verification.Internal;
using Trulic.Runtime.Internal;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using static Trulic.Verification.DecisionFingerprintBuilder;

namespace Trulic.Verification;

internal sealed record DecisionEvidence(string? Inputs, string? Observations, string? Strength, bool Sampled, bool Failed)
{
    // Only the subject's top-level calls describe the observation. Nested calls can change in an equivalent rewrite.
    internal static void Observe(VerificationResult result, CapturingRunContext context)
    {
        if (result is not { State: VerificationState.Verified, Calls: { } calls, Subject: { } span } ||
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

    // Generated records hide protected fields in display text. Digest their stored values before the assembly unloads.
    private static string Value(object? value, int depth = 0)
    {
        if (value is null) return Digest("absent");
        var type = value.GetType();
        if (type.Assembly.IsCollectible && depth < 64)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            var fields = type.GetFields(flags).OrderBy(f => f.Name, StringComparer.Ordinal)
                .Select(f => new { f.Name, Value = Value(f.GetValue(value), depth + 1) });
            return Digest(new { type.FullName, Fields = fields });
        }
        return Digest(new { type.FullName, Text = TrulicRender.DescribeNested(value) });
    }

    internal static DecisionEvidence? For(DecisionTarget target, IReadOnlyList<VerificationResult> results,
        IReadOnlySet<string>? landingFailures)
    {
        if (!IsSpecification(target.Owner)) return null;
        var rows = target.Owner.Kind == SyntaxKind.VerifyBlock
            ? target.Owner.ChildNodes(SyntaxKind.VerifyRow).ToArray() : History(target.Owner).ToArray();
        var inputs = new List<string>();
        var observations = new List<string>();
        var strength = new List<string>();
        var sampled = false;
        var failed = false;
        foreach (var row in rows)
        {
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
                sampled |= result.SampledCases.HasValue;
                inputs.Add(Digest(new { result.SampledCases, result.Sample?.Accepted }));
                observations.Add(Digest(result.State));
                strength.Add(result.SampledCases.HasValue ? "sample" : "proof");
                continue;
            }

            if (result.ReviewObservation is not { } observation) continue;
            inputs.Add(observation.Inputs);
            observations.Add(observation.Outputs);
            strength.Add("example");
        }
        return rows.Length == 0 || inputs.Count != rows.Length
            ? new(null, null, null, sampled, failed)
            : new(Digest(inputs), Digest(observations), Digest(strength), sampled, failed);
    }
}
