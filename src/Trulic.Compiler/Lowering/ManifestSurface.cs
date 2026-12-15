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
        && (HasVerifyRows(syntax) || HasExamples(syntax) || ClaimOwners(syntax).Any() || ValueJudgements(syntax, module, analysis).Any());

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

    internal static IEnumerable<ValueJudgement> ValueJudgements(ParsedModule module, Func<ModuleAnalysis?> analysis) =>
        module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax
            ? ValueJudgements(syntax, module, analysis)
            : [];

    internal static IEnumerable<ValueJudgement> ValueJudgements(
        ModuleSyntax syntax, ParsedModule module, Func<ModuleAnalysis?> analysis)
    {
        ModuleAnalysis? built = null;
        var asked = false;
        Hir.BoundModule? hir = null;
        ModuleAnalysis? Analysis()
        {
            if (!asked)
            {
                built = analysis();
                asked = true;
            }
            return built;
        }
        Hir.BoundModule? HirModule() =>
            hir ??= Analysis() is { } resolved ? Hir.HirBinder.BindOver(module, resolved) : null;

        foreach (var record in syntax.Declarations.OfType<RecordDeclarationSyntax>())
        {
            if (record.Name is not { } name)
                continue;
            var examples = record.Examples;
            var seed = record.TypeParams.Count == 0 ? record.Transitions?.InitRecord : null;
            if (examples.Count == 0 && seed is not { Count: > 0 })
                continue;

            var hasChecks = record.Checks.Count > 0;
            Hir.BoundRecordDecl? boundRecord = null;
            bool ResolveBoundRecord(out Hir.BoundModule? boundModule, out Hir.BoundRecordDecl? found)
            {
                boundModule = HirModule();
                if (boundModule is null)
                {
                    found = null;
                    return false;
                }
                found = boundRecord ??= boundModule.DeclarationsOf<Hir.BoundRecordDecl>()
                    .FirstOrDefault(candidate =>
                        string.Equals(candidate.Name, name, StringComparison.Ordinal)
                        && candidate.Location == record.Location);
                return found is not null;
            }

            foreach (var example in examples)
            {
                if (example.Name is not { } exampleName)
                    continue;
                if (NeedsRunJudgement(hasChecks, example.Assignments, out var needsAnalysis))
                {
                    yield return new ValueJudgement(name, exampleName, example.Location);
                }
                else if (needsAnalysis)
                {
                    if (!ResolveBoundRecord(out var boundModule, out var found))
                    {
                        if (hasChecks)
                            yield return new ValueJudgement(name, exampleName, example.Location);
                        continue;
                    }
                    var boundExample = found!.Examples.FirstOrDefault(candidate =>
                        string.Equals(candidate.Name, exampleName, StringComparison.Ordinal)
                        && candidate.Location == example.Location);
                    if (boundExample is not null
                        && SureLandingAnalyzer.NeedsRunJudgement(found, boundModule!, boundExample.Fields))
                        yield return new ValueJudgement(name, exampleName, example.Location);
                }
            }

            if (seed is { Count: > 0 })
            {
                if (NeedsRunJudgement(hasChecks, seed, out var needsAnalysis))
                {
                    yield return new ValueJudgement(name, null, seed[0].Location);
                }
                else if (needsAnalysis)
                {
                    if (!ResolveBoundRecord(out var boundModule, out var found))
                    {
                        if (hasChecks)
                            yield return new ValueJudgement(name, null, seed[0].Location);
                        continue;
                    }
                    if (found!.Transitions?.InitRecord is { IsDefaultOrEmpty: false } boundSeed
                        && SureLandingAnalyzer.NeedsRunJudgement(found, boundModule!, boundSeed))
                        yield return new ValueJudgement(name, null, seed[0].Location);
                }
            }
        }
    }

    private static bool NeedsRunJudgement(
        bool hasChecks, IReadOnlyList<FieldAssignmentSyntax> fields, out bool needsAnalysis)
    {
        if (HasWithExpression(fields))
        {
            needsAnalysis = false;
            return true;
        }
        needsAnalysis = hasChecks || HasConstructExpression(fields);
        return false;
    }

    private static bool HasWithExpression(IReadOnlyList<FieldAssignmentSyntax> fields)
    {
        for (var i = 0; i < fields.Count; i++)
        {
            if (fields[i].Value is not { } value)
                continue;
            foreach (var node in value.Node.DescendantNodesAndSelf())
                if (node.Kind == SyntaxKind.WithExpression)
                    return true;
        }
        return false;
    }

    private static bool HasConstructExpression(IReadOnlyList<FieldAssignmentSyntax> fields)
    {
        for (var i = 0; i < fields.Count; i++)
        {
            if (fields[i].Value is not { } value)
                continue;
            foreach (var node in value.Node.DescendantNodesAndSelf())
                if (node.Kind is SyntaxKind.ConstructExpression or SyntaxKind.BareConstructExpression)
                    return true;
        }
        return false;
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
