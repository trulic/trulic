using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using static Trulic.Verification.DecisionFingerprintBuilder;

namespace Trulic.Verification;

internal sealed record DecisionEvidence(string? Inputs, string? Observations, string? Strength, bool Sampled, bool Failed)
{
    internal static DecisionEvidence? For(DecisionTarget target, IReadOnlyList<VerificationResult> results)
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
            failed |= matches.Any(m => m.State == VerificationState.Failed);
            if (matches.Length != 1 || matches[0].State != VerificationState.Verified) continue;
            var result = matches[0];
            if (VerificationStatePolicy.IsForall(result))
            {
                if (result.SampledCases is <= 0) continue;
                sampled |= result.SampledCases.HasValue;
                inputs.Add(Digest(result.SampledCases));
                observations.Add(Digest(result.State));
                strength.Add(result.SampledCases.HasValue ? "sample" : "proof");
                continue;
            }

            // Nested calls describe how the result was computed. Keep only the subject and its history steps.
            if (result.Calls is not { } calls || result.Subject is not { } span ||
                span.From < 0 || span.To > calls.Count || span.From >= span.To) continue;
            var subjects = calls.Take(span.To).Where((c, i) => c.Parent < 0 &&
                (i >= span.From || c.Function.StartsWith(result.TargetFunction + ".", StringComparison.Ordinal))).ToList();
            if (subjects.Count == 0 || subjects.Any(c => c.Exit is null)) continue;
            inputs.Add(Digest(subjects.Select(s => new { s.Arguments, s.Capabilities })));
            observations.Add(Digest(new { Values = subjects.Select(s => new { s.Exit, s.Result, s.RejectionType }),
                result.Deliveries, result.FlowTrace }));
            strength.Add("example");
        }
        return rows.Length == 0 || inputs.Count != rows.Length
            ? new(null, null, null, sampled, failed)
            : new(Digest(inputs), Digest(observations), Digest(strength), sampled, failed);
    }
}
