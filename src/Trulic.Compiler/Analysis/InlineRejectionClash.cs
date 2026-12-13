using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal static class InlineRejectionClash
{
    public static HashSet<string> BareFunctionNames(ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
            names.Add(function.Name);
        foreach (var import in module.Imports)
        {
            foreach (var imported in allModules)
            {
                if (!string.Equals(imported.Name, import.ModulePath, StringComparison.Ordinal))
                    continue;
                foreach (var function in imported.Declarations.OfType<FunctionDecl>())
                {
                    if (ImportBindings.Brings(import, function))
                        names.Add(function.Name);
                }
            }
        }
        return names;
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<(SourceLocation Start, SourceLocation End)>> Spans(
        IReadOnlyList<ModuleDecl> modules)
    {
        var spans = new Dictionary<string, IReadOnlyList<(SourceLocation, SourceLocation)>>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            var checks = module.Declarations.SelectMany(d => d switch
            {
                ShapeDecl shape => shape.Checks.Select(check => (Owner: shape.Name, Check: check)),
                EntityDecl entity => entity.Checks.Select(check => (Owner: entity.Name, Check: check)),
                TypeAliasDecl alias => alias.Checks.Select(check => (Owner: alias.Name, Check: check)),
                _ => [],
            }).ToList();
            if (checks.Count == 0)
                continue;
            HashSet<string>? functions = null;
            var own = new List<(SourceLocation, SourceLocation)>();
            foreach (var (owner, check) in checks)
            {
                if (RejectionForms.Resolve(check.RejectsExpr) is not { Owner: null } form)
                    continue;
                functions ??= BareFunctionNames(module, modules);
                if (functions.Contains(form.Variant) || string.Equals(form.Variant, owner, StringComparison.Ordinal))
                    own.Add((check.RejectsExpr.Location, check.RejectsExpr.End ?? check.RejectsExpr.Location));
            }
            if (own.Count > 0)
                spans[module.Name] = own;
        }
        return spans;
    }
}
