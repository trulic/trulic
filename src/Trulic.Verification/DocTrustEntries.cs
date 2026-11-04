using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;

namespace Trulic.Verification;

/// <summary>
/// The trust entries only a build knows (#1047): the forall claims that were
/// refused or only sampled, read from the run's results, and the mutation
/// equivalences established by sampling. The doc emitters add the entries
/// that follow from the source alone (<see cref="TrustReport"/>).
/// </summary>
public static class DocTrustEntries
{
    /// <summary>
    /// One <see cref="TrustKind.Refused"/> or <see cref="TrustKind.Sampled"/>
    /// entry per function forall claim whose row says so.
    /// </summary>
    public static IReadOnlyList<ModuleTrustEntry> FromRun(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<VerificationResult> results)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(results);

        var byTarget = results.ToLookup(r => r.TargetFunction, StringComparer.Ordinal);
        var entries = new List<ModuleTrustEntry>();
        foreach (var module in modules)
        {
            // A function's claims, and a transitions block's (#744), which
            // file under the host.
            var owners = module.Declarations.OfType<FunctionDecl>()
                .Select(f => (Owner: f.Name, Blocks: f.ForallBlocks))
                .Concat(TransitionClaims.Blocks(module).Select(t => (Owner: t.Host, Blocks: t.Transitions.ForallBlocks)));
            foreach (var (owner, blocks) in owners)
            {
                var rows = byTarget[module.Name + "." + owner].ToList();
                foreach (var claim in blocks)
                {
                    var row = rows.FirstOrDefault(r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal)
                        && r.Line == claim.Location.Line && r.Column == claim.Location.Column);
                    if (row is null) continue;
                    if (row.State == VerificationState.Refused)
                        entries.Add(new ModuleTrustEntry(module.Name, new TrustEntry(
                            TrustKind.Refused, owner, claim.Name, row.Message ?? "no reason recorded")));
                    else if (row.State == VerificationState.Verified && row.SampledCases is { } cases)
                        entries.Add(new ModuleTrustEntry(module.Name, new TrustEntry(
                            TrustKind.Sampled, owner, claim.Name, SampledReason(row.Message, cases))));
                }
            }
        }
        return entries;
    }

    /// <summary>The sample count, and Z3's refusal when the row carries it.</summary>
    private static string SampledReason(string? message, int cases)
    {
        var held = $"held on {cases} sampled case(s)";
        if (message is null) return held;
        var at = message.IndexOf(ProofConjectureDispatcher.Z3RefusalMarker, StringComparison.Ordinal);
        if (at < 0) return held;
        var refusal = message[(at + ProofConjectureDispatcher.Z3RefusalMarker.Length)..];
        // The marker opens a parenthesis the message closes once.
        if (refusal.EndsWith(')')) refusal = refusal[..^1];
        return $"{held}; Z3 refused to prove it: {refusal}";
    }

    internal static IReadOnlyList<ModuleTrustEntry> SampledEquivalences(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyDictionary<string, MutationRatchet.Entry> evidence)
    {
        var entries = new List<ModuleTrustEntry>();
        foreach (var variant in evidence.Values.SelectMany(entry => entry.Variants ?? [])
            .Where(variant => variant.Verdict == DocMutationVerdict.EquivalentBySampling))
        {
            var module = modules.Where(module => variant.Subject.StartsWith(module.Name + ".", StringComparison.Ordinal))
                .OrderByDescending(module => module.Name.Length).First();
            entries.Add(new ModuleTrustEntry(module.Name, new TrustEntry(TrustKind.SampledEquivalence,
                variant.Subject[(module.Name.Length + 1)..], $"{variant.Op} {variant.Edit} #{variant.Occurrence}",
                variant.Sampling is { } sample ? $"{variant.Cause}; {sample.Summary}" : variant.Cause)
                { Mutation = variant }));
        }
        return entries;
    }

    private static string? DeclarationName(AstNode declaration) => declaration switch
    {
        FunctionDecl f => f.Name,
        TypeAliasDecl a => a.Name,
        ShapeDecl s => s.Name,
        EntityDecl e => e.Name,
        UnionDecl u => u.Name,
        ErrorDecl e => e.Name,
        EnumDecl e => e.Name,
        TraitDecl t => t.Name,
        _ => null,
    };
}
