using System.Runtime.CompilerServices;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

/// <summary>Temporary (#1651): the module whose scope the written node of a bound type resolved in, as that
/// node's own scope gave it. <see cref="ModuleAnalysis.BaseTypeName(BoundType)"/> re-resolves a spelling there,
/// as it did for the node a bound type carried. A copy of the type keeps it; a type the compiler makes has
/// none.</summary>
internal static class BoundTypeWrittenScopes
{
    private static readonly ConditionalWeakTable<BoundType, ModuleDecl> Scopes = new();

    internal static void Record(BoundType type, ModuleDecl scope)
    {
        lock (Scopes)
        {
            Scopes.Remove(type);
            Scopes.Add(type, scope);
        }
    }

    internal static void Copy(BoundType source, BoundType fresh)
    {
        if (Scopes.TryGetValue(source, out var scope))
            Record(fresh, scope);
    }

    internal static ModuleDecl? Of(BoundType type) => Scopes.TryGetValue(type, out var scope) ? scope : null;
}
