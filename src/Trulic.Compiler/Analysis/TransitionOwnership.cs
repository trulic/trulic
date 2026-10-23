using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Who owns a union's graph (#744, Q5). A union declares its graph once: in
/// its own <c>transitions</c> block, or in one shape's or entity's
/// <c>transitions on Field</c> block. When the union declares it, a shape
/// block over the union adds clauses only and the union is DECORATED: it
/// generates questions (<c>Can</c>, <c>IsTerminal</c>) and the shape
/// generates the producers (entries, <c>Apply</c>).
/// </summary>
public static class TransitionOwnership
{
    /// <summary>A shape's or an entity's <c>transitions on Field</c> block.</summary>
    public sealed record Governor(
        ModuleDecl Module,
        AstNode Host,
        string HostName,
        IReadOnlyList<FieldDecl> Fields,
        TransitionsBlock Block,
        ModuleDecl UnionModule,
        UnionDecl Union);

    /// <summary>The key of a union across modules: <c>Module.Union</c>.</summary>
    public static string Key(ModuleDecl module, UnionDecl union) => module.Name + "." + union.Name;

    /// <summary>
    /// The union a shape or entity block governs and the module that declares
    /// it, found by the variant-domain owner's visibility walk; null when the
    /// block governs no field or the field's type is no visible union.
    /// </summary>
    public static (ModuleDecl Module, UnionDecl Union)? GovernedUnion(
        ModuleDecl module,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock? transitions,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
        if (transitions?.TargetField is not { } field
            || fields.FirstOrDefault(f => f.Name == field)?.Type.Name is not { } typeName)
            return null;
        var simple = typeName.Contains('.') ? typeName.Substring(typeName.LastIndexOf('.') + 1) : typeName;
        if (VariantDomains.TypeDeclaringModule(module, simple, moduleLookup) is not { } declaring
            || declaring.Declarations.FirstOrDefault(d => VariantDomains.DeclaredTypeName(d) == simple) is not UnionDecl union)
            return null;
        return (declaring, union);
    }

    /// <summary>Every shape and entity block of <paramref name="modules"/>, by the key of the union it governs.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<Governor>> Governors(IReadOnlyList<ModuleDecl> modules)
    {
        var lookup = UfcsRewriter.BuildModuleLookup(modules);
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
                list.Add(new Governor(module, declaration, name, fields!, block, governed.Module, governed.Union));
            }
        }
        return byUnion.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<Governor>)pair.Value, StringComparer.Ordinal);
    }

    /// <summary>
    /// Whether a union's values are a status column (#744): its variants carry
    /// no payload, it takes no type parameters, and a graph governs it, its
    /// own or a shape's. Such a union generates <c>Parse(string)</c> and
    /// <c>Name</c>.
    /// </summary>
    public static bool IsStatusColumn(UnionDecl union, bool governedByAShape) =>
        union.TypeParams.Count == 0
        && union.Variants.Count > 0
        && union.Variants.All(v => v.Fields.Count == 0)
        && (union.Transitions is not null || governedByAShape);

    /// <summary>The question a transition generates: <c>Can</c> and its name.</summary>
    public static string CanName(string entry) => "Can" + entry;

    /// <summary>The name of the nested command union a block generates.</summary>
    public const string CommandUnion = "Command";

    /// <summary>The members a status-column union generates, which no variant may take.</summary>
    public static readonly IReadOnlyList<string> StatusColumnMembers = ["Name", "Parse"];
}
