using Trulic.Compiler.Ast;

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

    public static TransitionsBlock? BlockOf(AstNode host) => host switch
    {
        UnionDecl u => u.Transitions,
        ShapeDecl s => s.Transitions,
        EntityDecl e => e.Transitions,
        _ => null,
    };

    public static string Key(ModuleDecl module, UnionDecl union) => module.Name + "." + union.Name;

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
        var simple = typeName.Contains('.') ? typeName.Substring(typeName.LastIndexOf('.') + 1) : typeName;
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

    public static bool IsStatusColumn(UnionDecl union, bool governedByAShape) =>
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

    public const string CommandUnion = "Command";

    public static bool GeneratesCommands(TransitionsBlock block, IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 && block.Entries.Count > 0 && CommandsAreNamed(block) && !block.Decorated;

    public static bool GeneratesInitial(TransitionsBlock block, IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 && block.InitRecord is not null;

    public static readonly IReadOnlyList<string> StatusColumnMembers = ["Name", "Parse"];
}
