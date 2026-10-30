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
    /// <summary>A shape's or an entity's <c>transitions on Field</c> block,
    /// read off <see cref="Host"/> by <see cref="BlockOf"/>. (The record holds
    /// no block of its own: the AST gate counts every type that carries one.)</summary>
    public sealed record Governor(
        ModuleDecl Module,
        AstNode Host,
        string HostName,
        IReadOnlyList<FieldDecl> Fields,
        ModuleDecl UnionModule,
        UnionDecl Union);

    /// <summary>The <c>transitions</c> block a union, shape or entity declares, or null.</summary>
    public static TransitionsBlock? BlockOf(AstNode host) => host switch
    {
        UnionDecl u => u.Transitions,
        ShapeDecl s => s.Transitions,
        EntityDecl e => e.Transitions,
        _ => null,
    };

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
        return UnionNamed(module, typeName, moduleLookup);
    }

    /// <summary>The visible union <paramref name="typeName"/> names from
    /// <paramref name="module"/> and the module that declares it, or null.</summary>
    public static (ModuleDecl Module, UnionDecl Union)? UnionNamed(
        ModuleDecl module, string typeName, IReadOnlyDictionary<string, ModuleDecl> moduleLookup)
    {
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
                list.Add(new Governor(module, declaration, name, fields!, governed.Module, governed.Union));
            }
        }
        return byUnion.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<Governor>)pair.Value, StringComparer.Ordinal);
    }

    /// <summary>
    /// Whether a union's values are a status column (#744): its variants carry
    /// no payload, it takes no type parameters, and a graph governs it, its
    /// own or a shape's. Such a union generates <c>Parse(string)</c> and
    /// <c>Name</c>. A union with type cases is none (#1241): a type case
    /// holds a value, so its states are not names alone.
    /// </summary>
    public static bool IsStatusColumn(UnionDecl union, bool governedByAShape) =>
        union.TypeParams.Count == 0
        && union.TypeCases.Count == 0
        && union.Variants.Count > 0
        && union.Variants.All(v => v.Fields.Count == 0)
        && (union.Transitions is not null || governedByAShape);

    /// <summary>The question a transition generates: <c>Can</c> and its name.</summary>
    public static string CanName(string entry) => "Can" + entry;

    /// <summary>Whether each transition of the block has a name of its own,
    /// so the nested command union has one record per transition. Entries
    /// that overload a name (<c>Go(next: Integer)</c> beside <c>Go(next:
    /// Decimal)</c>) compile as host overloads, and the block generates no
    /// command union, <c>Apply</c> or <c>Replay</c>.</summary>
    public static bool CommandsAreNamed(TransitionsBlock block) =>
        block.Entries.Select(e => e.Name).Distinct(StringComparer.Ordinal).Count() == block.Entries.Count;

    /// <summary>The name of the nested command union a block generates on the
    /// type it governs (<c>DeletionStatus.Command</c>, <c>Order.Command</c>).</summary>
    public const string CommandUnion = "Command";

    /// <summary>
    /// Whether a block generates the nested <see cref="CommandUnion"/>,
    /// <c>Apply</c> and, with an entry, <c>Replay</c> (#744): it declares a
    /// transition, its transitions have names of their own, its host takes
    /// no type parameters (a generic host's type arguments are the caller's
    /// to name per call), and no shape decorates it (the producers are then
    /// the shape's, Q5).
    /// </summary>
    public static bool GeneratesCommands(TransitionsBlock block, IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 && block.Entries.Count > 0 && CommandsAreNamed(block) && !block.Decorated;

    /// <summary>
    /// Whether a block generates <c>Initial</c>, the record its
    /// <c>init { … }</c> seeds (#744): a non-generic block with a record
    /// seed. A generic block's type arguments are the host's to name.
    /// </summary>
    public static bool GeneratesInitial(TransitionsBlock block, IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 && block.InitRecord is not null;

    /// <summary>The members a status-column union generates, which no variant may take.</summary>
    public static readonly IReadOnlyList<string> StatusColumnMembers = ["Name", "Parse"];
}
