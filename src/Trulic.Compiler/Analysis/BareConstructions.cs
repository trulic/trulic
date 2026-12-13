using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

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

    internal static string? TypeOf(ConstructExpr construct, ModuleDecl module, ModuleAnalysis analysis) =>
        analysis.Facts.TypeOf(construct) is { } type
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
