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
    /// Internal so the full declaration-kind → emitted-name mapping can be
    /// asserted directly (under ADR-0014 two non-extern modules cannot
    /// share an emit namespace, so the mapping can't be exercised purely
    /// through cross-module collisions).
    /// </summary>
    internal readonly record struct EmittedType(string Name, ModuleDecl Module, SourceLocation Location);

    public static IReadOnlyList<ModuleDiagnostic> Analyze(
        IReadOnlyList<ModuleDecl> modules,
        TrulicProjectConfig? config)
    {
        var diagnostics = new List<ModuleDiagnostic>();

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
                    diagnostics.Add(new ModuleDiagnostic(entry.Module.Name, new Diagnostic(
                        DiagnosticCodes.CrossModuleTypeCollision,
                        $"Type '{nameGroup.Key}' is emitted into namespace '{namespaceGroup.Key}' " +
                        $"by multiple modules: {moduleList}. Rename the colliding declarations " +
                        "or give one module a distinct emit namespace.",
                        DiagnosticSeverity.Error,
                        entry.Location)));
                }
            }
        }

        return diagnostics;
    }

    /// <summary>
    /// Collects what each declaration actually lands in C# as, using the same
    /// <see cref="EmittedTypeNames"/> helpers the emitters themselves use —
    /// detection and emission share one set of naming rules by construction.
    /// </summary>
    internal static void CollectEmittedTypeNames(ModuleDecl module, List<EmittedType> emitted)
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
                    // The transitions block is the declaration responsible for
                    // the {Name}Transitions class, so the diagnostic points at
                    // it rather than at the shape/entity header.
                    if (shape.Transitions is not null)
                        emitted.Add(new EmittedType(EmittedTypeNames.ForTransitions(shape.Name), module, shape.Transitions.Location));
                    break;
                case EntityDecl entity:
                    emitted.Add(new EmittedType(entity.Name, module, entity.Location));
                    if (entity.Transitions is not null)
                        emitted.Add(new EmittedType(EmittedTypeNames.ForTransitions(entity.Name), module, entity.Transitions.Location));
                    break;
                case UnionDecl union:
                    emitted.Add(new EmittedType(union.Name, module, union.Location));
                    break;
                case EnumDecl en:
                    emitted.Add(new EmittedType(en.Name, module, en.Location));
                    emitted.Add(new EmittedType(EmittedTypeNames.ForEnumBoundary(en.Name), module, en.Location));
                    break;
                case ErrorDecl error:
                    emitted.Add(new EmittedType(error.Name, module, error.Location));
                    break;
                case TraitDecl trait:
                    emitted.Add(new EmittedType(EmittedTypeNames.ForTrait(trait.Name), module, trait.Location));
                    break;
                case ProjectionDecl projection:
                    emitted.Add(new EmittedType(EmittedTypeNames.ForProjection(projection.Name), module, projection.Location));
                    break;
                case TagDecl tag:
                    emitted.Add(new EmittedType(EmittedTypeNames.ForTag(tag.Name), module, tag.Location));
                    break;
            }
        }

        if (module.Declarations.OfType<FunctionDecl>().Any())
        {
            var functionsClass = EmittedTypeNames.FunctionsClass(module.Name);
            emitted.Add(new EmittedType(functionsClass, module, module.Location));

            // CSharpEmitter additionally emits a {ShortName}FunctionsFacade
            // class when the module would produce an input-binding facade.
            // It is its own top-level type: a co-located module can collide
            // with it (e.g. by declaring a shape with that name) even when
            // the Functions class itself does not collide.
            if (EmitsFunctionsFacade(module))
            {
                emitted.Add(new EmittedType(
                    EmittedTypeNames.FacadeClass(functionsClass), module, module.Location));
            }
        }

        // ManifestEmitter emits one __TrulicVerificationManifest class into
        // {emitNamespace}.Verification per module that has verify blocks. Two
        // co-located modules that both verify therefore collide on it even
        // when every declared type name is disjoint. Tracked under its
        // sub-namespace-qualified name so the diagnostic reads accurately.
        if (EmitsVerificationManifest(module))
        {
            emitted.Add(new EmittedType(
                EmittedTypeNames.ManifestSubNamespace + "." + EmittedTypeNames.ManifestClass,
                module, module.Location));
        }
    }

    /// <summary>
    /// Mirrors <c>FacadeEmitter</c>'s emission predicate: a facade exists iff
    /// at least one non-extern function has a parameter whose type is a type
    /// alias declared in the same module.
    /// </summary>
    private static bool EmitsFunctionsFacade(ModuleDecl module)
    {
        var aliasNames = new HashSet<string>(
            module.Declarations.OfType<TypeAliasDecl>().Select(a => a.Name),
            StringComparer.Ordinal);
        if (aliasNames.Count == 0)
            return false;

        return module.Declarations
            .OfType<FunctionDecl>()
            .Where(f => f.Kind != FunctionKind.Extern)
            .Any(f => f.Params.Any(p => aliasNames.Contains(p.Type.Name)));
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
                TypeAliasDecl a => a.VerifyBlocks.Count > 0,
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
