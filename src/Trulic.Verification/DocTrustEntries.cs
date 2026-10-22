using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;

namespace Trulic.Verification;

/// <summary>
/// The trust entries only a build knows (#1047): the forall claims that were
/// refused or only sampled, read from the run's results, and the mutation
/// survivors the baseline accepts (#776). The doc emitters add the entries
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
            foreach (var function in module.Declarations.OfType<FunctionDecl>())
            {
                var rows = byTarget[module.Name + "." + function.Name].ToList();
                foreach (var claim in function.ForallBlocks)
                {
                    var row = rows.FirstOrDefault(r => r.EntryName.StartsWith("forall_", StringComparison.Ordinal)
                        && r.Line == claim.Location.Line && r.Column == claim.Location.Column);
                    if (row is null) continue;
                    if (row.State == VerificationState.Refused)
                        entries.Add(new ModuleTrustEntry(module.Name, new TrustEntry(
                            TrustKind.Refused, function.Name, claim.Name, row.Message ?? "no reason recorded")));
                    else if (row.State == VerificationState.Verified && row.SampledCases is { } cases)
                        entries.Add(new ModuleTrustEntry(module.Name, new TrustEntry(
                            TrustKind.Sampled, function.Name, claim.Name, SampledReason(row.Message, cases))));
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

    /// <summary>
    /// One <see cref="TrustKind.AcceptedSurvivor"/> entry per acceptance in
    /// the baseline text <paramref name="baselineJson"/> whose declaration is
    /// in <paramref name="modules"/>. A missing or unreadable baseline has
    /// none: the mutation step reports that file itself.
    /// </summary>
    public static IReadOnlyList<ModuleTrustEntry> AcceptedSurvivors(
        IReadOnlyList<ModuleDecl> modules, string? baselineJson)
    {
        ArgumentNullException.ThrowIfNull(modules);
        if (baselineJson is null) return [];
        var (stored, _) = MutationRatchet.Read(baselineJson);
        if (stored is null) return [];
        return AcceptedSurvivors(modules, stored
            .Where(p => p.Value.Accepted is not null)
            .SelectMany(p => p.Value.Accepted!.Select(a => (p.Key, a))));
    }

    /// <summary>
    /// One <see cref="TrustKind.AcceptedSurvivor"/> entry per acceptance in
    /// <paramref name="accepted"/> whose declaration is in
    /// <paramref name="modules"/>: the acceptances the build's mutation step
    /// honoured, so the docs agree with the verdict of the same build.
    /// </summary>
    internal static IReadOnlyList<ModuleTrustEntry> AcceptedSurvivors(
        IReadOnlyList<ModuleDecl> modules,
        IEnumerable<(string Target, MutationRatchet.Acceptance Acceptance)> accepted)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(accepted);
        var owners = new Dictionary<string, (string Module, string Declaration)>(StringComparer.Ordinal);
        foreach (var module in modules)
            foreach (var name in module.Declarations.Select(DeclarationName).OfType<string>())
                owners[module.Name + "." + name] = (module.Name, name);

        var entries = new List<ModuleTrustEntry>();
        foreach (var (target, acceptance) in accepted)
        {
            if (!owners.TryGetValue(target, out var owner)) continue;
            entries.Add(new ModuleTrustEntry(owner.Module, new TrustEntry(
                TrustKind.AcceptedSurvivor,
                owner.Declaration,
                $"{acceptance.Op} {acceptance.Edit} #{acceptance.Occurrence}",
                acceptance.Reason)));
        }
        return entries;
    }

    private static string? DeclarationName(AstNode declaration) => declaration switch
    {
        FunctionDecl f => f.Name,
        TypeAliasDecl a => a.Name,
        ShapeDecl s => s.Name,
        EntityDecl e => e.Name,
        ProjectionDecl p => p.Name,
        UnionDecl u => u.Name,
        ErrorDecl e => e.Name,
        EnumDecl e => e.Name,
        TraitDecl t => t.Name,
        _ => null,
    };
}
