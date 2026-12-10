using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis.Binding;

internal static class BoundNames
{
    public static ISet<string> OfModule(ModuleDecl module, IEnumerable<ModuleDecl>? modules = null)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);

        foreach (var decl in module.Declarations)
        {
            var fields = decl switch
            {
                ShapeDecl s => s.Fields,
                EntityDecl e => e.Fields,
                _ => null,
            };
            if (fields is null) continue;
            foreach (var field in fields)
                names.Add(field.Name);
        }

        var analysis = ModuleAnalysis.BuildWithoutCallReturnTypes(module, [module]);

        foreach (var root in ExpressionRootEnumerator.Enumerate(module, modules?.ToArray()))
        {
            foreach (var bound in root.Scope.Keys)
                names.Add(bound);
            foreach (var bound in HirReader.After.BindersUnder(root.Node, root.Scope, analysis))
                names.Add(bound);
        }

        return names;
    }
}
