using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

/// <summary>What a module of a module set sees: the set by name, the declarations its own body and its imports make
/// visible, and which functions of the set emit events.</summary>
internal static class ModuleVisibility
{
    /// <summary>The modules of <paramref name="modules"/> by name; the first module of a name wins.</summary>
    public static IReadOnlyDictionary<string, ModuleSyntax> BuildModuleLookup(IReadOnlyList<ModuleSyntax> modules)
    {
        var lookup = new Dictionary<string, ModuleSyntax>(modules.Count, StringComparer.Ordinal);
        foreach (var m in modules)
        {
            if (m.Name is { } name && !lookup.ContainsKey(name))
                lookup[name] = m;
        }
        return lookup;
    }

    /// <summary>The modules of <paramref name="modules"/> by name; the first module of a name wins.</summary>
    public static IReadOnlyDictionary<string, ModuleDecl> BuildModuleLookup(IReadOnlyList<ModuleDecl> modules)
    {
        var lookup = new Dictionary<string, ModuleDecl>(modules.Count, StringComparer.Ordinal);
        foreach (var m in modules)
        {
            if (!lookup.ContainsKey(m.Name))
                lookup[m.Name] = m;
        }
        return lookup;
    }

    /// <summary>The types and functions <paramref name="module"/> declares, in declaration order: each by name, with its
    /// kind (null for a function) and its type parameters.</summary>
    public static IEnumerable<(string Name, TypeDeclarationKind? Kind, IReadOnlyList<string> TypeParameters)> DeclaredNamesIn(
        ModuleSyntax module)
    {
        foreach (var declaration in module.Declarations)
        {
            (string Name, TypeDeclarationKind? Kind, IReadOnlyList<string> TypeParameters)? declared = declaration switch
            {
                ShapeDeclarationSyntax { Name: { } name } shape => (name, TypeDeclarationKind.Shape, shape.TypeParams),
                EntityDeclarationSyntax { Name: { } name } entity => (name, TypeDeclarationKind.Entity, entity.TypeParams),
                UnionDeclarationSyntax { Name: { } name } union => (name, TypeDeclarationKind.Union, union.TypeParams),
                ErrorDeclarationSyntax { Name: { } name } => (name, TypeDeclarationKind.Error, []),
                EnumDeclarationSyntax { Name: { } name } => (name, TypeDeclarationKind.Enum, []),
                TypeAliasDeclarationSyntax { Name: { } name } => (name, TypeDeclarationKind.Alias, []),
                TraitDeclarationSyntax { Name: { } name } => (name, TypeDeclarationKind.Trait, []),
                FunctionDeclarationSyntax { Name: { } name } => (name, null, []),
                _ => null,
            };
            if (declared is { } found)
                yield return found;
        }
    }

    /// <summary>The types and functions <paramref name="module"/> declares, in declaration order: each by name, with its
    /// kind (null for a function) and its type parameters.</summary>
    public static IEnumerable<(string Name, TypeDeclarationKind? Kind, IReadOnlyList<string> TypeParameters)> DeclaredNamesIn(
        ModuleDecl module) =>
        VariantDomains.TryModuleSyntax(module) is { } syntax
            ? DeclaredNamesIn(syntax)
            : [];

    /// <summary>The names of the traits <paramref name="modules"/> declare.</summary>
    public static ISet<string> TraitNamesIn(IEnumerable<ModuleSyntax> modules) =>
        new HashSet<string>(
            modules.SelectMany(module => module.Declarations)
                .OfType<TraitDeclarationSyntax>()
                .Select(trait => trait.Name)
                .OfType<string>(),
            StringComparer.Ordinal);

    /// <summary>The names of the traits <paramref name="modules"/> declare.</summary>
    public static ISet<string> TraitNamesIn(IEnumerable<ModuleDecl> modules)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
                continue;
            foreach (var declaration in syntax.Declarations)
                if (declaration is TraitDeclarationSyntax { Name: { } name })
                    names.Add(name);
        }
        return names;
    }

    /// <summary>Whether each function of <paramref name="modules"/>, by module and name, emits events.</summary>
    public static IReadOnlyDictionary<(string Module, string Function), bool> BuildCalleeEmits(
        IReadOnlyList<ModuleDecl> modules)
    {
        var emits = new Dictionary<(string Module, string Function), bool>();
        var lookup = BuildModuleLookup(modules);
        foreach (var scoped in modules)
        {
            var emitting = IntentInferrer.InferEmits(scoped, modules, lookup);
            foreach (var entry in DeclaredNamesIn(scoped))
            {
                if (entry.Kind is not null)
                    continue;
                var key = (scoped.Name, entry.Name);
                if (!emits.ContainsKey(key))
                    emits[key] = emitting.ContainsKey(entry.Name);
            }
        }
        return emits;
    }

    /// <summary>The declarations <paramref name="module"/> sees, each with the module that declares it: its own, then
    /// the importable declarations of each module it imports, filtered by a selective import's list.</summary>
    public static IEnumerable<(DeclarationSyntax Decl, ModuleSyntax Owner)> VisibleDeclarations(
        ModuleSyntax module,
        IReadOnlyList<ModuleSyntax>? allModules,
        IReadOnlyDictionary<string, ModuleSyntax>? moduleLookup)
    {
        foreach (var decl in module.Declarations)
            yield return (decl, module);

        var lookup = moduleLookup
            ?? (allModules is not null ? BuildModuleLookup(allModules) : null);
        if (lookup is null)
            yield break;

        foreach (var import in module.Imports)
        {
            if (import.ModulePath is not { } path
                || !lookup.TryGetValue(path, out var imported)
                || ReferenceEquals(imported, module))
                continue;
            var filter = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;
            foreach (var decl in imported.Declarations)
                if ((filter is null || filter.Contains(DeclaredName(decl) ?? string.Empty))
                    && decl.Visibility.IsImportable())
                    yield return (decl, imported);
        }
    }

    /// <summary>The declarations <paramref name="module"/> sees, each with the module that declares it: its own, then
    /// the importable declarations of each module it imports, filtered by a selective import's list.</summary>
    public static IEnumerable<(DeclarationSyntax Decl, ModuleDecl Owner)> VisibleDeclarations(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
            yield break;
        foreach (var decl in syntax.Declarations)
            yield return (decl, module);

        var lookup = moduleLookup
            ?? (allModules is not null ? BuildModuleLookup(allModules) : null);
        if (lookup is null)
            yield break;

        foreach (var import in syntax.Imports)
        {
            if (import.ModulePath is not { } path
                || !lookup.TryGetValue(path, out var imported)
                || ReferenceEquals(imported, module)
                || VariantDomains.TryModuleSyntax(imported) is not { } importedSyntax)
                continue;
            var filter = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;
            foreach (var decl in importedSyntax.Declarations)
                if ((filter is null || filter.Contains(DeclaredName(decl) ?? string.Empty))
                    && decl.Visibility.IsImportable())
                    yield return (decl, imported);
        }
    }

    /// <summary>The capabilities each contextual function <paramref name="module"/> sees takes, by name.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> VisibleCalleeCapabilities(
        ModuleSyntax module,
        IReadOnlyList<ModuleSyntax>? allModules,
        IReadOnlyDictionary<string, ModuleSyntax>? moduleLookup)
    {
        var capabilities = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (decl, _) in VisibleDeclarations(module, allModules, moduleLookup))
        {
            if (decl is FunctionDeclarationSyntax { FunctionKind: FunctionKind.Contextual, Name: { } name } contextual
                && contextual.Capabilities.Count > 0
                && !capabilities.ContainsKey(name))
            {
                capabilities[name] = contextual.Capabilities;
            }
        }
        return capabilities;
    }

    /// <summary>The capabilities each contextual function <paramref name="module"/> sees takes, by name.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> VisibleCalleeCapabilities(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        var capabilities = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (decl, _) in VisibleDeclarations(module, allModules, moduleLookup))
        {
            if (decl is FunctionDeclarationSyntax { FunctionKind: FunctionKind.Contextual, Name: { } name } contextual
                && contextual.Capabilities.Count > 0
                && !capabilities.ContainsKey(name))
            {
                capabilities[name] = contextual.Capabilities;
            }
        }
        return capabilities;
    }

    private static string? DeclaredName(DeclarationSyntax decl) => decl switch
    {
        ShapeDeclarationSyntax s => s.Name,
        EntityDeclarationSyntax e => e.Name,
        TraitDeclarationSyntax t => t.Name,
        TypeAliasDeclarationSyntax a => a.Name,
        FunctionDeclarationSyntax f => f.Name,
        _ => null,
    };
}
