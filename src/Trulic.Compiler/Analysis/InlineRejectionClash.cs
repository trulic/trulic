using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// An inline rejection named like a function the module calls bare (review
/// N7): <c>rejects Neg("…")</c> beside a function <c>Neg</c> reads as a call
/// to the function, and every pass that types a call reports one at it. The
/// clash is the fault (TRULIC2003, in <see cref="TypeChecker"/>), so what
/// another pass reports inside the rejection's span is the clash read again
/// and is not reported.
/// </summary>
internal static class InlineRejectionClash
{
    /// <summary>The functions <paramref name="module"/> calls by their bare
    /// name: its own, and those of a module it imports without an alias, by
    /// the import's list where it gives one.</summary>
    public static HashSet<string> BareFunctionNames(ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
            names.Add(function.Name);
        foreach (var import in module.Imports)
        {
            if (import.Alias is not null)
                continue;
            foreach (var imported in allModules)
            {
                if (!string.Equals(imported.Name, import.ModulePath, StringComparison.Ordinal))
                    continue;
                foreach (var function in imported.Declarations.OfType<FunctionDecl>())
                {
                    if (import.TypeList.Count == 0 || import.TypeList.Contains(function.Name))
                        names.Add(function.Name);
                }
            }
        }
        return names;
    }

    /// <summary>The spans, by module, of the inline rejections of
    /// <paramref name="modules"/>' shapes, entities and aliases that are named
    /// like a function the module calls bare.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<(SourceLocation Start, SourceLocation End)>> Spans(
        IReadOnlyList<ModuleDecl> modules)
    {
        var spans = new Dictionary<string, IReadOnlyList<(SourceLocation, SourceLocation)>>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            var checks = module.Declarations.SelectMany(d => d switch
            {
                ShapeDecl shape => shape.Checks,
                EntityDecl entity => entity.Checks,
                TypeAliasDecl alias => alias.Checks,
                _ => [],
            }).ToList();
            if (checks.Count == 0)
                continue;
            HashSet<string>? functions = null;
            var own = new List<(SourceLocation, SourceLocation)>();
            foreach (var check in checks)
            {
                if (RejectionForms.Resolve(check.RejectsExpr) is not { Owner: null } form)
                    continue;
                functions ??= BareFunctionNames(module, modules);
                if (functions.Contains(form.Variant))
                    own.Add((check.RejectsExpr.Location, check.RejectsExpr.End ?? check.RejectsExpr.Location));
            }
            if (own.Count > 0)
                spans[module.Name] = own;
        }
        return spans;
    }
}
