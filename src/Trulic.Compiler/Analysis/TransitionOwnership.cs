using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class TransitionOwnership
{
    public sealed record Governor(
        ModuleDecl Module,
        AstNode Host,
        string HostName,
        IReadOnlyList<FieldDecl> Fields,
        ModuleDecl UnionModule,
        UnionDecl Union);

    public sealed record SyntaxGovernor(
        Syntax.Views.ModuleSyntax Module,
        Syntax.Views.RecordDeclarationSyntax Host,
        string HostName,
        IReadOnlyList<Syntax.Views.FieldDeclarationSyntax> Fields,
        Syntax.Views.ModuleSyntax UnionModule,
        Syntax.Views.UnionDeclarationSyntax Union);

    public static TransitionsBlock? BlockOf(AstNode host) => host switch
    {
        UnionDecl u => u.Transitions,
        ShapeDecl s => s.Transitions,
        EntityDecl e => e.Transitions,
        _ => null,
    };

    public static Syntax.Views.TransitionsBlockSyntax? BlockOf(Syntax.Views.DeclarationSyntax host) => host switch
    {
        Syntax.Views.UnionDeclarationSyntax u => u.Transitions,
        Syntax.Views.RecordDeclarationSyntax r => r.Transitions,
        _ => null,
    };

    internal static Hir.BoundTransitions? BlockOf(Hir.BoundDecl host) => host switch
    {
        Hir.BoundUnionDecl u => u.Transitions,
        Hir.BoundRecordDecl r => r.Transitions,
        _ => null,
    };

    public static string Key(ModuleDecl module, UnionDecl union) => module.Name + "." + union.Name;

    public static string Key(Syntax.Views.ModuleSyntax module, Syntax.Views.UnionDeclarationSyntax union) =>
        (module.Name ?? "") + "." + (union.Name ?? "");

    internal static string Key(Hir.BoundModule module, Hir.BoundUnionDecl union) => module.Name + "." + union.Name;

    public static (ModuleDecl Module, UnionDecl Union)? GovernedUnion(
        ModuleDecl module,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock? transitions,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        if (transitions?.TargetField is not { } field
            || fields.FirstOrDefault(f => f.Name == field)?.Type.Name is not { } typeName)
            return null;
        return UnionNamed(module, typeName, moduleLookup);
    }

    public static (ModuleDecl Module, UnionDecl Union)? UnionNamed(
        ModuleDecl module, string typeName, IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        var simple = typeName.IndexOf('.') >= 0 ? typeName.Substring(typeName.LastIndexOf('.') + 1) : typeName;
        if (VariantDomains.TypeDeclaringModule(module, simple, moduleLookup) is not { } declaring
            || declaring.Declarations.FirstOrDefault(d => VariantDomains.DeclaredTypeName(d) == simple) is not UnionDecl union)
            return null;
        return (declaring, union);
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<Governor>> Governors(IReadOnlyList<ModuleDecl> modules)
    {
        var lookup = ModuleVisibility.BuildModuleLookup(modules);
        var byUnion = new Dictionary<string, List<Governor>>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            foreach (var declaration in module.Declarations)
            {
                var (name, fields, block) = declaration switch
                {
                    ShapeDecl s => (s.Name, s.Fields, s.Transitions),
                    EntityDecl e => (e.Name, e.Fields, e.Transitions),
                    _ => (null, null, null),
                };
                if (name is null || block is null
                    || GovernedUnion(module, fields!, block, lookup) is not { } governed)
                    continue;
                var key = Key(governed.Module, governed.Union);
                if (!byUnion.TryGetValue(key, out var list))
                    byUnion[key] = list = [];
                list.Add(new Governor(module, declaration, name, fields!, governed.Module, governed.Union));
            }
        }
        return byUnion.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<Governor>)pair.Value, StringComparer.Ordinal);
    }

    public static (Syntax.Views.ModuleSyntax Module, Syntax.Views.UnionDeclarationSyntax Union)? GovernedUnion(
        Syntax.Views.ModuleSyntax module,
        IReadOnlyList<Syntax.Views.FieldDeclarationSyntax> fields,
        Syntax.Views.TransitionsBlockSyntax? transitions,
        IReadOnlyDictionary<string, Syntax.Views.ModuleSyntax> moduleLookup)
    {
        if (transitions?.TargetField is not { } field
            || fields.FirstOrDefault(f => f.Name == field)?.Type?.Name is not { } typeName)
            return null;
        return UnionNamed(module, typeName, moduleLookup);
    }

    public static (Syntax.Views.ModuleSyntax Module, Syntax.Views.UnionDeclarationSyntax Union)? UnionNamed(
        Syntax.Views.ModuleSyntax module,
        string typeName,
        IReadOnlyDictionary<string, Syntax.Views.ModuleSyntax> moduleLookup)
    {
        var simple = typeName.IndexOf('.') >= 0 ? typeName.Substring(typeName.LastIndexOf('.') + 1) : typeName;
        if (TypeDeclaringModule(module, simple, moduleLookup) is not { } declaring
            || declaring.Declarations.FirstOrDefault(d => DeclaredTypeName(d) == simple) is not Syntax.Views.UnionDeclarationSyntax union)
            return null;
        return (declaring, union);
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<SyntaxGovernor>> Governors(IReadOnlyList<Syntax.Views.ModuleSyntax> modules)
    {
        var lookup = new Dictionary<string, Syntax.Views.ModuleSyntax>(modules.Count, StringComparer.Ordinal);
        foreach (var m in modules)
        {
            if (m.Name is { } moduleName && !lookup.ContainsKey(moduleName))
                lookup[moduleName] = m;
        }
        var byUnion = new Dictionary<string, List<SyntaxGovernor>>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            foreach (var declaration in module.Declarations)
            {
                if (declaration is not Syntax.Views.RecordDeclarationSyntax { Name: { } name, Transitions: { } block } record
                    || GovernedUnion(module, record.Fields, block, lookup) is not { } governed)
                    continue;
                var key = Key(governed.Module, governed.Union);
                if (!byUnion.TryGetValue(key, out var list))
                    byUnion[key] = list = [];
                list.Add(new SyntaxGovernor(module, record, name, record.Fields, governed.Module, governed.Union));
            }
        }
        return byUnion.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<SyntaxGovernor>)pair.Value, StringComparer.Ordinal);
    }

    internal static Syntax.Views.ModuleSyntax? TypeDeclaringModule(
        Syntax.Views.ModuleSyntax owner,
        string name,
        IReadOnlyDictionary<string, Syntax.Views.ModuleSyntax> moduleLookup) =>
        ResolveTypeOwnership(owner, name, moduleLookup).Declaring;

    internal static (Syntax.Views.ModuleSyntax? Declaring, bool IsAccessible, bool HasVisibleContest) ResolveTypeOwnership(
        Syntax.Views.ModuleSyntax owner,
        string name,
        IReadOnlyDictionary<string, Syntax.Views.ModuleSyntax> moduleLookup)
    {
        if (owner.Declarations.FirstOrDefault(d => DeclaredTypeName(d) == name) is not null)
            return (owner, true, false);
        Syntax.Views.ModuleSyntax? recovery = null;
        var visible = new HashSet<Syntax.Views.ModuleSyntax>();
        var inaccessible = new HashSet<Syntax.Views.ModuleSyntax>();
        foreach (var import in owner.Imports)
        {
            if (import.ModulePath is not { } path
                || !moduleLookup.TryGetValue(path, out var imported)
                || ReferenceEquals(imported, owner)
                || (import.TypeList.Count > 0 && !import.TypeList.Contains(name, StringComparer.Ordinal)))
                continue;
            foreach (var declaration in imported.Declarations)
            {
                if (DeclaredTypeName(declaration) != name)
                    continue;
                recovery ??= imported;
                (declaration.Visibility.IsImportable() ? visible : inaccessible).Add(imported);
            }
        }
        if (visible.Count == 1) return (visible.Single(), true, false);
        if (visible.Count > 1) return (recovery, false, true);
        return inaccessible.Count == 1 ? (inaccessible.Single(), false, false) : (recovery, false, false);
    }

    internal static string? DeclaredTypeName(Syntax.Views.DeclarationSyntax declaration) => declaration switch
    {
        Syntax.Views.RecordDeclarationSyntax r => r.Name,
        Syntax.Views.UnionDeclarationSyntax u => u.Name,
        Syntax.Views.EnumDeclarationSyntax en => en.Name,
        Syntax.Views.ErrorDeclarationSyntax er => er.Name,
        Syntax.Views.TraitDeclarationSyntax t => t.Name,
        Syntax.Views.TypeAliasDeclarationSyntax a => a.Name,
        Syntax.Views.TagDeclarationSyntax g => g.Name,
        _ => null,
    };

    public static bool IsStatusColumn(UnionDecl union, bool governedByAShape) =>
        union.TypeParams.Count == 0
        && union.TypeCases.Count == 0
        && union.Variants.Count > 0
        && union.Variants.All(v => v.Fields.Count == 0)
        && (union.Transitions is not null || governedByAShape);

    public static bool IsStatusColumn(Syntax.Views.UnionDeclarationSyntax union, bool governedByAShape) =>
        union.TypeParams.Count == 0
        && union.TypeCases.Count == 0
        && union.Variants.Count > 0
        && union.Variants.All(v => v.Fields.Count == 0)
        && (union.Transitions is not null || governedByAShape);

    internal static bool IsStatusColumn(Hir.BoundUnionDecl union, bool governedByAShape) =>
        union.TypeParameters.Length == 0
        && union.TypeCases.Length == 0
        && union.Variants.Length > 0
        && union.Variants.All(v => v.Fields.Length == 0)
        && (union.Transitions is not null || governedByAShape);

    public static string CanName(string entry) => "Can" + entry;

    public static bool CommandsAreNamed(TransitionsBlock block) =>
        block.Entries.Select(e => e.Name).Distinct(StringComparer.Ordinal).Count() == block.Entries.Count;

    public static bool CommandsAreNamed(Syntax.Views.TransitionsBlockSyntax block) =>
        block.Entries.Select(e => e.Name ?? "").Distinct(StringComparer.Ordinal).Count() == block.Entries.Count;

    internal static bool CommandsAreNamed(Hir.BoundTransitions block) =>
        block.Decorating
            ? block.Lent.Select(e => e.Name).Distinct(StringComparer.Ordinal).Count() == block.Lent.Length
            : block.Entries.Select(e => e.Name).Distinct(StringComparer.Ordinal).Count() == block.Entries.Length;

    public const string CommandUnion = "Command";

    public static bool GeneratesCommands(TransitionsBlock block, IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 && block.Entries.Count > 0 && CommandsAreNamed(block) && !block.Decorated;

    public static bool GeneratesCommands(Syntax.Views.TransitionsBlockSyntax block, IReadOnlyList<string> typeParams, bool decorated = false) =>
        typeParams.Count == 0 && block.Entries.Count > 0 && CommandsAreNamed(block) && !decorated;

    internal static bool GeneratesCommands(Hir.BoundTransitions block, IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0
        && (block.Decorating ? block.Lent.Length : block.Entries.Length) > 0
        && CommandsAreNamed(block)
        && !block.Decorated;

    public static bool GeneratesInitial(TransitionsBlock block, IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 && block.InitRecord is not null;

    public static bool GeneratesInitial(Syntax.Views.TransitionsBlockSyntax block, IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 && block.InitRecord is not null;

    internal static bool GeneratesInitial(Hir.BoundTransitions block, IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 && block.InitRecord is not null;

    public static readonly IReadOnlyList<string> StatusColumnMembers = ["Name", "Parse"];
}
