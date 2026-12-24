using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class RecursionAnalyzer
{
    private readonly record struct ModuleImports(
        HashSet<string> Modules,
        Dictionary<string, List<Claimant>> Aliases,
        Dictionary<string, string> TypeQualifiers);

    private readonly record struct FunctionOwner(string Module, FunctionDeclarationSyntax Function);

    private readonly record struct Claimant(string Module, IReadOnlyList<ImportSyntax> Imports)
    {
        public bool Brings(FunctionDeclarationSyntax function) =>
            Imports.Any(import =>
                (import.TypeList.Count == 0
                 || import.TypeList.Contains(function.Name ?? "", StringComparer.Ordinal))
                && function.Visibility.IsImportable());

        public Claimant Merge(ImportSyntax import) => this with { Imports = [.. Imports, import] };

        public static Claimant Of(ImportSyntax import, string modulePath) => new(modulePath, [import]);
    }

    /// <summary>The cycles of <paramref name="modules"/>. <paramref name="bound"/> adds the checks that a value runs
    /// where it lands in a type, which no spelling shows.</summary>
    internal static IEnumerable<ModuleDiagnostic> Analyze(IReadOnlyList<ParsedModule> modules, IReadOnlyList<BoundModule> bound)
    {
        var syntaxes = new List<ModuleSyntax>(modules.Count);
        foreach (var module in modules)
        {
            if (module.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
            {
                var cg = CallGraph.Build(modules);
                AddLandingEdges(cg.Edges, bound);
                return FindCycles(cg.Edges, cg.Locations, cg.DisplayNames, cg.Modules);
            }
            syntaxes.Add(syntax);
        }
        var (edges, locations, displayNames, nodeModules) = BuildGraph(syntaxes);
        AddLandingEdges(edges, bound);
        return FindCycles(edges, locations, displayNames, nodeModules);
    }

    private static void AddLandingEdges(IReadOnlyDictionary<string, HashSet<string>> graph, IReadOnlyList<BoundModule> modules)
    {
        var bases = modules
            .SelectMany(module => module.Declarations.OfType<BoundTypeAliasDecl>(), (module, alias) => (Module: module.Name, Alias: alias))
            .GroupBy(pair => CallGraph.CheckNodeKey(pair.Module, pair.Alias.Name), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Alias.Base.Type, StringComparer.Ordinal);
        foreach (var module in modules)
        {
            foreach (var declaration in module.Declarations)
            {
                var from = declaration is BoundFunctionDecl
                    ? module.Name + "." + declaration.Name
                    : CallGraph.CheckNodeKey(module.Name, declaration.Name);
                if (graph.TryGetValue(from, out var edges))
                    foreach (var entered in TypesEntered(declaration))
                        AddChecks(edges, entered);
            }
        }

        // A value enters each alias below the one it lands in first.
        void AddChecks(HashSet<string> edges, string entered)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var key = entered; seen.Add(key);)
            {
                if (graph.ContainsKey(key))
                    edges.Add(key);
                if (!bases.TryGetValue(key, out var below) || below?.Identity is not BoundTypeIdentity.Declared next)
                    return;
                key = CallGraph.CheckNodeKey(next.ModuleName, next.Name);
            }
        }
    }

    /// <summary>The key of each type that a value enters when the body or a check of <paramref name="declaration"/>
    /// runs. A call gives the key of its target, which is a type's only for a construction such as <c>Kg(1)</c>.</summary>
    internal static IEnumerable<string> TypesEntered(BoundDecl declaration)
    {
        var (body, checks) = declaration switch
        {
            BoundFunctionDecl { Body: { } block } function => (block, function.Checks),
            BoundTypeAliasDecl alias => (null, alias.Checks),
            BoundRecordDecl record => (null, record.Checks),
            _ => ((BoundBlock?)null, System.Collections.Immutable.ImmutableArray<BoundCheck>.Empty),
        };
        IEnumerable<BoundNode> runs = checks.SelectMany(check => new BoundNode[] { check.Condition, check.Rejects });
        return (body is null ? runs : runs.Prepend(body)).SelectMany(HirWalk.EvaluatedDescendantsAndSelf).SelectMany(Entered);

        static IEnumerable<string> Entered(BoundNode node) => node switch
        {
            BoundLanding landing => landing.Aliases.Select(alias => CallGraph.CheckNodeKey(alias.Module, alias.Alias)),
            BoundCall { Target: BoundDeclarationSymbol target } => [CallGraph.CheckNodeKey(target.Module, target.Name)],
            BoundRecord or BoundWith when ((BoundExpr)node).Type?.Identity is BoundTypeIdentity.Declared type =>
                [CallGraph.CheckNodeKey(type.ModuleName, type.Name)],
            _ => [],
        };
    }

    private static (
        Dictionary<string, HashSet<string>> Edges,
        Dictionary<string, SourceLocation> Locations,
        Dictionary<string, string> DisplayNames,
        Dictionary<string, string> Modules) BuildGraph(IReadOnlyList<ModuleSyntax> modules)
    {
        var graph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var locations = new Dictionary<string, SourceLocation>(StringComparer.Ordinal);
        var displayNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var nodeModules = new Dictionary<string, string>(StringComparer.Ordinal);
        var byShortName = new Dictionary<string, List<FunctionOwner>>(StringComparer.Ordinal);
        var constrainedTypes = new List<(string Module, string TypeName, string Key, IReadOnlyList<CheckClauseSyntax> Checks)>();
        var typeByShortName = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var module in modules)
        {
            var moduleName = module.Name ?? "";
            foreach (var func in module.Declarations.OfType<FunctionDeclarationSyntax>())
            {
                var funcName = func.Name ?? "";
                var qualified = moduleName + "." + funcName;
                graph[qualified] = new HashSet<string>(StringComparer.Ordinal);
                locations[qualified] = func.Location;
                displayNames[qualified] = funcName;
                nodeModules[qualified] = moduleName;

                if (!byShortName.TryGetValue(funcName, out var owners))
                {
                    owners = [];
                    byShortName[funcName] = owners;
                }
                owners.Add(new FunctionOwner(moduleName, func));
            }

            foreach (var decl in module.Declarations)
            {
                (string? typeName, IReadOnlyList<CheckClauseSyntax>? checks) = decl switch
                {
                    TypeAliasDeclarationSyntax a => (a.Name, a.Checks),
                    ShapeDeclarationSyntax s => (s.Name, s.Checks),
                    EntityDeclarationSyntax e => (e.Name, e.Checks),
                    _ => (null, null),
                };
                if (typeName is null || checks is null || checks.Count == 0) continue;

                var key = CallGraph.CheckNodeKey(moduleName, typeName);
                graph[key] = new HashSet<string>(StringComparer.Ordinal);
                locations[key] = decl.Location;
                displayNames[key] = typeName + " (check)";
                nodeModules[key] = moduleName;
                constrainedTypes.Add((moduleName, typeName, key, checks));

                if (!typeByShortName.TryGetValue(typeName, out var towners))
                {
                    towners = [];
                    typeByShortName[typeName] = towners;
                }
                towners.Add(moduleName);
            }
        }

        var importsByModule = new Dictionary<string, ModuleImports>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            var moduleName = module.Name ?? "";
            var importedModules = new HashSet<string>(StringComparer.Ordinal);
            var importAliases = new Dictionary<string, List<Claimant>>(StringComparer.Ordinal);
            var typeQualifiers = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var imp in module.Imports)
            {
                if (imp.ModulePath is not { } path)
                    continue;
                importedModules.Add(path);
                foreach (var qualifier in ImportBindings.QualifiersOf(imp))
                {
                    if (!importAliases.TryGetValue(qualifier, out var claimed))
                    {
                        claimed = new List<Claimant>(1);
                        importAliases[qualifier] = claimed;
                    }
                    var seen = claimed.FindIndex(c => string.Equals(c.Module, path, StringComparison.Ordinal));
                    if (seen < 0)
                        claimed.Add(Claimant.Of(imp, path));
                    else
                        claimed[seen] = claimed[seen].Merge(imp);
                }

                var alias = string.IsNullOrEmpty(imp.Alias) ? LastSegment(path) : imp.Alias!;
                typeQualifiers[alias] = path;
            }
            importsByModule[moduleName] = new ModuleImports(importedModules, importAliases, typeQualifiers);

            foreach (var func in module.Declarations.OfType<FunctionDeclarationSyntax>())
            {
                if (func.FunctionKind == FunctionKind.Extern || func.Body is null) continue;

                var qualified = moduleName + "." + (func.Name ?? "");
                CollectCallEdges(func.Body, qualified, moduleName, importedModules, importAliases, byShortName, graph);
                CollectConstructionEdges(func.Body, qualified, moduleName, importedModules, typeQualifiers, typeByShortName, graph);
                foreach (var check in func.Checks)
                {
                    if (check.Condition is not null)
                    {
                        CollectCallEdges(check.Condition, qualified, moduleName, importedModules, importAliases, byShortName, graph);
                        CollectConstructionEdges(check.Condition, qualified, moduleName, importedModules, typeQualifiers, typeByShortName, graph);
                    }
                    if (check.RejectsExpr is not null)
                    {
                        CollectCallEdges(check.RejectsExpr, qualified, moduleName, importedModules, importAliases, byShortName, graph);
                        CollectConstructionEdges(check.RejectsExpr, qualified, moduleName, importedModules, typeQualifiers, typeByShortName, graph);
                    }
                }
            }
        }

        foreach (var (typeModule, _, key, checks) in constrainedTypes)
        {
            var imports = importsByModule[typeModule];
            foreach (var check in checks)
            {
                if (check.Condition is not null)
                {
                    CollectCallEdges(check.Condition, key, typeModule, imports.Modules, imports.Aliases, byShortName, graph);
                    CollectConstructionEdges(check.Condition, key, typeModule, imports.Modules, imports.TypeQualifiers, typeByShortName, graph);
                }
                if (check.RejectsExpr is not null)
                {
                    CollectCallEdges(check.RejectsExpr, key, typeModule, imports.Modules, imports.Aliases, byShortName, graph);
                    CollectConstructionEdges(check.RejectsExpr, key, typeModule, imports.Modules, imports.TypeQualifiers, typeByShortName, graph);
                }
            }
        }

        return (graph, locations, displayNames, nodeModules);
    }

    private static string LastSegment(string path)
    {
        var dot = path.LastIndexOf('.');
        return dot < 0 ? path : path.Substring(dot + 1);
    }

    private static void CollectConstructionEdges(
        SyntaxView node,
        string callerQualified,
        string callerModule,
        HashSet<string> importedModules,
        Dictionary<string, string> typeQualifiers,
        Dictionary<string, List<string>> typeByShortName,
        Dictionary<string, HashSet<string>> graph)
    {
        foreach (var (qualifier, typeName) in CollectConstructedTypeRefs(node))
        {
            var owner = ResolveConstrainedType(
                qualifier, typeName, callerModule, importedModules, typeQualifiers, typeByShortName);
            if (owner is null) continue;
            var key = CallGraph.CheckNodeKey(owner, typeName);
            if (graph.ContainsKey(key))
                graph[callerQualified].Add(key);
        }
    }

    private static string? ResolveConstrainedType(
        string? qualifier,
        string typeName,
        string callerModule,
        HashSet<string> importedModules,
        Dictionary<string, string> typeQualifiers,
        Dictionary<string, List<string>> typeByShortName)
    {
        if (!typeByShortName.TryGetValue(typeName, out var owners) || owners.Count == 0)
            return null;

        if (qualifier is not null)
        {
            var module = typeQualifiers.TryGetValue(qualifier, out var aliased) ? aliased
                : (importedModules.Contains(qualifier)
                    || string.Equals(qualifier, callerModule, StringComparison.Ordinal)) ? qualifier
                : null;
            return module is not null && owners.Contains(module) ? module : null;
        }

        if (owners.Contains(callerModule)) return callerModule;
        foreach (var owner in owners)
            if (importedModules.Contains(owner)) return owner;
        return null;
    }

    private static IEnumerable<(string? Qualifier, string TypeName)> CollectConstructedTypeRefs(SyntaxView view)
    {
        switch (view)
        {
            case ConstructExpressionSyntax { Bare: false, Type.Name: { Length: > 0 } name }:
            {
                var dot = name.LastIndexOf('.');
                yield return dot < 0
                    ? (null, name)
                    : (name.Substring(0, dot), name.Substring(dot + 1));
                goto default;
            }
            case CallExpressionSyntax { Target: QualifiedNameExpressionSyntax { Parts: { Count: >= 2 } parts } }
                when parts[parts.Count - 1] is "Create" or "Parse":
            {
                var typeName = parts[parts.Count - 2];
                var qualifier = parts.Count >= 3
                    ? string.Join(".", parts.Take(parts.Count - 2))
                    : null;
                yield return (qualifier, typeName);
                goto default;
            }
            default:
                foreach (var child in SyntaxWalk.EvaluatedChildren(view))
                    foreach (var r in CollectConstructedTypeRefs(child))
                        yield return r;
                break;
        }
    }

    private static void CollectCallEdges(
        SyntaxView node,
        string callerQualified,
        string callerModule,
        HashSet<string> importedModules,
        Dictionary<string, List<Claimant>> importAliases,
        Dictionary<string, List<FunctionOwner>> byShortName,
        Dictionary<string, HashSet<string>> graph)
    {
        foreach (var (qualifier, calleeName) in CollectCalleeRefs(node))
        {
            var calleeQualified = ResolveCallee(qualifier, calleeName, callerModule, importedModules, importAliases, byShortName);
            if (calleeQualified is not null && graph.ContainsKey(calleeQualified))
                graph[callerQualified].Add(calleeQualified);
        }
    }

    private static string? ResolveCallee(
        string? qualifier,
        string shortName,
        string callerModule,
        HashSet<string> importedModules,
        Dictionary<string, List<Claimant>> importAliases,
        Dictionary<string, List<FunctionOwner>> byShortName)
    {
        if (qualifier is not null)
        {
            if (importAliases.TryGetValue(qualifier, out var claimed))
            {
                byShortName.TryGetValue(shortName, out var declaring);
                foreach (var candidate in claimed)
                    if (declaring?.FirstOrDefault(owner => string.Equals(owner.Module, candidate.Module, StringComparison.Ordinal))
                            is { Function: { } function }
                        && candidate.Brings(function))
                    {
                        return candidate.Module + "." + shortName;
                    }
                return null;
            }

            // Direct module path (e.g. `Test.B.F()`).
            if (importedModules.Contains(qualifier) || string.Equals(qualifier, callerModule, StringComparison.Ordinal))
                return qualifier + "." + shortName;

            return null;
        }

        if (!byShortName.TryGetValue(shortName, out var owners) || owners.Count == 0)
            return null;

        if (owners.Any(owner => string.Equals(owner.Module, callerModule, StringComparison.Ordinal)))
            return callerModule + "." + shortName;

        foreach (var owner in owners)
            if (importAliases.TryGetValue(owner.Module, out var claimed)
                && claimed.Any(candidate => string.Equals(candidate.Module, owner.Module, StringComparison.Ordinal)
                    && candidate.Brings(owner.Function)))
                return owner.Module + "." + shortName;

        return null;
    }

    private static IEnumerable<(string? Qualifier, string Name)> CollectCalleeRefs(SyntaxView view)
    {
        if (view is CallExpressionSyntax call)
        {
            switch (call.Target)
            {
                case NameExpressionSyntax { Name: { } name }:
                    yield return (null, name);
                    break;
                case QualifiedNameExpressionSyntax { Parts: { Count: >= 2 } parts }:
                    yield return (string.Join(".", parts.Take(parts.Count - 1)), parts[parts.Count - 1]);
                    break;
                case QualifiedNameExpressionSyntax { Parts: [var single] }:
                    yield return (null, single);
                    break;
                case MemberAccessExpressionSyntax { MemberName: { } memberName }:
                    // UFCS: `obj.fn(args)` ≡ `fn(obj, args)`.
                    yield return (null, memberName);
                    break;
            }
        }

        foreach (var child in SyntaxWalk.EvaluatedChildren(view))
            foreach (var r in CollectCalleeRefs(child))
                yield return r;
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

            var ownCheck = component.Count == 1 && start.StartsWith(CallGraph.CheckNodePrefix, StringComparison.Ordinal);
            var pathDisplay = string.Join(" → ", cyclePath.Select(n => displayNames[n])) + " → " + displayNames[cyclePath[0]];

            foreach (var name in component.OrderBy(n => (locations[n].Line, locations[n].Column, n), Comparer<(int, int, string)>.Default))
            {
                yield return new ModuleDiagnostic(
                    modules.TryGetValue(name, out var module) ? module : null,
                    new Diagnostic(
                        DiagnosticCodes.RecursiveCallGraph,
                        $"Recursion detected in `{displayNames[name]}` (cycle: {pathDisplay}); " + (ownCheck
                        ? "a check runs for each value of its type, so it cannot make one. Read the value or its fields. " +
                        "A function that the check calls, and a case that it rejects with, take the base type."
                        : "Trulic functions must terminate by construction. Use a bounded " +
                        "collection operation (`.map`, `.filter`, `.fold`) or push traversal " +
                        "to the host."),
                        DiagnosticSeverity.Error,
                        locations[name]));
            }
        }
    }
}
