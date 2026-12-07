using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

internal static class RecursiveValueLayoutAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        foreach (var alias in module.Declarations.OfType<TypeAliasDecl>())
        {
            if (SymbolTable.IsBuiltInTypeName(alias.Name, includeErrorTypes: true)
                || !analysis.AliasesByName.TryGetValue(alias.Name, out var boundAlias)
                || !ReferenceEquals(boundAlias, alias)
                || analysis.AliasCycleThrough(alias) is not null
                || FindCycle(alias, analysis) is not { } cycle)
            {
                continue;
            }

            yield return new Diagnostic(
                DiagnosticCodes.RecursiveValueLayout,
                $"Type alias '{alias.Name}' has a recursive value layout: " +
                $"{string.Join(" → ", cycle)}. A value type cannot contain itself " +
                "through inline storage. Add a List or Map boundary, or change the " +
                "recursive type.",
                DiagnosticSeverity.Error,
                alias.Location);
        }
    }

    private static List<string>? FindCycle(
        TypeAliasDecl alias, ModuleAnalysis analysis)
    {
        var head = analysis.BindType(TypeRef.Simple(alias.Name, alias.Location));
        if (head is null) return null;

        var path = new List<string>();
        var aliasesOnPath = new HashSet<BoundTypeIdentity>();
        return Walk(head, head.Identity, analysis, path, aliasesOnPath)
            ? path
            : null;
    }

    private static bool Walk(
        BoundType type,
        BoundTypeIdentity head,
        ModuleAnalysis analysis,
        List<string> path,
        HashSet<BoundTypeIdentity> aliasesOnPath)
    {
        if (path.Count > 0 && type.Identity == head)
        {
            path.Add(type.Type.Format());
            return true;
        }

        var pathStart = path.Count;
        path.Add(type.Type.Format());

        if (type.Identity is BoundTypeIdentity.Declared
            && analysis.DeclarationOf(type) is { Declaration: TypeAliasDecl alias })
        {
            if (!aliasesOnPath.Add(type.Identity))
            {
                path.RemoveRange(pathStart, path.Count - pathStart);
                return false;
            }

            var next = analysis.BindType(alias.BaseType);
            var found = next is not null
                && Walk(next, head, analysis, path, aliasesOnPath);
            aliasesOnPath.Remove(type.Identity);
            if (found) return true;
        }
        else if (type.Identity is BoundTypeIdentity.BuiltIn builtIn
            && StoresTypeArgumentsInline(builtIn.Name))
        {
            foreach (var argument in type.TypeArguments)
                if (Walk(argument, head, analysis, path, aliasesOnPath))
                    return true;
        }

        path.RemoveRange(pathStart, path.Count - pathStart);
        return false;
    }

    internal static bool HoldsItselfInline(TypeAliasDecl alias, ModuleAnalysis analysis)
    {
        if (analysis.BindType(TypeRef.Simple(alias.Name, alias.Location)) is not { } head
            || analysis.BindType(alias.BaseType) is not { } start)
            return false;
        return Reaches(start, held: false, new HashSet<BoundTypeIdentity> { head.Identity });

        bool Reaches(BoundType type, bool held, HashSet<BoundTypeIdentity> open)
        {
            if (type.Identity == head.Identity)
                return held;
            if (type.Identity is BoundTypeIdentity.Declared
                && analysis.DeclarationOf(type) is { Declaration: TypeAliasDecl next })
            {
                if (!open.Add(type.Identity))
                    return false;
                try
                {
                    return analysis.BindType(next.BaseType) is { } bound && Reaches(bound, held: true, open);
                }
                finally
                {
                    open.Remove(type.Identity);
                }
            }
            if (type.Identity is BoundTypeIdentity.BuiltIn builtIn)
            {
                var holds = held || StoresTypeArgumentsInline(builtIn.Name);
                return type.TypeArguments.Any(argument => Reaches(argument, holds, open));
            }
            return false;
        }
    }

    internal static bool StoresTypeArgumentsInline(string builtInName) =>
        builtInName is "Option" or "Result";
}
