using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Module-set-wide symbol information that emitters need but the AST alone
/// does not carry — e.g. which type names are traits (emitted as interfaces).
/// Built once from the analyzed module set and threaded through the emitters
/// that resolve type references.
/// </summary>
public sealed record EmitContext(
    ISet<string> TraitNames,
    IReadOnlyDictionary<string, TagDecl> TagDecls)
{
    /// <summary>An empty context — no traits, no tag declarations, no other
    /// symbol information.</summary>
    public static readonly EmitContext Empty =
        new(new HashSet<string>(), new Dictionary<string, TagDecl>());

    /// <summary>
    /// Builds a context from every trait and tag declaration visible across
    /// <paramref name="modules"/>. Tag declarations are indexed by name (first
    /// declaration wins for a duplicate name, matching the shape/entity tag
    /// lookup) so parameter tag attributes carry the same
    /// <c>Propagates</c>/<c>Blocks</c> metadata as field tag attributes (#417).
    /// </summary>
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
