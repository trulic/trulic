using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The type each <c>{ Field: … }</c> takes from its slot (#1241, D14), as
/// this module spells it, keyed by the location of the brace. The typing pass
/// types it over a first rewrite, and <see cref="UfcsRewriter"/> writes the
/// name in, so every later reader reads <c>Money { … }</c>. A bare
/// construction no slot types keeps its empty name, and the typing pass
/// reports it.
/// </summary>
internal static class BareConstructions
{
    internal static readonly IReadOnlyDictionary<SourceLocation, string> None =
        new Dictionary<SourceLocation, string>();

    internal static bool HasCandidates(ModuleDecl module) =>
        Roots(module).Any(root => Bare(root).Any());

    internal static IReadOnlyDictionary<SourceLocation, string> Read(
        ModuleDecl rewritten, ModuleDecl original, ModuleAnalysis analysis)
    {
        var resolved = new Dictionary<SourceLocation, string>();
        foreach (var root in Roots(rewritten))
        {
            foreach (var construct in Bare(root))
                if (TypeOf(construct, original, analysis) is { } spelled)
                    resolved[construct.Location] = spelled;
        }
        return resolved;
    }

    internal static IReadOnlyDictionary<SourceLocation, string> Resolve(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl>? allModules,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits,
        IReadOnlyDictionary<SourceLocation, BareVariantValue>? bareVariantValues)
    {
        if (!HasCandidates(module))
            return None;

        var lookup = moduleLookup
            ?? (allModules is not null ? UfcsRewriter.BuildModuleLookup(allModules) : null);
        IReadOnlyList<ModuleDecl> scope = allModules
            ?? lookup?.Values.ToList()
            ?? (IReadOnlyList<ModuleDecl>)[module];
        if (!scope.Any(m => ReferenceEquals(m, module)))
            scope = [module, .. scope.Where(m => !string.Equals(m.Name, module.Name, StringComparison.Ordinal))];

        var table = new SymbolTable(module.Name);
        table.Register(module);
        if (lookup is not null)
        {
            foreach (var import in module.Imports)
            {
                if (string.Equals(import.ModulePath, module.Name, StringComparison.Ordinal)
                    || !lookup.TryGetValue(import.ModulePath, out var imported))
                {
                    continue;
                }
                var source = new SymbolTable(imported.Name);
                source.Register(imported);
                table.ImportFrom(source, import);
            }
        }

        var rewritten = UfcsRewriter.RewriteModule(
            module, table, allModules: scope, moduleLookup: lookup, calleeEmits: calleeEmits,
            bareVariantValues: bareVariantValues);
        var analysis = ModuleAnalysis.Build(
            rewritten, scope.Select(m => ReferenceEquals(m, module) ? rewritten : m).ToList());

        return Read(rewritten, module, analysis);
    }

    /// <summary>The shape or entity a bare construction builds, as
    /// <paramref name="module"/> spells it; null when no slot types it.</summary>
    internal static string? TypeOf(ConstructExpr construct, ModuleDecl module, ModuleAnalysis analysis) =>
        analysis.Typed.TypeOf(construct) is { } type
        && analysis.DeclarationOf(type) is { } declaration
        && declaration.Declaration switch { ShapeDecl shape => shape.Name, EntityDecl entity => entity.Name, _ => null } is { } name
            ? Spelling(module, declaration.Module.Name, name)
            : null;

    private static IEnumerable<AstNode> Roots(ModuleDecl module) =>
        ExpressionRootEnumerator.EmittedRoots(module)
            .Concat(ExpressionRootEnumerator.ClaimRoots(module))
            .Select(root => root.Node);

    private static IEnumerable<ConstructExpr> Bare(AstNode node)
    {
        if (node is ConstructExpr { Bare: true, Type.Name.Length: 0 } construct)
            yield return construct;
        foreach (var child in AstWalk.Children(node))
            foreach (var found in Bare(child))
                yield return found;
    }

    /// <summary>How <paramref name="module"/> names <paramref name="name"/>
    /// of <paramref name="owner"/>: bare when it is its own or imported by
    /// name, else through the import's alias or the module's path.</summary>
    private static string Spelling(ModuleDecl module, string owner, string name)
    {
        if (string.Equals(owner, module.Name, StringComparison.Ordinal))
            return name;
        foreach (var import in module.Imports)
        {
            if (!string.Equals(import.ModulePath, owner, StringComparison.Ordinal))
                continue;
            if (import.Alias is not null)
                return $"{import.Alias}.{name}";
            if (import.TypeList.Count == 0 || import.TypeList.Contains(name))
                return name;
        }
        return $"{owner}.{name}";
    }
}
