using System;
using System.Collections.Generic;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

/// <summary>A tag of a module an analysis reads, with the facts the attribute a tag application emits as needs.</summary>
internal sealed record DeclaredTag(
    string Name,
    bool Propagates,
    IReadOnlyList<string> Blocks,
    IReadOnlyList<string> FieldNames)
{
    /// <summary>The tags <paramref name="modules"/> declare, by name; the first module that declares a name wins.</summary>
    public static IReadOnlyDictionary<string, DeclaredTag> ByName(IEnumerable<ModuleSyntax> modules)
    {
        var tags = new Dictionary<string, DeclaredTag>(StringComparer.Ordinal);
        foreach (var module in modules)
            AddFromSyntax(tags, module);
        return tags;
    }

    /// <summary>The tags <paramref name="modules"/> declare, by name; the first module that declares a name wins.</summary>
    public static IReadOnlyDictionary<string, DeclaredTag> ByName(IEnumerable<ModuleDecl> modules)
    {
        var tags = new Dictionary<string, DeclaredTag>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            if (VariantDomains.TryModuleSyntax(module) is { } syntax)
                AddFromSyntax(tags, syntax);
        }
        return tags;
    }

    private static void AddFromSyntax(Dictionary<string, DeclaredTag> tags, ModuleSyntax module)
    {
        var declarations = module.Declarations;
        for (var i = 0; i < declarations.Count; i++)
        {
            if (declarations[i] is TagDeclarationSyntax { Name: { } name } tag && !tags.ContainsKey(name))
            {
                var fields = tag.Fields;
                var fieldNames = new List<string>(fields.Count);
                for (var j = 0; j < fields.Count; j++)
                    if (fields[j].Name is { } fieldName)
                        fieldNames.Add(fieldName);
                tags.Add(name, new DeclaredTag(name, tag.Propagates, tag.Blocks, fieldNames));
            }
        }
    }
}
