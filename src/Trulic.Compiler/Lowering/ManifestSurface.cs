using System.Collections.Immutable;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Lowering;

/// <summary>Which declarations a module's verification manifest carries an entry for, and so whether the
/// module emits a manifest at all.</summary>
internal static class ManifestSurface
{
    internal static bool HasVerifyRows(ModuleSyntax module) =>
        module.Declarations.OfType<FunctionDeclarationSyntax>().Any(f => f.VerifyBlocks.Count > 0)
        || module.Declarations.OfType<TypeAliasDeclarationSyntax>().Any(a => a.VerifyBlocks.Count > 0)
        || TransitionDeclsWithVerify(module).Any();

    internal static bool HasVerifyRows(ParsedModule module) =>
        module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax && HasVerifyRows(syntax);

    internal static bool EmitsManifest(ParsedModule module, IReadOnlyList<ParsedModule> modules) =>
        EmitsManifest(module, () => ModuleAnalysis.Build(
            module, [module, .. modules.Where(m => !string.Equals(m.Name, module.Name, StringComparison.Ordinal))]));

    internal static bool HasExamples(ModuleSyntax module) =>
        module.Declarations.OfType<RecordDeclarationSyntax>().Any(r => r.Examples.Count > 0);

    internal static bool HasExamples(Hir.BoundModule module) =>
        module.DeclarationsOf<Hir.BoundRecordDecl>().Any(r => r.Examples.Length > 0);

    internal static bool EmitsManifest(ParsedModule module, Func<ModuleAnalysis?> analysis) =>
        module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax
        && (HasVerifyRows(syntax) || HasExamples(syntax) || ClaimOwners(syntax).Any()
            || (HasRunnableSeed(syntax) && (analysis() is not { } typed || ValueJudgements(Hir.HirBinder.BindOver(module, typed)).Any())));

    /// <summary>Whether a record seeds an <c>Initial</c> the run can read. A generic owner's seed has none.</summary>
    private static bool HasRunnableSeed(ModuleSyntax module) =>
        module.Declarations.OfType<RecordDeclarationSyntax>()
            .Any(record => record.TypeParams.Count == 0 && record.Transitions?.InitRecord is { Count: > 0 });

    internal static IEnumerable<(string Owner, IReadOnlyList<ForallBlockSyntax> Blocks)> ClaimOwners(ModuleSyntax module)
    {
        foreach (var declaration in module.Declarations)
        {
            var (owner, blocks) = declaration switch
            {
                FunctionDeclarationSyntax f => (f.Name, f.ForallBlocks),
                RecordDeclarationSyntax { Transitions: { } t } r => (r.Name, t.ForallBlocks),
                UnionDeclarationSyntax { Transitions: { } t } u => (u.Name, t.ForallBlocks),
                _ => (null, null),
            };
            if (owner is not null && blocks is { Count: > 0 })
                yield return (owner, blocks);
        }
    }

    internal static bool HasVerifyRows(Hir.BoundModule module) =>
        module.DeclarationsOf<Hir.BoundFunctionDecl>().Any(function => function.Verify.Length > 0)
        || module.DeclarationsOf<Hir.BoundTypeAliasDecl>().Any(alias => alias.Verify.Length > 0)
        || TransitionDeclsWithVerify(module).Any();

    /// <summary>Whether the module <paramref name="module"/> emits a manifest: it has a verify row, a claim or a value
    /// the run judges.</summary>
    internal static bool EmitsManifest(Hir.BoundModule module) =>
        HasVerifyRows(module)
        || HasExamples(module)
        || ClaimOwners(module).Any()
        || ValueJudgements(module).Any();

    internal static IEnumerable<(string Owner, ImmutableArray<Hir.BoundForall> Blocks)> ClaimOwners(Hir.BoundModule module)
    {
        foreach (var declaration in module.Declarations)
        {
            var (owner, blocks) = declaration switch
            {
                Hir.BoundFunctionDecl function => (function.Name, function.Forall),
                Hir.BoundRecordDecl { Transitions: { } transitions } record => (record.Name, transitions.Forall),
                Hir.BoundUnionDecl { Transitions: { } transitions } union => (union.Name, transitions.Forall),
                _ => (null, []),
            };
            if (owner is not null && blocks.Length > 0)
                yield return (owner, blocks);
        }
    }

    internal sealed record ValueJudgement(string OwnerName, string? ExampleName, SourceLocation At);

    internal static IEnumerable<ValueJudgement> ValueJudgements(Hir.BoundModule module)
    {
        foreach (var record in module.DeclarationsOf<Hir.BoundRecordDecl>())
        {
            foreach (var example in record.Examples)
                if (SureLandingAnalyzer.NeedsRunJudgement(record, module, example.Fields))
                    yield return new ValueJudgement(record.Name, example.Name, example.Location);
            if (record.Transitions?.InitRecord is { Length: > 0 } seed && record.TypeParameters.Length == 0
                && SureLandingAnalyzer.NeedsRunJudgement(record, module, seed))
                yield return new ValueJudgement(record.Name, null, seed[0].Location);
        }
    }

    internal static IEnumerable<(Hir.BoundDecl Host, Hir.BoundTransitions Transitions)> TransitionDeclsWithVerify(Hir.BoundModule module)
    {
        foreach (var declaration in module.Declarations)
        {
            var transitions = declaration switch
            {
                Hir.BoundRecordDecl record => record.Transitions,
                Hir.BoundUnionDecl union => union.Transitions,
                _ => null,
            };
            if (transitions is { Verify.Length: > 0 })
                yield return (declaration, transitions);
        }
    }

    internal static IEnumerable<(string Name, TransitionsBlockSyntax Transitions)> TransitionDeclsWithVerify(
        ModuleSyntax module)
    {
        foreach (var decl in module.Declarations)
        {
            var (name, transitions) = decl switch
            {
                RecordDeclarationSyntax record => (record.Name, record.Transitions),
                UnionDeclarationSyntax union => (union.Name, union.Transitions),
                _ => (null, null),
            };
            if (name is not null && transitions is { VerifyBlocks.Count: > 0 })
                yield return (name, transitions);
        }
    }

    internal static string? CapabilityContextAccess(string capability) => capability switch
    {
        "Moment" => "ctx.Now",
        "CauseId" => "ctx.CauseId",
        "Collation" => "ctx.Collation",
        // Seed is withdrawn (ADR-0017) and is not a forwardable capability.
        _ => null,
    };
}
