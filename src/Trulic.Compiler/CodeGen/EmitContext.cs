using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

public sealed record EmitContext(
    ISet<string> TraitNames,
    IReadOnlyDictionary<string, TagDecl> TagDecls)
{
    public static readonly EmitContext Empty =
        new(new HashSet<string>(), new Dictionary<string, TagDecl>());

    public static EmitContext Build(IReadOnlyList<ModuleDecl> modules)
    {
        var traitNames = new HashSet<string>(System.StringComparer.Ordinal);
        var tagDecls = new Dictionary<string, TagDecl>(System.StringComparer.Ordinal);
        foreach (var module in modules)
            foreach (var decl in module.Declarations)
            {
                if (decl is TraitDecl trait)
                    traitNames.Add(trait.Name);
                else if (decl is TagDecl tag && !tagDecls.ContainsKey(tag.Name))
                    tagDecls.Add(tag.Name, tag);
            }
        return new EmitContext(traitNames, tagDecls);
    }
}
