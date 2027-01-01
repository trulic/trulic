using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Lowering.TransitionPolicy;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class TransitionOwnership
{
    public sealed record Governor(
        ParsedModule Module,
        RecordDeclarationSyntax Host,
        string HostName,
        IReadOnlyList<FieldDeclarationSyntax> Fields,
        ParsedModule UnionModule,
        UnionDeclarationSyntax Union);

    public sealed record SyntaxGovernor(
        ModuleSyntax Module,
        RecordDeclarationSyntax Host,
        string HostName,
        IReadOnlyList<FieldDeclarationSyntax> Fields,
        ModuleSyntax UnionModule,
        UnionDeclarationSyntax Union);

    public static TransitionsBlockSyntax? BlockOf(DeclarationSyntax host) => host switch
    {
        UnionDeclarationSyntax u => u.Transitions,
        RecordDeclarationSyntax r => r.Transitions,
        _ => null,
    };

    internal static Hir.BoundTransitions? BlockOf(Hir.BoundDecl host) => host switch
    {
        Hir.BoundUnionDecl u => u.Transitions,
        Hir.BoundRecordDecl r => r.Transitions,
        _ => null,
    };

    public static string Key(ParsedModule module, UnionDeclarationSyntax union) =>
        module.Name + "." + (union.Name ?? "");

    public static string Key(ModuleSyntax module, UnionDeclarationSyntax union) =>
        (module.Name ?? "") + "." + (union.Name ?? "");

    internal static string Key(Hir.BoundModule module, Hir.BoundUnionDecl union) => module.Name + "." + union.Name;

    public static (ParsedModule Module, UnionDeclarationSyntax Union)? GovernedUnion(
        ParsedModule module,
        IReadOnlyList<FieldDeclarationSyntax> fields,
        TransitionsBlockSyntax? transitions,
        IReadOnlyDictionary<string, ParsedModule> moduleLookup)
    {
        if (transitions?.TargetField is not { } field
            || fields.FirstOrDefault(f => string.Equals(f.Name, field, StringComparison.Ordinal))?.Type?.Name is not { Length: > 0 } typeName)
            return null;
        return UnionNamed(module, typeName, moduleLookup);
    }

    public static (ParsedModule Module, UnionDeclarationSyntax Union)? UnionNamed(
        ParsedModule module, string typeName, IReadOnlyDictionary<string, ParsedModule> moduleLookup)
    {
        var dot = typeName.LastIndexOf('.');
        var simple = dot >= 0 ? typeName.Substring(dot + 1) : typeName;
        if (VariantDomains.TypeDeclaringModule(module, simple, moduleLookup) is not { } declaring
            || VariantDomains.TryModuleSyntax(declaring) is not { } declaringSyntax
            || declaringSyntax.Declarations.FirstOrDefault(d => string.Equals(DeclaredTypeName(d), simple, StringComparison.Ordinal))
                is not UnionDeclarationSyntax union)
            return null;
        return (declaring, union);
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<Governor>> Governors(IReadOnlyList<ParsedModule> modules)
    {
        var lookup = ModuleVisibility.BuildModuleLookup(modules);
        var byUnion = new Dictionary<string, List<Governor>>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
                continue;
            foreach (var declaration in syntax.Declarations)
            {
                if (declaration is not RecordDeclarationSyntax { Name: { } name, Transitions: { } block } record
                    || GovernedUnion(module, record.Fields, block, lookup) is not { } governed)
                    continue;
                var key = Key(governed.Module, governed.Union);
                if (!byUnion.TryGetValue(key, out var list))
                    byUnion[key] = list = [];
                list.Add(new Governor(module, record, name, record.Fields, governed.Module, governed.Union));
            }
        }
        return byUnion.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<Governor>)pair.Value, StringComparer.Ordinal);
    }

    public static (ModuleSyntax Module, UnionDeclarationSyntax Union)? GovernedUnion(
        ModuleSyntax module,
        IReadOnlyList<FieldDeclarationSyntax> fields,
        TransitionsBlockSyntax? transitions,
        IReadOnlyDictionary<string, ModuleSyntax> moduleLookup)
    {
        if (transitions?.TargetField is not { } field
            || fields.FirstOrDefault(f => string.Equals(f.Name, field, StringComparison.Ordinal))?.Type?.Name is not { Length: > 0 } typeName)
            return null;
        return UnionNamed(module, typeName, moduleLookup);
    }

    public static (ModuleSyntax Module, UnionDeclarationSyntax Union)? UnionNamed(
        ModuleSyntax module,
        string typeName,
        IReadOnlyDictionary<string, ModuleSyntax> moduleLookup)
    {
        var dot = typeName.LastIndexOf('.');
        var simple = dot >= 0 ? typeName.Substring(dot + 1) : typeName;
        if (TypeDeclaringModule(module, simple, moduleLookup) is not { } declaring
            || declaring.Declarations.FirstOrDefault(d => string.Equals(DeclaredTypeName(d), simple, StringComparison.Ordinal))
                is not UnionDeclarationSyntax union)
            return null;
        return (declaring, union);
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<SyntaxGovernor>> Governors(IReadOnlyList<ModuleSyntax> modules)
    {
        var lookup = new Dictionary<string, ModuleSyntax>(modules.Count, StringComparer.Ordinal);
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
                if (declaration is not RecordDeclarationSyntax { Name: { } name, Transitions: { } block } record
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

    internal static ModuleSyntax? TypeDeclaringModule(
        ModuleSyntax owner,
        string name,
        IReadOnlyDictionary<string, ModuleSyntax> moduleLookup) =>
        ResolveTypeOwnership(owner, name, moduleLookup).Declaring;

    internal static (ModuleSyntax? Declaring, bool IsAccessible, bool HasVisibleContest) ResolveTypeOwnership(
        ModuleSyntax owner,
        string name,
        IReadOnlyDictionary<string, ModuleSyntax> moduleLookup)
    {
        if (owner.Declarations.FirstOrDefault(d => string.Equals(DeclaredTypeName(d), name, StringComparison.Ordinal)) is not null)
            return (owner, true, false);
        ModuleSyntax? recovery = null;
        ModuleSyntax? firstVisible = null;
        var visible = new HashSet<ModuleSyntax>();
        var inaccessible = new HashSet<ModuleSyntax>();
        foreach (var import in owner.Imports)
        {
            if (import.ModulePath is not { } path
                || !moduleLookup.TryGetValue(path, out var imported)
                || ReferenceEquals(imported, owner)
                || (import.TypeList.Count > 0 && !import.TypeList.Contains(name, StringComparer.Ordinal)))
                continue;
            foreach (var declaration in imported.Declarations)
            {
                if (!string.Equals(DeclaredTypeName(declaration), name, StringComparison.Ordinal))
                    continue;
                recovery ??= imported;
                if (declaration.Visibility.IsImportable())
                {
                    firstVisible ??= imported;
                    visible.Add(imported);
                }
                else
                {
                    inaccessible.Add(imported);
                }
            }
        }
        if (visible.Count == 1) return (firstVisible, true, false);
        if (visible.Count > 1) return (firstVisible, false, true);
        return inaccessible.Count == 1 ? (inaccessible.Single(), false, false) : (recovery, false, false);
    }

    internal static string? DeclaredTypeName(DeclarationSyntax declaration) => declaration switch
    {
        RecordDeclarationSyntax r => r.Name,
        UnionDeclarationSyntax u => u.Name,
        EnumDeclarationSyntax en => en.Name,
        ErrorDeclarationSyntax er => er.Name,
        TraitDeclarationSyntax t => t.Name,
        TypeAliasDeclarationSyntax a => a.Name,
        TagDeclarationSyntax g => g.Name,
        _ => null,
    };

    public static bool IsStatusColumn(UnionDeclarationSyntax union, bool governedByAShape) =>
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

    public static bool CommandsAreNamed(TransitionsBlockSyntax block) =>
        block.Entries.Select(e => e.Name ?? "").Distinct(StringComparer.Ordinal).Count() == block.Entries.Count;

    internal static bool CommandsAreNamed(Hir.BoundTransitions block) =>
        block.Decorating
            ? block.Lent.Select(e => e.Name).Distinct(StringComparer.Ordinal).Count() == block.Lent.Length
            : block.Entries.Select(e => e.Name).Distinct(StringComparer.Ordinal).Count() == block.Entries.Length;

    public const string CommandUnion = "Command";

    public static bool GeneratesCommands(TransitionsBlockSyntax block, IReadOnlyList<string> typeParams, bool decorated = false) =>
        TransitionPolicyFunctions.GeneratesCommands(typeParams.Count != 0, block.Entries.Count > 0,
            CommandsAreNamed(block), decorated);

    internal static bool GeneratesCommands(Hir.BoundTransitions block, IReadOnlyList<string> typeParams) =>
        TransitionPolicyFunctions.GeneratesCommands(typeParams.Count != 0,
            (block.Decorating ? block.Lent.Length : block.Entries.Length) > 0, CommandsAreNamed(block), block.Decorated);

    public static bool GeneratesInitial(TransitionsBlockSyntax block, IReadOnlyList<string> typeParams) =>
        TransitionPolicyFunctions.GeneratesInitial(typeParams.Count != 0, block.InitRecord is not null);

    internal static bool GeneratesInitial(Hir.BoundTransitions block, IReadOnlyList<string> typeParams) =>
        TransitionPolicyFunctions.GeneratesInitial(typeParams.Count != 0, block.InitRecord is not null);

    public static readonly IReadOnlyList<string> StatusColumnMembers = ["Name", "Parse"];
}
