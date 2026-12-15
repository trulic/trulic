using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

internal static class InlineRejectionClash
{
    public static HashSet<string> BareFunctionNames(ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
            return names;
        foreach (var function in syntax.Declarations.OfType<FunctionDeclarationSyntax>())
            if (function.Name is { } name)
                names.Add(name);
        foreach (var import in syntax.Imports)
        {
            if (import.ModulePath is not { } path)
                continue;
            foreach (var imported in allModules)
            {
                if (!string.Equals(imported.Name, path, StringComparison.Ordinal)
                    || VariantDomains.TryModuleSyntax(imported) is not { } importedSyntax)
                    continue;
                foreach (var function in importedSyntax.Declarations.OfType<FunctionDeclarationSyntax>())
                {
                    if (function.Name is { } fnName && ImportBindings.Brings(import, function))
                        names.Add(fnName);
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
            if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
                continue;
            var checks = syntax.Declarations.SelectMany(d => d switch
            {
                RecordDeclarationSyntax { Name: { } name } record => record.Checks.Select(check => (Owner: name, Check: check)),
                TypeAliasDeclarationSyntax { Name: { } name } alias => alias.Checks.Select(check => (Owner: name, Check: check)),
                _ => [],
            }).ToList();
            if (checks.Count == 0)
                continue;
            HashSet<string>? functions = null;
            var own = new List<(SourceLocation, SourceLocation)>();
            foreach (var (owner, check) in checks)
            {
                if (check.RejectsExpr is not { } rejects || RejectionForms.Resolve(rejects) is not { Owner: null } form)
                    continue;
                functions ??= BareFunctionNames(module, modules);
                if (functions.Contains(form.Variant) || string.Equals(form.Variant, owner, StringComparison.Ordinal))
                    own.Add((rejects.Location, rejects.End));
            }
            if (own.Count > 0)
                spans[module.Name] = own;
        }
        return spans;
    }
}
