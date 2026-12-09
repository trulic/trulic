using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification;

namespace Trulic.Lsp.Verification;

public sealed record VerifyCodeLens(
    string FunctionName,
    int Line,
    int Column,
    string Title,
    string TargetFunction);

public static class VerifyCodeLensProvider
{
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
        int sampled = all.Count(r => r!.State == VerificationState.Verified && r.SampledCases is not null);
        var sampledSuffix = sampled > 0 ? $" · {sampled} sampled" : "";
        if (refused > 0)
            return $"verified{sampledSuffix} · {refused} refused";
        if (verified > 0)
            return "verified" + sampledSuffix;
        return "running…";
    }
}
