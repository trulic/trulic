using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>What a module of a module set sees: the set by name, the declarations its own body and its imports make
/// visible, and which functions of the set emit events.</summary>
internal static class ModuleVisibility
{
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
        ModuleDecl module)
    {
        foreach (var declaration in module.Declarations)
        {
            (string Name, TypeDeclarationKind? Kind, IReadOnlyList<string> TypeParameters)? declared = declaration switch
            {
                ShapeDecl shape => (shape.Name, TypeDeclarationKind.Shape, shape.TypeParams),
                EntityDecl entity => (entity.Name, TypeDeclarationKind.Entity, entity.TypeParams),
                UnionDecl union => (union.Name, TypeDeclarationKind.Union, union.TypeParams),
                ErrorDecl error => (error.Name, TypeDeclarationKind.Error, []),
                EnumDecl @enum => (@enum.Name, TypeDeclarationKind.Enum, []),
                TypeAliasDecl alias => (alias.Name, TypeDeclarationKind.Alias, []),
                TraitDecl trait => (trait.Name, TypeDeclarationKind.Trait, []),
                FunctionDecl function => (function.Name, null, []),
                _ => null,
            };
            if (declared is { } found)
                yield return found;
        }
    }

    /// <summary>The names of the traits <paramref name="modules"/> declare.</summary>
    public static ISet<string> TraitNamesIn(IEnumerable<ModuleDecl> modules) =>
        new HashSet<string>(modules.SelectMany(module => module.Declarations).OfType<TraitDecl>().Select(trait => trait.Name), StringComparer.Ordinal);

    /// <summary>Whether each function of <paramref name="modules"/>, by module and name, emits events.</summary>
    public static IReadOnlyDictionary<(string Module, string Function), bool> BuildCalleeEmits(
        IReadOnlyList<ModuleDecl> modules)
    {
        var emits = new Dictionary<(string Module, string Function), bool>();
        var lookup = BuildModuleLookup(modules);
        foreach (var scoped in modules)
        {
            var emitting = IntentInferrer.InferEmits(scoped, modules, lookup);
            foreach (var declared in scoped.Declarations.OfType<FunctionDecl>())
            {
                var key = (scoped.Name, declared.Name);
                if (!emits.ContainsKey(key))
                    emits[key] = emitting.ContainsKey(declared.Name);
            }
        }
        return emits;
    }

    /// <summary>The declarations <paramref name="module"/> sees, each with the module that declares it: its own, then
    /// the importable declarations of each module it imports, filtered by a selective import's list.</summary>
    public static IEnumerable<(AstNode Decl, ModuleDecl Owner)> VisibleDeclarations(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup)
    {
        foreach (var decl in module.Declarations)
            yield return (decl, module);

        var lookup = moduleLookup
            ?? (allModules is not null ? BuildModuleLookup(allModules) : null);
        if (lookup is null)
            yield break;

        foreach (var import in module.Imports)
        {
            if (!lookup.TryGetValue(import.ModulePath, out var imported)
                || ReferenceEquals(imported, module))
                continue;
            var filter = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;
            foreach (var decl in imported.Declarations)
                if ((filter is null || filter.Contains(DeclaredName(decl) ?? string.Empty))
                    && VisibilityRules.IsImportable(decl))
                    yield return (decl, imported);
        }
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
            if (decl is FunctionDecl { Kind: FunctionKind.Contextual } contextual
                && contextual.Capabilities.Count > 0
                && !capabilities.ContainsKey(contextual.Name))
            {
                capabilities[contextual.Name] = contextual.Capabilities;
            }
        }
        return capabilities;
    }

    private static string? DeclaredName(AstNode decl) => decl switch
    {
        ShapeDecl s => s.Name,
        EntityDecl e => e.Name,
        TraitDecl t => t.Name,
        TypeAliasDecl a => a.Name,
        FunctionDecl f => f.Name,
        _ => null,
    };
}
