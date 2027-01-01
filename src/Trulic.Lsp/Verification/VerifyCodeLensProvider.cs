using Trulic.Lsp.ResultPolicy;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax.Views;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification;
using Trulic.Compiler.Syntax;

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
        ParsedModule module,
        string sourceFile,
        VerificationStateStore store)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(sourceFile);
        ArgumentNullException.ThrowIfNull(store);

        var lenses = new List<VerifyCodeLens>();
        if (module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax)
        {
            CollectSyntaxLenses(module.Name, syntax, sourceFile, store, lenses);
            return lenses;
        }

        CollectBoundLenses(HirBinder.Bind(module, [module]), sourceFile, store, lenses);
        return lenses;
    }

    private static void CollectSyntaxLenses(
        string moduleName,
        ModuleSyntax syntax,
        string sourceFile,
        VerificationStateStore store,
        List<VerifyCodeLens> lenses)
    {
        foreach (var decl in syntax.Declarations)
        {
            switch (decl)
            {
                case FunctionDeclarationSyntax { Name: { } name } fn when fn.VerifyBlocks.Count > 0
                    || fn.ForallBlocks.Count > 0:
                    lenses.Add(new VerifyCodeLens(
                        name, fn.Location.Line, fn.Location.Column,
                        BuildTitle(name, fn.VerifyBlocks, fn.ForallBlocks, sourceFile, store),
                        moduleName + "." + name));
                    break;
                case TypeAliasDeclarationSyntax { Name: { } name } alias when alias.VerifyBlocks.Count > 0:
                    lenses.Add(new VerifyCodeLens(
                        name, alias.Location.Line, alias.Location.Column,
                        BuildTitle(name, alias.VerifyBlocks, sourceFile, store),
                        CheckOwners.CheckTarget(moduleName, name)));
                    break;
            }
        }

        foreach (var decl in syntax.Declarations)
        {
            var (host, transitions) = decl switch
            {
                RecordDeclarationSyntax r => (r.Name, r.Transitions),
                UnionDeclarationSyntax u => (u.Name, u.Transitions),
                _ => (null, null),
            };
            if (host is null || transitions is null) continue;
            foreach (var block in transitions.ForallBlocks)
            {
                if (block.Name is not { } blockName) continue;
                lenses.Add(new VerifyCodeLens(
                    host, block.Location.Line, block.Location.Column,
                    BuildTitle([store.TryGet(
                        sourceFile, VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, host, blockName))]),
                    moduleName + "." + host));
            }
        }
    }

    private static void CollectBoundLenses(
        BoundModule bound,
        string sourceFile,
        VerificationStateStore store,
        List<VerifyCodeLens> lenses)
    {
        foreach (var decl in bound.Declarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn when fn.Verify.Length > 0 || fn.Forall.Length > 0:
                    lenses.Add(new VerifyCodeLens(
                        fn.Name, fn.Location.Line, fn.Location.Column,
                        BuildTitle(fn, sourceFile, store),
                        bound.Name + "." + fn.Name));
                    break;
                case BoundTypeAliasDecl alias when alias.Verify.Length > 0:
                    lenses.Add(new VerifyCodeLens(
                        alias.Name, alias.Location.Line, alias.Location.Column,
                        BuildTitle(alias, sourceFile, store),
                        CheckOwners.CheckTarget(bound.Name, alias.Name)));
                    break;
            }
        }

        foreach (var decl in bound.Declarations)
        {
            var transitions = decl switch
            {
                BoundRecordDecl r => r.Transitions,
                BoundUnionDecl u => u.Transitions,
                _ => null,
            };
            if (transitions is null) continue;
            foreach (var block in transitions.Forall)
            {
                lenses.Add(new VerifyCodeLens(
                    decl.Name, block.Location.Line, block.Location.Column,
                    BuildTitle([store.TryGet(
                        sourceFile, VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, decl.Name, block.Name))]),
                    bound.Name + "." + decl.Name));
            }
        }
    }

    private static string BuildTitle(
        string aliasName, IReadOnlyList<VerifyBlockSyntax> blocks, string sourceFile, VerificationStateStore store)
    {
        var all = blocks
            .Where(v => v.Name is not null)
            .SelectMany(v => Enumerable.Range(0, v.Assertions.Count)
                .Select(i => store.TryGet(
                    sourceFile, VerifyEntryNaming.AliasEntryName(
                        aliasName, v.Name!, i, v.Assertions.Count))))
            .ToList();
        return BuildTitle(all);
    }

    private static string BuildTitle(
        string fnName,
        IReadOnlyList<VerifyBlockSyntax> verifyBlocks,
        IReadOnlyList<ForallBlockSyntax> forallBlocks,
        string sourceFile,
        VerificationStateStore store)
    {
        var verifyResults = verifyBlocks
            .Where(v => v.Name is not null)
            .SelectMany(v => Enumerable.Range(0, v.Assertions.Count)
                .Select(i => store.TryGet(
                    sourceFile, VerifyEntryNaming.EntryName(fnName, v.Name!, i, v.Assertions.Count))))
            .ToList();
        var forallResults = forallBlocks
            .Where(b => b.Name is not null)
            .Select(b => store.TryGet(
                sourceFile, VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, fnName, b.Name!)))
            .ToList();

        var all = verifyResults.Concat(forallResults).ToList();
        return BuildTitle(all);
    }

    private static string BuildTitle(
        BoundTypeAliasDecl alias, string sourceFile, VerificationStateStore store)
    {
        var all = alias.Verify
            .SelectMany(v => Enumerable.Range(0, v.Rows.Length)
                .Select(i => store.TryGet(
                    sourceFile, VerifyEntryNaming.AliasEntryName(
                        alias.Name, v.Name, i, v.Rows.Length))))
            .ToList();
        return BuildTitle(all);
    }

    private static string BuildTitle(
        BoundFunctionDecl fn, string sourceFile, VerificationStateStore store)
    {
        var verifyResults = fn.Verify
            .SelectMany(v => Enumerable.Range(0, v.Rows.Length)
                .Select(i => store.TryGet(
                    sourceFile, VerifyEntryNaming.EntryName(fn.Name, v.Name, i, v.Rows.Length))))
            .ToList();
        var forallResults = fn.Forall
            .Select(b => store.TryGet(
                sourceFile, VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, fn.Name, b.Name)))
            .ToList();

        var all = verifyResults.Concat(forallResults).ToList();
        return BuildTitle(all);
    }

    private static string BuildTitle(IReadOnlyList<VerificationResult?> all)
    {
        int failed = 0, unverified = 0, refused = 0, verified = 0, sampled = 0;
        var pending = false;
        foreach (var result in all)
        {
            switch (result?.State)
            {
                case VerificationState.Failed: failed++; break;
                case VerificationState.Unverified: unverified++; break;
                case VerificationState.Refused: refused++; break;
                case VerificationState.Verified:
                    verified++;
                    if (result.SampledCases is not null) sampled++;
                    break;
                default: pending = true; break;
            }
        }

        var title = ResultPolicyFunctions.Summary(pending, failed > 0, unverified > 0, verified > 0, refused > 0);
        if (title == LensTitle.Running) return "running…";
        var parts = new List<string>();
        if (title == LensTitle.Verified)
        {
            parts.Add("verified");
            if (sampled > 0) parts.Add($"{sampled} sampled");
        }
        if (failed > 0) parts.Add($"{failed} failed");
        if (unverified > 0) parts.Add($"{unverified} unverified");
        if (refused > 0) parts.Add($"{refused} refused");
        return string.Join(" · ", parts);
    }
}
