using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification;

public static class DocTrustEntries
{
    public static IReadOnlyList<ModuleTrustEntry> FromRun(
        IReadOnlyList<ParsedModule> modules, IReadOnlyList<VerificationResult> results)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(results);

        var byTarget = results.ToLookup(r => r.TargetFunction, StringComparer.Ordinal);
        var entries = new List<ModuleTrustEntry>();
        foreach (var module in HirBinder.Bind(modules))
        {
            var owners = module.DeclarationsOf<BoundFunctionDecl>()
                .Select(f => (Owner: f.Name, Blocks: f.Forall))
                .Concat(module.Declarations
                    .Select(decl => decl switch
                    {
                        BoundRecordDecl { Transitions: { } transitions } => (Owner: decl.Name, Blocks: transitions.Forall),
                        BoundUnionDecl { Transitions: { } transitions } => (Owner: decl.Name, Blocks: transitions.Forall),
                        _ => default,
                    })
                    .Where(item => item.Owner is not null));
            foreach (var (owner, blocks) in owners)
            {
                var rows = byTarget[module.Name + "." + owner].ToList();
                foreach (var claim in blocks)
                {
                    var row = rows.FirstOrDefault(r => VerificationStatePolicy.IsForall(r)
                        && r.Line == claim.Location.Line && r.Column == claim.Location.Column);
                    if (row is null) continue;
                    if (row.State == VerificationState.Refused)
                        entries.Add(new ModuleTrustEntry(module.Name, new TrustEntry(
                            TrustKind.Refused, owner, claim.Name, row.Message ?? "no reason recorded")));
                    else if (row.State == VerificationState.Verified && row.SampledCases is { } cases)
                        entries.Add(new ModuleTrustEntry(module.Name, new TrustEntry(
                            TrustKind.Sampled, owner, claim.Name, SampledReason(row, cases))));
                }
            }
        }
        return entries;
    }

    private static string SampledReason(VerificationResult row, int cases)
    {
        var held = $"held on {cases} sampled case(s)";
        var refusal = row.SolverRefusal ?? ProofConjectureDispatcher.ExtractLegacyRefusal(row.Message);
        return refusal is null ? held : $"{held}; Z3 refused to prove it: {refusal}";
    }

    internal static IReadOnlyList<ModuleTrustEntry> UnresolvedComparisons(
        IReadOnlyList<ParsedModule> modules, IReadOnlyDictionary<string, MutationRatchet.Entry> evidence)
    {
        var entries = new List<ModuleTrustEntry>();
        var redaction = new DocMutationRedaction(modules);
        foreach (var variant in evidence.Values.SelectMany(entry => entry.Variants ?? [])
            .Where(variant => variant.Verdict == DocMutationVerdict.Indistinguishable
                && variant.Equivalence == DocEquivalenceVerdict.Refused && variant.Sampling is not null)
            .Select(redaction.Shown))
        {
            var module = modules.Where(module => variant.Subject.StartsWith(module.Name + ".", StringComparison.Ordinal))
                .OrderByDescending(module => module.Name.Length).First();
            entries.Add(new ModuleTrustEntry(module.Name, new TrustEntry(TrustKind.UnresolvedComparison,
                variant.Subject[(module.Name.Length + 1)..], $"{variant.Op} {variant.Edit} #{variant.Occurrence}",
                variant.Sampling is { } sample ? $"{variant.Cause}; {sample.Summary}" : variant.Cause)
                { Mutation = variant }));
        }
        return entries;
    }

}
