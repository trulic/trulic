using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class EmitNamespaceCollisionAnalyzer
{
    internal readonly record struct EmittedType(
        string Name,
        ParsedModule Module,
        SourceLocation Location,
        string Origin = "",
        bool Declared = false,
        int Arity = 0);

    private readonly record struct SyntaxEmittedType(
        string Name,
        ModuleSyntax Module,
        string ModuleName,
        SourceLocation Location,
        string Origin = "",
        bool Declared = false,
        int Arity = 0);

    public static IReadOnlyList<ModuleDiagnostic> Analyze(
        IReadOnlyList<ParsedModule> modules,
        TrulicProjectConfig? config)
    {
        var syntaxes = new List<ModuleSyntax>(modules.Count);
        var declBySyntax = new Dictionary<ModuleSyntax, ParsedModule>();
        foreach (var module in modules)
        {
            if (module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax)
            {
                syntaxes.Add(syntax);
                declBySyntax[syntax] = module;
            }
        }
        var diagnostics = Analyze(
            syntaxes,
            config,
            emitsManifest: syntax => HasVerifyOrClaim(syntax) || ManifestSurface.EmitsManifest(declBySyntax[syntax], modules)).ToList();

        // A build drops diagnostics on referenced modules. A clash between references belongs to the project.
        void ReportFlowConflict(ParsedModule? local, string code, string message)
        {
            var location = local is null ? new SourceLocation(0, 0) : VariantDomains.TryModuleSyntax(local)!.Location;
            diagnostics.Add(new ModuleDiagnostic(local?.Name, new Diagnostic(code, message, DiagnosticSeverity.Error, location)));
        }

        // Folders and namespace prefixes can contain the double underscore that the lexer reserves.
        foreach (var flows in EmitNamespaceResolver.Flows(modules, config).GroupBy(f => f.Namespace, StringComparer.Ordinal))
        {
            var type = flows.Key + ".Flow";
            var localOwner = flows.Select(f => f.Owner).FirstOrDefault(owner => config?.ProjectOf(owner.Name) is null);
            if (flows.Count() > 1)
                ReportFlowConflict(localOwner, DiagnosticCodes.CrossModuleTypeCollision,
                    $"Multiple projects generate '{type}'. Give each project a distinct namespace prefix.");
            foreach (var syntax in syntaxes)
            {
                var module = declBySyntax[syntax];
                var name = EmitNamespaceResolver.Resolve(module, config);
                if (name == type || name.StartsWith(type + ".", StringComparison.Ordinal))
                    ReportFlowConflict(config?.ProjectOf(module.Name) is null ? module : localOwner,
                        DiagnosticCodes.ReservedEmitNamespace,
                        $"Module '{module.Name}' needs a namespace that conflicts with the generated type '{type}'. Rename the folder or module, or change 'namespace_prefix'.");
            }
        }
        return diagnostics;
    }

    internal static IReadOnlyList<ModuleDiagnostic> Analyze(
        IReadOnlyList<ModuleSyntax> modules,
        TrulicProjectConfig? config,
        Func<ModuleSyntax, bool>? emitsManifest = null)
    {
        var manifestCheck = emitsManifest ?? HasVerifyOrClaim;
        var diagnostics = new List<ModuleDiagnostic>();

        foreach (var module in modules)
        {
            var emitNamespace = ResolveNamespace(module, config);
            var hasManifest = manifestCheck(module);
            ReportWithinModule(module, hasManifest, emitNamespace, diagnostics);
            ReportReservedNamespace(module, hasManifest, emitNamespace, diagnostics);
        }

        foreach (var namespaceGroup in modules
            .GroupBy(m => ResolveNamespace(m, config), StringComparer.Ordinal))
        {
            var cohabitants = namespaceGroup.ToList();
            if (cohabitants.Count < 2)
                continue;

            var emitted = new List<SyntaxEmittedType>();
            foreach (var module in cohabitants)
                CollectEmittedTypeNames(module, emitted, manifestCheck(module));

            foreach (var nameGroup in emitted.GroupBy(e => e.Name, StringComparer.Ordinal))
            {
                var entries = nameGroup.ToList();
                var involvedModules = entries
                    .Select(e => e.ModuleName)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (involvedModules.Count < 2)
                    continue; // same-module duplicates are TRULIC2003's job

                var moduleList = string.Join(", ", involvedModules.Select(m => $"'{m}'"));
                foreach (var entry in entries.Where(e => e.Declared || !entries.Any(o =>
                             o.Declared && ReferenceEquals(o.Module, e.Module))))
                {
                    diagnostics.Add(new ModuleDiagnostic(entry.ModuleName, new Diagnostic(
                        DiagnosticCodes.CrossModuleTypeCollision,
                        $"Type '{nameGroup.Key}' is emitted into namespace '{namespaceGroup.Key}' " +
                        $"by multiple modules: {moduleList}. Rename the colliding declarations " +
                        "or give one module a distinct emit namespace.",
                        DiagnosticSeverity.Error,
                        entry.Location)));
                }
            }
        }

        ReportTypeNamedAsNamespace(modules, config, manifestCheck, diagnostics);
        return diagnostics;
    }

    /// <summary>C# has one name for a namespace and a type of its parent, so a module <c>Sales.Order</c> leaves no name for
    /// a type <c>Order</c> of module <c>Sales</c>. A generic type has its arity in its name.</summary>
    private static void ReportTypeNamedAsNamespace(
        IReadOnlyList<ModuleSyntax> modules, TrulicProjectConfig? config, Func<ModuleSyntax, bool> emitsManifest,
        List<ModuleDiagnostic> diagnostics)
    {
        var holders = new Dictionary<string, ModuleSyntax>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            var name = ResolveNamespace(module, config);
            for (var end = name.Length; end > 0; end = name.LastIndexOf('.', end - 1))
                if (!holders.ContainsKey(name.Substring(0, end)))
                    holders.Add(name.Substring(0, end), module);
        }
        foreach (var module in modules)
        {
            var emitNamespace = ResolveNamespace(module, config);
            var emitted = new List<SyntaxEmittedType>();
            CollectEmittedTypeNames(module, emitted, emitsManifest(module));
            foreach (var entry in emitted.Where(entry => entry.Arity == 0))
                if (holders.TryGetValue($"{emitNamespace}.{entry.Name}", out var other))
                    diagnostics.Add(new ModuleDiagnostic(module.Name ?? "", new Diagnostic(
                        DiagnosticCodes.CrossModuleTypeCollision,
                        $"Type '{entry.Name}' in namespace '{emitNamespace}' has the name of the namespace "
                        + $"'{emitNamespace}.{entry.Name}', which module '{other.Name}' emits into, and C# cannot hold both. "
                        + "Rename the type or the module.",
                        DiagnosticSeverity.Error,
                        entry.Location)));
        }
    }

    private static string ResolveNamespace(ModuleSyntax module, TrulicProjectConfig? config) =>
        EmitNamespaceResolver.Resolve(module.Name ?? "", module.IsExtern, config);

    /// <summary>The namespace whose helpers generated code calls as <c>global::Trulic.Runtime.…</c>.</summary>
    private const string RuntimeNamespace = "Trulic.Runtime";

    private const string RuntimeReservation =
        "which the Trulic runtime reserves for the helpers that generated code calls.";

    /// <summary>A module that emits into the runtime's namespace or below it, or a type named <c>Runtime</c> in
    /// <c>Trulic</c>, takes a name that generated code reads the runtime through. A namespace with a keyword of C# does
    /// not compile.</summary>
    private static void ReportReservedNamespace(
        ModuleSyntax module, bool emitsManifest, string emitNamespace, List<ModuleDiagnostic> diagnostics)
    {
        var moduleName = module.Name ?? "";
        var remedy = string.Equals(emitNamespace, moduleName, StringComparison.Ordinal)
            ? "Rename the module."
            : "Rename the module or change 'namespace_prefix'.";
        if (emitNamespace.Split('.').FirstOrDefault(CSharpSpelling.IsReservedKeyword) is { } keyword)
        {
            diagnostics.Add(new ModuleDiagnostic(moduleName, new Diagnostic(
                DiagnosticCodes.ReservedEmitNamespace,
                $"Module '{moduleName}' emits into namespace '{emitNamespace}', and '{keyword}' is a keyword of C#. {remedy}",
                DiagnosticSeverity.Error,
                module.Location)));
            return;
        }
        if (string.Equals(emitNamespace, RuntimeNamespace, StringComparison.Ordinal)
            || emitNamespace.StartsWith(RuntimeNamespace + ".", StringComparison.Ordinal))
        {
            diagnostics.Add(new ModuleDiagnostic(moduleName, new Diagnostic(
                DiagnosticCodes.ReservedEmitNamespace,
                $"Module '{moduleName}' emits into namespace '{emitNamespace}', {RuntimeReservation} {remedy}",
                DiagnosticSeverity.Error,
                module.Location)));
            return;
        }
        if (!string.Equals(emitNamespace + ".Runtime", RuntimeNamespace, StringComparison.Ordinal))
            return;
        var emitted = new List<SyntaxEmittedType>();
        CollectEmittedTypeNames(module, emitted, emitsManifest);
        foreach (var entry in emitted.Where(e => string.Equals(e.Name, "Runtime", StringComparison.Ordinal)))
            diagnostics.Add(new ModuleDiagnostic(moduleName, new Diagnostic(
                DiagnosticCodes.ReservedEmitNamespace,
                $"Type 'Runtime' in namespace '{emitNamespace}' hides the namespace '{RuntimeNamespace}', " +
                $"{RuntimeReservation} Rename the type.",
                DiagnosticSeverity.Error,
                entry.Location)));
    }

    private static void ReportWithinModule(
        ModuleSyntax module, bool emitsManifest, string emitNamespace, List<ModuleDiagnostic> diagnostics)
    {
        var moduleName = module.Name ?? "";
        var emitted = new List<SyntaxEmittedType>();
        CollectEmittedTypeNames(module, emitted, emitsManifest);
        foreach (var group in emitted.GroupBy(e => (e.Name, e.Arity)))
        {
            var entries = group.ToList();
            if (entries.Count < 2
                || emitted.Count(e => e.Declared && e.Name == group.Key.Name) > 1)
                continue;
            var origins = string.Join(" and by ", entries.Select(e => e.Origin));
            foreach (var entry in entries)
            {
                diagnostics.Add(new ModuleDiagnostic(moduleName, new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"Type '{group.Key.Name}' is emitted twice into namespace '{emitNamespace}' " +
                    $"by module '{moduleName}': by {origins}. Rename one of them.",
                    DiagnosticSeverity.Error,
                    entry.Location)));
            }
        }
    }

    internal static void CollectEmittedTypeNames(
        ParsedModule module, List<EmittedType> emitted, IReadOnlyList<ParsedModule>? modules = null)
    {
        if (module.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
            return;
        var syntaxEmitted = new List<SyntaxEmittedType>();
        var emitsManifest = HasVerifyOrClaim(syntax) || ManifestSurface.EmitsManifest(module, modules ?? [module]);
        CollectEmittedTypeNames(syntax, syntaxEmitted, emitsManifest);
        foreach (var entry in syntaxEmitted)
            emitted.Add(new EmittedType(entry.Name, module, entry.Location, entry.Origin, entry.Declared, entry.Arity));
    }

    private static void CollectEmittedTypeNames(
        ModuleSyntax module, List<SyntaxEmittedType> emitted, bool emitsManifest)
    {
        var moduleName = module.Name ?? "";
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case TypeAliasDeclarationSyntax alias:
                    var aliasName = alias.Name ?? "";
                    emitted.Add(new SyntaxEmittedType(aliasName, module, moduleName, alias.Location, $"the type '{aliasName}'", true));
                    break;
                case ShapeDeclarationSyntax shape:
                    var shapeName = shape.Name ?? "";
                    AddRecord(emitted, module, moduleName, "shape", shapeName, shape.TypeParams, shape.Examples, shape.Location);
                    if (shape.Transitions is not null)
                        emitted.Add(new SyntaxEmittedType(EmittedTypeNames.ForTransitions(shapeName), module, moduleName,
                            shape.Transitions.Location, $"the transitions of '{shapeName}'"));
                    break;
                case EntityDeclarationSyntax entity:
                    var entityName = entity.Name ?? "";
                    AddRecord(emitted, module, moduleName, "entity", entityName, entity.TypeParams, entity.Examples, entity.Location);
                    if (entity.Transitions is not null)
                        emitted.Add(new SyntaxEmittedType(EmittedTypeNames.ForTransitions(entityName), module, moduleName,
                            entity.Transitions.Location, $"the transitions of '{entityName}'"));
                    break;
                case UnionDeclarationSyntax union:
                    var unionName = union.Name ?? "";
                    emitted.Add(new SyntaxEmittedType(unionName, module, moduleName, union.Location, $"the union '{unionName}'",
                        true, union.TypeParams.Count));
                    if (union.Transitions is not null)
                        emitted.Add(new SyntaxEmittedType(EmittedTypeNames.ForTransitions(unionName), module, moduleName,
                            union.Transitions.Location, $"the transitions of '{unionName}'"));
                    break;
                case EnumDeclarationSyntax en:
                    var enumName = en.Name ?? "";
                    emitted.Add(new SyntaxEmittedType(enumName, module, moduleName, en.Location, $"the enum '{enumName}'", true));
                    emitted.Add(new SyntaxEmittedType(EmittedTypeNames.ForEnumBoundary(enumName), module, moduleName, en.Location,
                        $"the boundary class of the enum '{enumName}'"));
                    break;
                case ErrorDeclarationSyntax error:
                    var errorName = error.Name ?? "";
                    emitted.Add(new SyntaxEmittedType(errorName, module, moduleName, error.Location, $"the error '{errorName}'", true));
                    break;
                case TraitDeclarationSyntax trait:
                    var traitName = trait.Name ?? "";
                    emitted.Add(new SyntaxEmittedType(EmittedTypeNames.ForTrait(traitName), module, moduleName, trait.Location,
                        $"the trait '{traitName}'"));
                    break;
                case TagDeclarationSyntax tag:
                    var tagName = tag.Name ?? "";
                    emitted.Add(new SyntaxEmittedType(EmittedTypeNames.ForTag(tagName), module, moduleName, tag.Location,
                        $"the tag '{tagName}'"));
                    break;
            }
        }

        if (module.Declarations.OfType<FunctionDeclarationSyntax>().Any())
        {
            var functionsClass = EmittedTypeNames.FunctionsClass(moduleName);
            emitted.Add(new SyntaxEmittedType(functionsClass, module, moduleName, module.Location, "the module's functions class"));
        }

        if (emitsManifest)
        {
            emitted.Add(new SyntaxEmittedType(
                EmittedTypeNames.ManifestSubNamespace + "." + EmittedTypeNames.ManifestClass,
                module, moduleName, module.Location, "the module's verification manifest"));
        }
    }

    private static void AddRecord(
        List<SyntaxEmittedType> emitted, ModuleSyntax module, string moduleName, string kind, string name,
        IReadOnlyList<string> typeParams, IReadOnlyList<ExampleBlockSyntax> examples, SourceLocation location)
    {
        emitted.Add(new SyntaxEmittedType(name, module, moduleName, location, $"the {kind} '{name}'", true, typeParams.Count));
    }

    private static bool HasVerifyOrClaim(ModuleSyntax module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDeclarationSyntax fn when fn.VerifyBlocks.Count > 0 || fn.ForallBlocks.Count > 0:
                    return true;
                case TypeAliasDeclarationSyntax alias when alias.VerifyBlocks.Count > 0:
                    return true;
                case RecordDeclarationSyntax r when r.Examples.Count > 0:
                    return true;
                case RecordDeclarationSyntax { Transitions: { } rt } when rt.VerifyBlocks.Count > 0 || rt.ForallBlocks.Count > 0:
                    return true;
                case UnionDeclarationSyntax { Transitions: { } ut } when ut.VerifyBlocks.Count > 0 || ut.ForallBlocks.Count > 0:
                    return true;
            }
        }
        return false;
    }
}
