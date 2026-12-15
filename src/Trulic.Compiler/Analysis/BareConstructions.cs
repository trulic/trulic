using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal static class BareConstructions
{
    internal static readonly IReadOnlyDictionary<SourceLocation, string> None =
        new Dictionary<SourceLocation, string>();

    internal static bool HasCandidates(ParsedModule module) =>
        Roots(module).Any(root => Bare(root).Any());

    internal static IReadOnlyDictionary<SourceLocation, string> Read(
        ParsedModule rewritten, ParsedModule original, ModuleAnalysis analysis)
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

    internal static string? TypeOf(ConstructExpressionSyntax construct, ParsedModule module, ModuleAnalysis analysis) =>
        analysis.Facts.TypeOf(construct) is { } type
        && analysis.DeclarationOf(type) is { } declaration
        && declaration.Declaration is RecordDeclarationSyntax { Name: { } name }
            ? Spelling(module, declaration.Module.Name, name)
            : null;

    private static IEnumerable<SyntaxView> Roots(ParsedModule module) =>
        ExpressionRootEnumerator.EmittedRoots(module)
            .Concat(ExpressionRootEnumerator.ClaimRoots(module))
            .Select(root => root.Node);

    private static IEnumerable<ConstructExpressionSyntax> Bare(SyntaxView node)
    {
        if (node is ConstructExpressionSyntax { Bare: true } construct)
            yield return construct;
        foreach (var child in SyntaxWalk.Children(node))
            foreach (var found in Bare(child))
                yield return found;
    }

    private static string Spelling(ParsedModule module, string owner, string name)
    {
        if (string.Equals(owner, module.Name, StringComparison.Ordinal))
            return name;
        if (VariantDomains.TryModuleSyntax(module) is { } syntax)
        {
            foreach (var import in syntax.Imports)
            {
                if (!string.Equals(import.ModulePath, owner, StringComparison.Ordinal))
                    continue;
                if (import.Alias is not null)
                    return $"{import.Alias}.{name}";
                if (import.TypeList.Count == 0 || import.TypeList.Contains(name))
                    return name;
            }
        }
        return $"{owner}.{name}";
    }
}
