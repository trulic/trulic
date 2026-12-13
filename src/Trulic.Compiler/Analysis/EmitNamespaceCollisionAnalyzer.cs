using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class EmitNamespaceCollisionAnalyzer
{
    internal readonly record struct EmittedType(
        string Name,
        ModuleDecl Module,
        SourceLocation Location,
        string Origin = "",
        bool Declared = false,
        int Arity = 0);

    public static IReadOnlyList<ModuleDiagnostic> Analyze(
        IReadOnlyList<ModuleDecl> modules,
        TrulicProjectConfig? config)
    {
        var diagnostics = new List<ModuleDiagnostic>();

        foreach (var module in modules)
        {
            var emitNamespace = EmitNamespaceResolver.Resolve(module, config);
            ReportWithinModule(module, modules, emitNamespace, diagnostics);
            ReportRuntimeNamespace(module, modules, emitNamespace, config, diagnostics);
        }

        foreach (var namespaceGroup in modules
            .GroupBy(m => EmitNamespaceResolver.Resolve(m, config), StringComparer.Ordinal))
        {
            var cohabitants = namespaceGroup.ToList();
            if (cohabitants.Count < 2)
                continue;

            var emitted = new List<EmittedType>();
            foreach (var module in cohabitants)
                CollectEmittedTypeNames(module, emitted, modules);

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
                foreach (var entry in entries.Where(e => e.Declared || !entries.Any(o =>
                             o.Declared && ReferenceEquals(o.Module, e.Module))))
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

    /// <summary>The namespace whose helpers generated code calls as <c>global::Trulic.Runtime.…</c>.</summary>
    private const string RuntimeNamespace = "Trulic.Runtime";

    private const string RuntimeReservation =
        "which the Trulic runtime reserves for the helpers that generated code calls.";

    /// <summary>A module that emits into the runtime's namespace or below it, or a type named <c>Runtime</c> in
    /// <c>Trulic</c>, takes a name that generated code reads the runtime through.</summary>
    private static void ReportRuntimeNamespace(
        ModuleDecl module, IReadOnlyList<ModuleDecl> modules, string emitNamespace, TrulicProjectConfig? config,
        List<ModuleDiagnostic> diagnostics)
    {
        if (string.Equals(emitNamespace, RuntimeNamespace, StringComparison.Ordinal)
            || emitNamespace.StartsWith(RuntimeNamespace + ".", StringComparison.Ordinal))
        {
            var prefixed = !string.Equals(emitNamespace, module.Name, StringComparison.Ordinal);
            diagnostics.Add(new ModuleDiagnostic(module.Name, new Diagnostic(
                DiagnosticCodes.ReservedEmitNamespace,
                $"Module '{module.Name}' emits into namespace '{emitNamespace}', {RuntimeReservation} " +
                (prefixed ? "Rename the module or change 'namespace_prefix'." : "Rename the module."),
                DiagnosticSeverity.Error,
                module.Location)));
            return;
        }
        if (!string.Equals(emitNamespace + ".Runtime", RuntimeNamespace, StringComparison.Ordinal))
            return;
        var emitted = new List<EmittedType>();
        CollectEmittedTypeNames(module, emitted, modules);
        foreach (var entry in emitted.Where(e => string.Equals(e.Name, "Runtime", StringComparison.Ordinal)))
            diagnostics.Add(new ModuleDiagnostic(module.Name, new Diagnostic(
                DiagnosticCodes.ReservedEmitNamespace,
                $"Type 'Runtime' in namespace '{emitNamespace}' hides the namespace '{RuntimeNamespace}', " +
                $"{RuntimeReservation} Rename the type.",
                DiagnosticSeverity.Error,
                entry.Location)));
    }

    private static void ReportWithinModule(
        ModuleDecl module, IReadOnlyList<ModuleDecl> modules, string emitNamespace, List<ModuleDiagnostic> diagnostics)
    {
        var emitted = new List<EmittedType>();
        CollectEmittedTypeNames(module, emitted, modules);
        foreach (var group in emitted.GroupBy(e => (e.Name, e.Arity)))
        {
            var entries = group.ToList();
            if (entries.Count < 2
                || emitted.Count(e => e.Declared && e.Name == group.Key.Name) > 1)
                continue;
            var origins = string.Join(" and by ", entries.Select(e => e.Origin));
            foreach (var entry in entries)
            {
                diagnostics.Add(new ModuleDiagnostic(module.Name, new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"Type '{group.Key.Name}' is emitted twice into namespace '{emitNamespace}' " +
                    $"by module '{module.Name}': by {origins}. Rename one of them.",
                    DiagnosticSeverity.Error,
                    entry.Location)));
            }
        }
    }

    internal static void CollectEmittedTypeNames(
        ModuleDecl module, List<EmittedType> emitted, IReadOnlyList<ModuleDecl>? modules = null)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case TypeAliasDecl alias:
                    emitted.Add(new EmittedType(alias.Name, module, alias.Location, $"the type '{alias.Name}'", true));
                    break;
                case ShapeDecl shape:
                    AddRecord(emitted, module, "shape", shape.Name, shape.TypeParams, shape.Examples, shape.Location);
                    if (shape.Transitions is not null)
                        emitted.Add(new EmittedType(EmittedTypeNames.ForTransitions(shape.Name), module,
                            shape.Transitions.Location, $"the transitions of '{shape.Name}'"));
                    break;
                case EntityDecl entity:
                    AddRecord(emitted, module, "entity", entity.Name, entity.TypeParams, entity.Examples, entity.Location);
                    if (entity.Transitions is not null)
                        emitted.Add(new EmittedType(EmittedTypeNames.ForTransitions(entity.Name), module,
                            entity.Transitions.Location, $"the transitions of '{entity.Name}'"));
                    break;
                case UnionDecl union:
                    emitted.Add(new EmittedType(union.Name, module, union.Location, $"the union '{union.Name}'",
                        true, union.TypeParams.Count));
                    if (union.Transitions is not null)
                        emitted.Add(new EmittedType(EmittedTypeNames.ForTransitions(union.Name), module,
                            union.Transitions.Location, $"the transitions of '{union.Name}'"));
                    break;
                case EnumDecl en:
                    emitted.Add(new EmittedType(en.Name, module, en.Location, $"the enum '{en.Name}'", true));
                    emitted.Add(new EmittedType(EmittedTypeNames.ForEnumBoundary(en.Name), module, en.Location,
                        $"the boundary class of the enum '{en.Name}'"));
                    break;
                case ErrorDecl error:
                    emitted.Add(new EmittedType(error.Name, module, error.Location, $"the error '{error.Name}'", true));
                    break;
                case TraitDecl trait:
                    emitted.Add(new EmittedType(EmittedTypeNames.ForTrait(trait.Name), module, trait.Location,
                        $"the trait '{trait.Name}'"));
                    break;
                case TagDecl tag:
                    emitted.Add(new EmittedType(EmittedTypeNames.ForTag(tag.Name), module, tag.Location,
                        $"the tag '{tag.Name}'"));
                    break;
            }
        }

        if (module.Declarations.OfType<FunctionDecl>().Any())
        {
            var functionsClass = EmittedTypeNames.FunctionsClass(module.Name);
            emitted.Add(new EmittedType(functionsClass, module, module.Location, "the module's functions class"));

            if (EmitsFunctionsFacade(module))
            {
                emitted.Add(new EmittedType(
                    EmittedTypeNames.FacadeClass(functionsClass), module, module.Location,
                    "the module's functions facade"));
            }
        }

        if (ManifestSurface.EmitsManifest(module, modules ?? [module]))
        {
            emitted.Add(new EmittedType(
                EmittedTypeNames.ManifestSubNamespace + "." + EmittedTypeNames.ManifestClass,
                module, module.Location, "the module's verification manifest"));
        }
    }

    private static void AddRecord(
        List<EmittedType> emitted, ModuleDecl module, string kind, string name,
        IReadOnlyList<string> typeParams, IReadOnlyList<ExampleBlock> examples, SourceLocation location)
    {
        emitted.Add(new EmittedType(name, module, location, $"the {kind} '{name}'", true, typeParams.Count));
        if (typeParams.Count > 0 && examples.Count > 0)
            emitted.Add(new EmittedType(name, module, examples[0].Location,
                $"the examples of the generic {kind} '{name}'"));
    }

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
}
