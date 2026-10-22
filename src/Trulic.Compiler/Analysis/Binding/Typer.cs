using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The typing pass (#1241): builds the <see cref="TypedModule"/> for one
/// module, once.
/// </summary>
internal static class Typer
{
    public static TypedModule Type(ModuleDecl module, ModuleAnalysis analysis)
    {
        var typed = new TypedModule(module);
        foreach (var root in ExpressionRootEnumerator.Enumerate(module))
        {
            foreach (var site in BoundSites.Collect(root, analysis, static _ => true))
            {
                if (ExpressionTypes.ResolveBoundType(
                        site.Node, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders) is { } type)
                    typed.RecordType(site.Node, type);
            }
        }
        return typed;
    }
}
