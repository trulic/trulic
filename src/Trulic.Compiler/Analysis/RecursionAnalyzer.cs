using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class RecursionAnalyzer
{
    public static IEnumerable<ModuleDiagnostic> Analyze(IReadOnlyList<ModuleDecl> modules)
    {
        var cg = CallGraph.Build(modules);
        return FindCycles(cg.Edges, cg.Locations, cg.DisplayNames, cg.Modules);
    }

    private static IEnumerable<ModuleDiagnostic> FindCycles(
        IReadOnlyDictionary<string, HashSet<string>> graph,
        IReadOnlyDictionary<string, SourceLocation> locations,
        IReadOnlyDictionary<string, string> displayNames,
        IReadOnlyDictionary<string, string> modules)
    {
        foreach (var component in ImportGraphAnalyzer.TarjanSccs(graph))
        {
            var isCycle = component.Count > 1
                || (graph.TryGetValue(component[0], out var edges) && edges.Contains(component[0]));
            if (!isCycle) continue;

            var start = component.OrderBy(n => n, StringComparer.Ordinal).First();
            var sccSet = new HashSet<string>(component, StringComparer.Ordinal);
            var cyclePath = new List<string> { start };
            var visited = new HashSet<string>(StringComparer.Ordinal) { start };
            if (!ImportGraphAnalyzer.TryFindCycle(start, start, graph, sccSet, cyclePath, visited, sortOutgoing: false))
                cyclePath = component;

            var pathDisplay = string.Join(" → ", cyclePath.Select(n => displayNames[n])) + " → " + displayNames[cyclePath[0]];

            foreach (var name in component.OrderBy(n => (locations[n].Line, locations[n].Column, n), Comparer<(int, int, string)>.Default))
            {
                yield return new ModuleDiagnostic(
                    modules.TryGetValue(name, out var module) ? module : null,
                    new Diagnostic(
                        DiagnosticCodes.RecursiveCallGraph,
                        $"Recursion detected in `{displayNames[name]}` (cycle: {pathDisplay}); " +
                        "Trulic functions must terminate by construction. Use a bounded " +
                        "collection operation (`.map`, `.filter`, `.fold`) or push traversal " +
                        "to the host.",
                        DiagnosticSeverity.Error,
                        locations[name]));
            }
        }
    }
}
