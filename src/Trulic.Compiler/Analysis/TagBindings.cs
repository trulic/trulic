using System.Runtime.CompilerServices;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal static class TagBindings
{
    internal static string Site(SyntaxNode syntax, string name) =>
        ModuleSyntax.Of(syntax.Tree)?.Name + "." + name;

    internal static (string Module, TagDeclarationSyntax Tag)? Resolve(
        ModuleSyntax scope, string name, Func<string, ModuleSyntax?> lookup)
    {
        if (Find(scope, name) is { } own)
            return (scope.Name!, own);
        var dot = name.LastIndexOf('.');
        var simple = name.Substring(dot + 1);
        foreach (var import in scope.Imports)
        {
            if (dot >= 0
                ? !ImportBindings.QualifiersOf(import).Contains(name.Substring(0, dot), StringComparer.Ordinal)
                : import.TypeList.Count > 0 && !import.TypeList.Contains(name, StringComparer.Ordinal))
                continue;
            if (import.ModulePath is { } path && lookup(path) is { } owner && Find(owner, simple) is { } tag)
                return (path, tag);
        }
        return null;

        static TagDeclarationSyntax? Find(ModuleSyntax module, string name) =>
            module.Declarations.OfType<TagDeclarationSyntax>().FirstOrDefault(tag => tag.Name == name);
    }

    private static readonly ConditionalWeakTable<SyntaxTree, string[]> Written = new();

    private static string[] Names(SyntaxTree tree) =>
        tree.Text.IndexOf('@') < 0 ? [] : [.. tree.Root.DescendantNodes()
            .Where(node => node.Kind == SyntaxKind.TagApplication)
            .Select(node => new TagApplicationSyntax(node).Name).OfType<string>().Distinct(StringComparer.Ordinal)];

    // A module may use a tag that another module gives the same name. Keep the scope of each use,
    // including the ones that have no declaration on a failed build.
    internal static HashSet<string> RedactingSites(IEnumerable<ParsedModule> modules)
    {
        var scopes = new Dictionary<string, ModuleSyntax>(StringComparer.Ordinal);
        foreach (var module in modules)
            if (VariantDomains.TryModuleSyntax(module) is { } scope)
                scopes[module.Name] = scope;
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scope in scopes.Values)
            foreach (var name in Written.GetValue(scope.Node.Tree, Names))
                if (Resolve(scope, name, key => scopes.TryGetValue(key, out var owner) ? owner : null) is not { Tag.Redacts: false })
                    hidden.Add(Site(scope.Node, name));
        return hidden;
    }
}
