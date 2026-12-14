using System.Collections.Immutable;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Lowering;

/// <summary>Which declarations a module's verification manifest carries an entry for, and so whether the
/// module emits a manifest at all.</summary>
internal static class ManifestSurface
{
    internal static bool HasVerifyRows(ModuleDecl module) =>
        module.Declarations.OfType<FunctionDecl>().Any(f => f.VerifyBlocks.Count > 0)
        || module.Declarations.OfType<TypeAliasDecl>().Any(a => a.VerifyBlocks.Count > 0)
        || TransitionDeclsWithVerify(module).Any();

    internal static bool EmitsManifest(ModuleDecl module, IReadOnlyList<ModuleDecl> modules) =>
        EmitsManifest(module, () => ModuleAnalysis.Build(
            module, [module, .. modules.Where(m => !string.Equals(m.Name, module.Name, StringComparison.Ordinal))]));

    internal static bool EmitsManifest(ModuleDecl module, Func<ModuleAnalysis?> analysis) =>
        HasVerifyRows(module) || ClaimOwners(module).Any() || ValueJudgements(module, analysis).Any();

    internal static IEnumerable<(string Owner, IReadOnlyList<ForallBlock> Blocks)> ClaimOwners(ModuleDecl module)
    {
        foreach (var declaration in module.Declarations)
        {
            var (owner, blocks) = declaration switch
            {
                FunctionDecl f => (f.Name, f.ForallBlocks),
                ShapeDecl { Transitions: { } t } s => (s.Name, t.ForallBlocks),
                EntityDecl { Transitions: { } t } e => (e.Name, t.ForallBlocks),
                UnionDecl { Transitions: { } t } u => (u.Name, t.ForallBlocks),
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

    internal sealed record ValueJudgement(string OwnerName, ExampleBlock? Example, SourceLocation At)
    {
        public string? ExampleName => Example?.Name;
    }

    internal static IEnumerable<ValueJudgement> ValueJudgements(Hir.BoundModule module)
    {
        foreach (var record in module.DeclarationsOf<Hir.BoundRecordDecl>())
        {
            // The run judgement still reads the written record, its examples and its seed (#1651).
            foreach (var example in record.Examples.Select(example => (ExampleBlock)example.Syntax))
                if (Trulic.Compiler.Analysis.SureLandingAnalyzer.NeedsRunJudgement(record.Syntax, module.Syntax, example.Assignments, module.Analysis))
                    yield return new ValueJudgement(record.Name, example, example.Location);
            if (record.Transitions?.Written.InitRecord is { Count: > 0 } seed && record.TypeParameters.Length == 0
                && Trulic.Compiler.Analysis.SureLandingAnalyzer.NeedsRunJudgement(record.Syntax, module.Syntax, seed, module.Analysis))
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

    internal static IEnumerable<ValueJudgement> ValueJudgements(ModuleDecl module, Func<ModuleAnalysis?> analysis)
    {
        ModuleAnalysis? built = null;
        var asked = false;
        ModuleAnalysis? Analysis()
        {
            if (!asked)
            {
                built = analysis();
                asked = true;
            }
            return built;
        }

        foreach (var declaration in module.Declarations)
        {
            var (name, typeParams, examples, transitions) = declaration switch
            {
                ShapeDecl shape => (shape.Name, shape.TypeParams, shape.Examples, shape.Transitions),
                EntityDecl entity => (entity.Name, entity.TypeParams, entity.Examples, entity.Transitions),
                _ => (null, null, null, null),
            };
            if (name is null || typeParams is null || examples is null)
                continue;
            foreach (var example in examples)
                if (Trulic.Compiler.Analysis.SureLandingAnalyzer.NeedsRunJudgement(declaration, module, example.Assignments, Analysis()))
                    yield return new ValueJudgement(name, example, example.Location);
            if (transitions?.InitRecord is { Count: > 0 } seed && typeParams.Count == 0
                && Trulic.Compiler.Analysis.SureLandingAnalyzer.NeedsRunJudgement(declaration, module, seed, Analysis()))
                yield return new ValueJudgement(name, null, seed[0].Location);
        }
    }

    internal static IEnumerable<(string Name, TransitionsBlock Transitions)> TransitionDeclsWithVerify(
        ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            var (name, transitions) = decl switch
            {
                ShapeDecl s => (s.Name, s.Transitions),
                EntityDecl e => (e.Name, e.Transitions),
                UnionDecl u => (u.Name, u.Transitions),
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
