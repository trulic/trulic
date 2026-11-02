using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses an alias whose emitted value-type storage contains the alias again.
/// Alias wrappers, Option, and Result store their values inline. List and Map
/// store their elements behind reference-backed immutable collections.
/// </summary>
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

    /// <summary>
    /// Whether <paramref name="alias"/> names itself inside an <c>Option</c>, a
    /// <c>Result</c> or another alias, each of which stores its value inline,
    /// past a <c>List</c> or a <c>Map</c> boundary:
    /// <c>type Pile: List&lt;Result&lt;Account, Pile&gt;&gt;</c>, or
    /// <c>type Stack: List&lt;Layer&gt;</c> over <c>type Layer: Option&lt;Stack&gt;</c>.
    /// The layout is finite, since the boundary holds its items behind a
    /// reference, so <see cref="Analyze"/> passes it. The CLR still refuses to
    /// load a value type whose field is a generic value type over an
    /// instantiation that holds the type itself inline ("invalid
    /// self-referential generic field", #751), so the emitter stores such an
    /// alias's value behind a reference. A self-reference through a boundary
    /// alone (<c>type Pile: List&lt;Pile&gt;</c>) loads as it is, and a shape,
    /// an entity or a union in the way is a reference type of its own.
    /// </summary>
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
