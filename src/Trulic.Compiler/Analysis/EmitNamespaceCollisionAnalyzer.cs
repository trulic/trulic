using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Cross-module type-name collision check (#306, ADR-0006). Modules are
/// allowed to co-locate in one resolved emit namespace (matching normal C#
/// multi-file namespace usage), but identically-named emitted types within
/// that namespace are refused with <see cref="DiagnosticCodes.CrossModuleTypeCollision"/>
/// rather than left to surface as CS0101 in generated code.
/// </summary>
public static class EmitNamespaceCollisionAnalyzer
{
    /// <summary>
    /// One emitted top-level C# type: its emitted name, the module that emits
    /// it, and the source location of the declaration responsible for it.
    /// </summary>
    private readonly record struct EmittedType(string Name, ModuleDecl Module, SourceLocation Location);

    public static IReadOnlyList<Diagnostic> Analyze(
        IReadOnlyList<ModuleDecl> modules,
        TrulicProjectConfig? config)
    {
        var diagnostics = new List<Diagnostic>();

        foreach (var namespaceGroup in modules
            .GroupBy(m => EmitNamespaceResolver.Resolve(m, config), StringComparer.Ordinal))
        {
            var cohabitants = namespaceGroup.ToList();
            if (cohabitants.Count < 2)
                continue;

            var emitted = new List<EmittedType>();
            foreach (var module in cohabitants)
                CollectEmittedTypeNames(module, emitted);

            foreach (var nameGroup in emitted.GroupBy(e => e.Name, StringComparer.Ordinal))
            {
                var entries = nameGroup.ToList();
                var involvedModules = entries
                    .Select(e => e.Module.Name)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (involvedModules.Count < 2)
                    continue; // same-module duplicates are TRULIC2003's job

                var moduleList = string.Join(", ", involvedModules.Select(m => $"'{m}'"));
                // One diagnostic per colliding declaration: every involved
                // source location gets pointed at, and each message names the
                // type, the shared namespace, and all colliding modules.
                foreach (var entry in entries)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.CrossModuleTypeCollision,
                        $"Type '{nameGroup.Key}' is emitted into namespace '{namespaceGroup.Key}' " +
                        $"by multiple modules: {moduleList}. Rename the colliding declarations " +
                        "or give one module a distinct emit namespace.",
                        DiagnosticSeverity.Error,
                        entry.Location));
                }
            }
        }

        return diagnostics;
    }

    /// <summary>
    /// Mirrors the emitters' top-level type naming so collisions are detected
    /// against what actually lands in C#: traits emit as <c>I{Name}</c>
    /// (TraitEmitter), projections as <c>{Name}Projection</c>
    /// (ProjectionEmitter), tags as <c>{Name}Attribute</c> (TagEmitter),
    /// shapes/entities with transitions add <c>{Name}Transitions</c>
    /// (CSharpEmitter), and a module with functions emits
    /// <c>{ShortName}Functions</c> (+ a <c>{ShortName}FunctionsFacade</c>
    /// when applicable — covered by the Functions name itself colliding
    /// first, so it is not tracked separately).
    /// </summary>
    private static void CollectEmittedTypeNames(ModuleDecl module, List<EmittedType> emitted)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case TypeAliasDecl alias:
                    emitted.Add(new EmittedType(alias.Name, module, alias.Location));
                    break;
                case ShapeDecl shape:
                    emitted.Add(new EmittedType(shape.Name, module, shape.Location));
                    if (shape.Transitions is not null)
                        emitted.Add(new EmittedType(shape.Name + "Transitions", module, shape.Location));
                    break;
                case EntityDecl entity:
                    emitted.Add(new EmittedType(entity.Name, module, entity.Location));
                    if (entity.Transitions is not null)
                        emitted.Add(new EmittedType(entity.Name + "Transitions", module, entity.Location));
                    break;
                case UnionDecl union:
                    emitted.Add(new EmittedType(union.Name, module, union.Location));
                    break;
                case ErrorDecl error:
                    emitted.Add(new EmittedType(error.Name, module, error.Location));
                    break;
                case TraitDecl trait:
                    emitted.Add(new EmittedType("I" + trait.Name, module, trait.Location));
                    break;
                case ProjectionDecl projection:
                    emitted.Add(new EmittedType(projection.Name + "Projection", module, projection.Location));
                    break;
                case TagDecl tag:
                    emitted.Add(new EmittedType(tag.Name + "Attribute", module, tag.Location));
                    break;
            }
        }

        if (module.Declarations.OfType<FunctionDecl>().Any())
        {
            var shortName = module.Name.Split('.')[^1];
            emitted.Add(new EmittedType(shortName + "Functions", module, module.Location));
        }

        // ManifestEmitter emits one __TrulicVerificationManifest class into
        // {emitNamespace}.Verification per module that has verify blocks. Two
        // co-located modules that both verify therefore collide on it even
        // when every declared type name is disjoint. Tracked under its
        // sub-namespace-qualified name so the diagnostic reads accurately.
        if (EmitsVerificationManifest(module))
        {
            emitted.Add(new EmittedType(
                "Verification.__TrulicVerificationManifest", module, module.Location));
        }
    }

    /// <summary>
    /// Mirrors <c>ManifestEmitter</c>'s emission predicate: a manifest exists
    /// iff the module has at least one verify block on a function, on a
    /// shape/entity transitions block, or on a projection.
    /// </summary>
    private static bool EmitsVerificationManifest(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            var hasVerify = decl switch
            {
                FunctionDecl f => f.VerifyBlocks.Count > 0,
                ShapeDecl s => s.Transitions is { VerifyBlocks.Count: > 0 },
                EntityDecl e => e.Transitions is { VerifyBlocks.Count: > 0 },
                ProjectionDecl p => p.VerifyBlocks.Count > 0,
                _ => false,
            };
            if (hasVerify)
                return true;
        }
        return false;
    }
}
