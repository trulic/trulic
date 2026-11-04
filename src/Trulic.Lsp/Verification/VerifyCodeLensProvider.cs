using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Runtime.Verification;
using Trulic.Verification;

namespace Trulic.Lsp.Verification;

/// <summary>
/// One CodeLens row for a declaration's verification obligation summary.
/// <see cref="Title"/> follows ADR-0004's short state-word form:
/// <c>verified</c>, <c>1 failed</c>, <c>running…</c>,
/// <c>verified · 1 proof refused</c>, etc.
/// </summary>
/// <param name="FunctionName">Name of the declaration the CodeLens sits above.</param>
/// <param name="Line">1-based line of the function declaration.</param>
/// <param name="Column">1-based column of the function declaration.</param>
/// <param name="Title">Short state-word summary rendered to the user.</param>
/// <param name="TargetFunction">The exact outcome owner passed to the details command.</param>
public sealed record VerifyCodeLens(
    string FunctionName,
    int Line,
    int Column,
    string Title,
    string TargetFunction);

/// <summary>
/// Produces verification CodeLens entries per ADR-0004 §CodeLens text.
/// The decision tree:
/// <list type="number">
///   <item>If any entry on the function is failed → <c>"N failed"</c>
///   (with extra qualifiers for mixed states).</item>
///   <item>Else if any entry is unverified → <c>"N unverified"</c>.</item>
///   <item>Else if any entry is refused → <c>"verified · N refused"</c>.</item>
///   <item>Else if any entry has no result yet → <c>"running…"</c>.</item>
///   <item>Otherwise → <c>"verified"</c>.</item>
/// </list>
/// </summary>
public static class VerifyCodeLensProvider
{
    /// <summary>
    /// Produce the CodeLens entries for every declaration in <paramref name="module"/>
    /// that has at least one verify block, with or without <c>forall</c>. Declarations
    /// with no obligations get no CodeLens — the user has nothing to glance at.
    /// </summary>
    public static IReadOnlyList<VerifyCodeLens> GetCodeLenses(
        ModuleDecl module,
        string sourceFile,
        VerificationStateStore store)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(sourceFile);
        ArgumentNullException.ThrowIfNull(store);

        var lenses = new List<VerifyCodeLens>();
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl fn when fn.VerifyBlocks.Count > 0
                    || fn.ForallBlocks.Count > 0:
                    lenses.Add(new VerifyCodeLens(
                        fn.Name, fn.Location.Line, fn.Location.Column,
                        BuildTitle(fn, sourceFile, store), module.Name + "." + fn.Name));
                    break;
                case TypeAliasDecl alias when alias.VerifyBlocks.Count > 0:
                    lenses.Add(new VerifyCodeLens(
                        alias.Name, alias.Location.Line, alias.Location.Column,
                        BuildTitle(alias, sourceFile, store), Trulic.Compiler.Analysis.CheckOwners.CheckTarget(module.Name, alias.Name)));
                    break;
            }
        }

        // A transitions block's claim (#744) sits above its own block: it is
        // about one transition, and it reports under its host.
        foreach (var (_, host, transitions, _) in TransitionClaims.Blocks(module))
        {
            foreach (var block in transitions.ForallBlocks)
                lenses.Add(new VerifyCodeLens(
                    host, block.Location.Line, block.Location.Column,
                    BuildTitle([store.TryGet(
                        sourceFile, VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, host, block.Name))]), module.Name + "." + host));
        }
        return lenses;
    }

    private static string BuildTitle(
        TypeAliasDecl alias, string sourceFile, VerificationStateStore store)
    {
        var all = alias.VerifyBlocks
            .SelectMany(v => Enumerable.Range(0, v.Assertions.Count)
                .Select(i => store.TryGet(
                    sourceFile, VerifyEntryNaming.AliasEntryName(
                        alias.Name, v.Name, i, v.Assertions.Count))))
            .ToList();
        return BuildTitle(all);
    }

    private static string BuildTitle(
        FunctionDecl fn, string sourceFile, VerificationStateStore store)
    {
        // Match the entry-name conventions IncrementalDriver / ManifestEmitter
        // use so the store lookup hits. The store is keyed by (file, name),
        // so the lookup is scoped to this document.
        var verifyResults = fn.VerifyBlocks
            .SelectMany(v => Enumerable.Range(0, v.Assertions.Count)
                .Select(i => store.TryGet(
                    sourceFile, VerifyEntryNaming.EntryName(fn.Name, v.Name, i, v.Assertions.Count))))
            .ToList();
        var forallResults = fn.ForallBlocks
            .Select(b => store.TryGet(
                sourceFile, VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, fn.Name, b.Name)))
            .ToList();

        var all = verifyResults.Concat(forallResults).ToList();
        return BuildTitle(all);
    }

    private static string BuildTitle(IReadOnlyList<VerificationResult?> all)
    {
        if (all.Any(r => r is null))
            return "running…";

        int failed = all.Count(r => r!.State == VerificationState.Failed);
        int unverified = all.Count(r => r!.State == VerificationState.Unverified);
        int refused = all.Count(r => r!.State == VerificationState.Refused);
        int verified = all.Count(r => r!.State == VerificationState.Verified);

        if (failed > 0)
        {
            var parts = new List<string> { $"{failed} failed" };
            if (unverified > 0) parts.Add($"{unverified} unverified");
            if (refused > 0) parts.Add($"{refused} refused");
            return string.Join(" · ", parts);
        }
        if (unverified > 0)
        {
            var parts = new List<string> { $"{unverified} unverified" };
            if (refused > 0) parts.Add($"{refused} refused");
            return string.Join(" · ", parts);
        }
        // A forall claim the sampler held is Verified, but it is not proven:
        // the lens says how many of the verified claims were sampled (#922).
        int sampled = all.Count(r => r!.State == VerificationState.Verified && r.SampledCases is not null);
        var sampledSuffix = sampled > 0 ? $" · {sampled} sampled" : "";
        if (refused > 0)
            return $"verified{sampledSuffix} · {refused} refused";
        if (verified > 0)
            return "verified" + sampledSuffix;
        return "running…";
    }
}
