using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

internal static class BoundNames
{
    public static ISet<string> OfModule(ModuleDecl module, IEnumerable<ModuleDecl>? modules = null)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);

        if (module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax)
        {
            foreach (var decl in syntax.Declarations)
            {
                if (decl is not RecordDeclarationSyntax record)
                    continue;
                foreach (var field in record.Fields)
                    if (field.Name is { } fieldName)
                        names.Add(fieldName);
            }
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
