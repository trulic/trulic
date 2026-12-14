using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public sealed class CallGraph
{
    public IReadOnlyDictionary<string, HashSet<string>> Edges { get; }

    public IReadOnlyDictionary<string, HashSet<string>> BodyEdges { get; }

    public IReadOnlyDictionary<string, SourceLocation> Locations { get; }

    public IReadOnlyDictionary<string, string> DisplayNames { get; }

    public IReadOnlyDictionary<string, string> Modules { get; }

    public IReadOnlyCollection<string> ExternNodes => _externNodes;

    public IReadOnlyDictionary<string, string> ExternJustifications { get; }

    private readonly HashSet<string> _externNodes;
    private readonly Dictionary<string, List<FunctionOwner>> _byShortName;
    private readonly Dictionary<string, ModuleImports> _importsByModule;
    private readonly Dictionary<string, List<string>> _typeByShortName;

    private CallGraph(
        Dictionary<string, HashSet<string>> edges,
        Dictionary<string, HashSet<string>> bodyEdges,
        Dictionary<string, SourceLocation> locations,
        Dictionary<string, string> displayNames,
        Dictionary<string, string> modules,
        HashSet<string> externNodes,
        Dictionary<string, string> externJustifications,
        Dictionary<string, List<FunctionOwner>> byShortName,
        Dictionary<string, ModuleImports> importsByModule,
        Dictionary<string, List<string>> typeByShortName)
    {
        Edges = edges;
        BodyEdges = bodyEdges;
        Locations = locations;
        DisplayNames = displayNames;
        Modules = modules;
        _externNodes = externNodes;
        ExternJustifications = externJustifications;
        _byShortName = byShortName;
        _importsByModule = importsByModule;
        _typeByShortName = typeByShortName;
    }

    private readonly record struct ModuleImports(
        HashSet<string> Modules,
        Dictionary<string, List<Claimant>> Aliases,
        Dictionary<string, string> TypeQualifiers);

    private readonly record struct FunctionOwner(string Module, string Name, bool IsImportable);

    private readonly record struct Claimant(string Module, IReadOnlyList<IReadOnlyList<string>> TypeLists)
    {
        public bool Brings(FunctionOwner owner) =>
            owner.IsImportable
            && TypeLists.Any(list => list.Count == 0 || list.Contains(owner.Name, StringComparer.Ordinal));

        public Claimant Merge(IReadOnlyList<string> typeList) => this with { TypeLists = [.. TypeLists, typeList] };

        public static Claimant Of(string modulePath, IReadOnlyList<string> typeList) => new(modulePath, [typeList]);
    }

    public bool IsExtern(string fqn) => _externNodes.Contains(fqn);

    public string? Resolve(string? qualifier, string shortName, string callerModule)
    {
        var imports = _importsByModule.TryGetValue(callerModule, out var mi)
            ? mi
            : new ModuleImports(
                new HashSet<string>(StringComparer.Ordinal),
                new Dictionary<string, List<Claimant>>(StringComparer.Ordinal),
                new Dictionary<string, string>(StringComparer.Ordinal));
        var resolved = ResolveCallee(qualifier, shortName, callerModule, imports.Modules, imports.Aliases, _byShortName);
        return resolved is not null && Edges.ContainsKey(resolved) ? resolved : null;
    }

    public static CallGraph Build(IReadOnlyList<ModuleSyntax> modules) =>
        BuildSyntax(modules, resolvedNames: null);

    public static CallGraph Build(IReadOnlyList<ModuleDecl> modules)
    {
        var syntaxes = new ModuleSyntax[modules.Count];
        var resolvedNames = new string[modules.Count];
        for (var i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            if (module.SyntaxTree is not { } tree
                || (tree.Module is not null
                    && (!ReferenceEquals(module.Declarations, tree.Module.Declarations)
                        || !ReferenceEquals(module.Imports, tree.Module.Imports)))
                || ModuleSyntax.Of(tree) is not { } syntax)
            {
                return BuildFromAst(modules);
            }
            syntaxes[i] = syntax;
            resolvedNames[i] = module.Name;
        }
        return BuildSyntax(syntaxes, resolvedNames);
    }

    private static CallGraph BuildSyntax(IReadOnlyList<ModuleSyntax> modules, string[]? resolvedNames)
    {
        var graph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var bodyGraph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var locations = new Dictionary<string, SourceLocation>(StringComparer.Ordinal);
        var displayNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var nodeModules = new Dictionary<string, string>(StringComparer.Ordinal);
        var externNodes = new HashSet<string>(StringComparer.Ordinal);
        var externJustifications = new Dictionary<string, string>(StringComparer.Ordinal);

        var byShortName = new Dictionary<string, List<FunctionOwner>>(StringComparer.Ordinal);
        var constrainedTypes = new List<(string Module, string TypeName, string Key, IReadOnlyList<CheckClauseSyntax> Checks)>();
        var typeByShortName = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        for (var i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            var moduleName = resolvedNames is not null ? resolvedNames[i] : module.Name ?? "";

            foreach (var func in module.Declarations.OfType<FunctionDeclarationSyntax>())
            {
                var funcName = func.Name ?? "";
                var qualified = moduleName + "." + funcName;
                graph[qualified] = new HashSet<string>(StringComparer.Ordinal);
                bodyGraph[qualified] = new HashSet<string>(StringComparer.Ordinal);
                locations[qualified] = func.Location;
                displayNames[qualified] = funcName;
                nodeModules[qualified] = moduleName;
                if (func.FunctionKind == FunctionKind.Extern)
                {
                    externNodes.Add(qualified);
                    if (func.Because is { } because)
                        externJustifications[qualified] = because;
                }

                if (!byShortName.TryGetValue(funcName, out var owners))
                {
                    owners = [];
                    byShortName[funcName] = owners;
                }
                owners.Add(new FunctionOwner(moduleName, funcName, func.Visibility.IsImportable()));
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

                var key = CheckNodeKey(moduleName, typeName);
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
        for (var i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            var moduleName = resolvedNames is not null ? resolvedNames[i] : module.Name ?? "";
            var importedModules = new HashSet<string>(StringComparer.Ordinal);
            var importAliases = new Dictionary<string, List<Claimant>>(StringComparer.Ordinal);
            var typeQualifiers = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var imp in module.Imports)
            {
                if (imp.ModulePath is not { } path)
                    continue;
                importedModules.Add(path);
                foreach (var qualifier in QualifiersOf(imp, path))
                {
                    if (!importAliases.TryGetValue(qualifier, out var claimed))
                    {
                        claimed = new List<Claimant>(1);
                        importAliases[qualifier] = claimed;
                    }
                    var seen = claimed.FindIndex(c => string.Equals(
                        c.Module, path, StringComparison.Ordinal));
                    if (seen < 0)
                        claimed.Add(Claimant.Of(path, imp.TypeList));
                    else
                        claimed[seen] = claimed[seen].Merge(imp.TypeList);
                }

                var alias = string.IsNullOrEmpty(imp.Alias) ? LastSegment(path) : imp.Alias!;
                typeQualifiers[alias] = path;
            }
            importsByModule[moduleName] = new ModuleImports(importedModules, importAliases, typeQualifiers);

            foreach (var func in module.Declarations.OfType<FunctionDeclarationSyntax>())
            {
                if (func.FunctionKind == FunctionKind.Extern || func.Body is null) continue;

                var qualified = moduleName + "." + (func.Name ?? "");
                CollectFromFunction(func, qualified, moduleName, importedModules, importAliases, byShortName, graph, bodyGraph);

                CollectConstructionEdges(func.Body, qualified, moduleName, importedModules, typeQualifiers, typeByShortName, graph);
                foreach (var check in func.Checks)
                {
                    if (check.Condition is not null)
                        CollectConstructionEdges(check.Condition, qualified, moduleName, importedModules, typeQualifiers, typeByShortName, graph);
                    if (check.RejectsExpr is not null)
                        CollectConstructionEdges(check.RejectsExpr, qualified, moduleName, importedModules, typeQualifiers, typeByShortName, graph);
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
                    CollectCallEdges(check.Condition, key, typeModule, imports.Modules, imports.Aliases, byShortName, graph, alsoInto: null);
                    CollectConstructionEdges(check.Condition, key, typeModule, imports.Modules, imports.TypeQualifiers, typeByShortName, graph);
                }
                if (check.RejectsExpr is not null)
                {
                    CollectCallEdges(check.RejectsExpr, key, typeModule, imports.Modules, imports.Aliases, byShortName, graph, alsoInto: null);
                    CollectConstructionEdges(check.RejectsExpr, key, typeModule, imports.Modules, imports.TypeQualifiers, typeByShortName, graph);
                }
            }
        }

        return new CallGraph(graph, bodyGraph, locations, displayNames, nodeModules, externNodes, externJustifications, byShortName, importsByModule, typeByShortName);
    }

    private static CallGraph BuildFromAst(IReadOnlyList<ModuleDecl> modules)
    {
        var graph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var bodyGraph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var locations = new Dictionary<string, SourceLocation>(StringComparer.Ordinal);
        var displayNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var nodeModules = new Dictionary<string, string>(StringComparer.Ordinal);
        var externNodes = new HashSet<string>(StringComparer.Ordinal);
        var externJustifications = new Dictionary<string, string>(StringComparer.Ordinal);

        var byShortName = new Dictionary<string, List<FunctionOwner>>(StringComparer.Ordinal);
        var constrainedTypes = new List<(string Module, string TypeName, string Key, IReadOnlyList<CheckClause> Checks)>();
        var typeByShortName = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            foreach (var func in module.Declarations.OfType<FunctionDecl>())
            {
                var qualified = module.Name + "." + func.Name;
                graph[qualified] = new HashSet<string>(StringComparer.Ordinal);
                bodyGraph[qualified] = new HashSet<string>(StringComparer.Ordinal);
                locations[qualified] = func.Location;
                displayNames[qualified] = func.Name;
                nodeModules[qualified] = module.Name;
                if (func.Kind == FunctionKind.Extern)
                {
                    externNodes.Add(qualified);
                    if (func.Because is { } because)
                        externJustifications[qualified] = because;
                }

                if (!byShortName.TryGetValue(func.Name, out var owners))
                {
                    owners = [];
                    byShortName[func.Name] = owners;
                }
                owners.Add(new FunctionOwner(module.Name, func.Name, func.Visibility.IsImportable()));
            }

            foreach (var decl in module.Declarations)
            {
                var typeName = TypeDeclName(decl);
                var checks = ChecksOf(decl);
                if (typeName is null || checks is null || checks.Count == 0) continue;

                var key = CheckNodeKey(module.Name, typeName);
                graph[key] = new HashSet<string>(StringComparer.Ordinal);
                locations[key] = decl.Location;
                displayNames[key] = typeName + " (check)";
                nodeModules[key] = module.Name;
                constrainedTypes.Add((module.Name, typeName, key, checks));

                if (!typeByShortName.TryGetValue(typeName, out var towners))
                {
                    towners = [];
                    typeByShortName[typeName] = towners;
                }
                towners.Add(module.Name);
            }
        }

        var importsByModule = new Dictionary<string, ModuleImports>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            var importedModules = new HashSet<string>(
                module.Imports.Select(i => i.ModulePath),
                StringComparer.Ordinal);

            var importAliases = new Dictionary<string, List<Claimant>>(StringComparer.Ordinal);
            foreach (var imp in module.Imports)
                foreach (var qualifier in ImportBindings.QualifiersOf(imp))
                {
                    if (!importAliases.TryGetValue(qualifier, out var claimed))
                    {
                        claimed = new List<Claimant>(1);
                        importAliases[qualifier] = claimed;
                    }
                    var seen = claimed.FindIndex(c => string.Equals(
                        c.Module, imp.ModulePath, StringComparison.Ordinal));
                    if (seen < 0)
                        claimed.Add(Claimant.Of(imp.ModulePath, imp.TypeList));
                    else
                        claimed[seen] = claimed[seen].Merge(imp.TypeList);
                }

            var typeQualifiers = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var imp in module.Imports)
            {
                var alias = string.IsNullOrEmpty(imp.Alias)
                    ? LastSegment(imp.ModulePath)
                    : imp.Alias!;
                typeQualifiers[alias] = imp.ModulePath;
            }
            importsByModule[module.Name] = new ModuleImports(importedModules, importAliases, typeQualifiers);

            foreach (var func in module.Declarations.OfType<FunctionDecl>())
            {
                if (func.Kind == FunctionKind.Extern || func.Body is null) continue;

                var qualified = module.Name + "." + func.Name;
                CollectFromFunction(func, qualified, module.Name, importedModules, importAliases, byShortName, graph, bodyGraph);

                CollectConstructionEdges(func.Body, qualified, module.Name, importedModules, typeQualifiers, typeByShortName, graph);
                foreach (var check in func.Checks)
                {
                    CollectConstructionEdges(check.Condition, qualified, module.Name, importedModules, typeQualifiers, typeByShortName, graph);
                    CollectConstructionEdges(check.RejectsExpr, qualified, module.Name, importedModules, typeQualifiers, typeByShortName, graph);
                }
            }
        }

        foreach (var (typeModule, _, key, checks) in constrainedTypes)
        {
            var imports = importsByModule[typeModule];
            foreach (var check in checks)
            {
                CollectCallEdges(check.Condition, key, typeModule, imports.Modules, imports.Aliases, byShortName, graph, alsoInto: null);
                CollectCallEdges(check.RejectsExpr, key, typeModule, imports.Modules, imports.Aliases, byShortName, graph, alsoInto: null);
                CollectConstructionEdges(check.Condition, key, typeModule, imports.Modules, imports.TypeQualifiers, typeByShortName, graph);
                CollectConstructionEdges(check.RejectsExpr, key, typeModule, imports.Modules, imports.TypeQualifiers, typeByShortName, graph);
            }
        }

        return new CallGraph(graph, bodyGraph, locations, displayNames, nodeModules, externNodes, externJustifications, byShortName, importsByModule, typeByShortName);
    }

    internal bool IntroducesCycle(string moduleName, FunctionDeclarationSyntax func)
    {
        if (func.FunctionKind == FunctionKind.Extern || func.Body is null)
            return false;
        if (!_importsByModule.TryGetValue(moduleName, out var imports))
            return false;

        var qualified = moduleName + "." + (func.Name ?? "");
        var tempGraph = new Dictionary<string, HashSet<string>>(1, StringComparer.Ordinal)
        {
            [qualified] = new HashSet<string>(StringComparer.Ordinal),
        };
        var tempBody = new Dictionary<string, HashSet<string>>(1, StringComparer.Ordinal)
        {
            [qualified] = new HashSet<string>(StringComparer.Ordinal),
        };
        CollectFromFunction(func, qualified, moduleName, imports.Modules, imports.Aliases, _byShortName, tempGraph, tempBody);
        CollectConstructionEdges(func.Body, qualified, moduleName, imports.Modules, imports.TypeQualifiers, _typeByShortName, tempGraph);
        foreach (var check in func.Checks)
        {
            if (check.Condition is not null)
                CollectConstructionEdges(check.Condition, qualified, moduleName, imports.Modules, imports.TypeQualifiers, _typeByShortName, tempGraph);
            if (check.RejectsExpr is not null)
                CollectConstructionEdges(check.RejectsExpr, qualified, moduleName, imports.Modules, imports.TypeQualifiers, _typeByShortName, tempGraph);
        }

        return IntroducesCycleEdges(qualified, tempGraph[qualified]);
    }

    internal bool IntroducesCycle(string moduleName, FunctionDecl func)
    {
        if (func.Kind == FunctionKind.Extern || func.Body is null)
            return false;
        if (!_importsByModule.TryGetValue(moduleName, out var imports))
            return false;

        var qualified = moduleName + "." + func.Name;
        var tempGraph = new Dictionary<string, HashSet<string>>(1, StringComparer.Ordinal)
        {
            [qualified] = new HashSet<string>(StringComparer.Ordinal),
        };
        var tempBody = new Dictionary<string, HashSet<string>>(1, StringComparer.Ordinal)
        {
            [qualified] = new HashSet<string>(StringComparer.Ordinal),
        };
        CollectFromFunction(func, qualified, moduleName, imports.Modules, imports.Aliases, _byShortName, tempGraph, tempBody);
        CollectConstructionEdges(func.Body, qualified, moduleName, imports.Modules, imports.TypeQualifiers, _typeByShortName, tempGraph);
        foreach (var check in func.Checks)
        {
            CollectConstructionEdges(check.Condition, qualified, moduleName, imports.Modules, imports.TypeQualifiers, _typeByShortName, tempGraph);
            CollectConstructionEdges(check.RejectsExpr, qualified, moduleName, imports.Modules, imports.TypeQualifiers, _typeByShortName, tempGraph);
        }

        return IntroducesCycleEdges(qualified, tempGraph[qualified]);
    }

    private bool IntroducesCycleEdges(string qualified, HashSet<string> newEdges)
    {
        if (newEdges.Count == 0)
            return false;
        if (newEdges.Contains(qualified))
            return true;

        Edges.TryGetValue(qualified, out var baselineEdges);
        HashSet<string>? visited = null;
        Stack<string>? stack = null;
        foreach (var edge in newEdges)
        {
            if (baselineEdges is not null && baselineEdges.Contains(edge))
                continue;
            visited ??= new HashSet<string>(StringComparer.Ordinal);
            stack ??= new Stack<string>();
            if (!visited.Add(edge))
                continue;
            stack.Push(edge);
            while (stack.Count > 0)
            {
                var cur = stack.Pop();
                if (string.Equals(cur, qualified, StringComparison.Ordinal))
                    return true;
                if (!Edges.TryGetValue(cur, out var nexts))
                    continue;
                foreach (var next in nexts)
                {
                    if (string.Equals(next, qualified, StringComparison.Ordinal))
                        return true;
                    if (visited.Add(next))
                        stack.Push(next);
                }
            }
        }
        return false;
    }

    private static List<string> QualifiersOf(ImportSyntax import, string modulePath)
    {
        var qualifiers = new List<string>(3);
        void Add(string? spelling)
        {
            if (!string.IsNullOrEmpty(spelling) && !qualifiers.Contains(spelling!, StringComparer.Ordinal))
                qualifiers.Add(spelling!);
        }
        Add(import.Alias);
        Add(LastSegment(modulePath));
        Add(modulePath);
        return qualifiers;
    }

    private static string LastSegment(string path)
    {
        var dot = path.LastIndexOf('.');
        return dot < 0 ? path : path.Substring(dot + 1);
    }

    private static void CollectFromFunction(
        FunctionDeclarationSyntax func,
        string callerQualified,
        string callerModule,
        HashSet<string> importedModules,
        Dictionary<string, List<Claimant>> importAliases,
        Dictionary<string, List<FunctionOwner>> byShortName,
        Dictionary<string, HashSet<string>> graph,
        Dictionary<string, HashSet<string>> bodyGraph)
    {
        void WalkSemantic(SyntaxView node) =>
            CollectCallEdges(node, callerQualified, callerModule, importedModules, importAliases, byShortName, graph, bodyGraph);

        if (func.Body is not null)
            WalkSemantic(func.Body);

        foreach (var check in func.Checks)
        {
            if (check.Condition is not null)
                WalkSemantic(check.Condition);
            if (check.RejectsExpr is not null)
                WalkSemantic(check.RejectsExpr);
        }
    }

    private static void CollectFromFunction(
        FunctionDecl func,
        string callerQualified,
        string callerModule,
        HashSet<string> importedModules,
        Dictionary<string, List<Claimant>> importAliases,
        Dictionary<string, List<FunctionOwner>> byShortName,
        Dictionary<string, HashSet<string>> graph,
        Dictionary<string, HashSet<string>> bodyGraph)
    {
        void WalkSemantic(AstNode node) =>
            CollectCallEdges(node, callerQualified, callerModule, importedModules, importAliases, byShortName, graph, bodyGraph);

        if (func.Body is not null)
            WalkSemantic(func.Body);

        foreach (var check in func.Checks)
        {
            WalkSemantic(check.Condition);
            WalkSemantic(check.RejectsExpr);
        }
    }

    internal static string CheckNodeKey(string module, string typeName) =>
        "check:" + module + "." + typeName;

    private static string? TypeDeclName(AstNode decl) => decl switch
    {
        TypeAliasDecl a => a.Name,
        ShapeDecl s => s.Name,
        EntityDecl e => e.Name,
        _ => null,
    };

    private static IReadOnlyList<CheckClause>? ChecksOf(AstNode decl) => decl switch
    {
        TypeAliasDecl a => a.Checks,
        ShapeDecl s => s.Checks,
        EntityDecl e => e.Checks,
        _ => null,
    };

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
            var key = CheckNodeKey(owner, typeName);
            if (graph.ContainsKey(key))
                graph[callerQualified].Add(key);
        }
    }

    private static void CollectConstructionEdges(
        AstNode? node,
        string callerQualified,
        string callerModule,
        HashSet<string> importedModules,
        Dictionary<string, string> typeQualifiers,
        Dictionary<string, List<string>> typeByShortName,
        Dictionary<string, HashSet<string>> graph)
    {
        if (node is null) return;
        foreach (var (qualifier, typeName) in CollectConstructedTypeRefs(node))
        {
            var owner = ResolveConstrainedType(
                qualifier, typeName, callerModule, importedModules, typeQualifiers, typeByShortName);
            if (owner is null) continue;
            var key = CheckNodeKey(owner, typeName);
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

    private static IEnumerable<(string? Qualifier, string TypeName)> CollectConstructedTypeRefs(AstNode node)
    {
        switch (node)
        {
            case ConstructExpr ctor:
                {
                    var name = ctor.Type.Name;
                    var dot = name.LastIndexOf('.');
                    yield return dot < 0
                        ? (null, name)
                        : (name.Substring(0, dot), name.Substring(dot + 1));
                }
                goto default;
            case CallExpr call:
                if (call.Target is QualifiedIdentifierExpr qid && qid.Parts.Count >= 2
                    && qid.Parts[qid.Parts.Count - 1] is "Create" or "Parse")
                {
                    var typeName = qid.Parts[qid.Parts.Count - 2];
                    var qualifier = qid.Parts.Count >= 3
                        ? string.Join(".", qid.Parts.Take(qid.Parts.Count - 2))
                        : null;
                    yield return (qualifier, typeName);
                }
                goto default;
            default:
                foreach (var child in AstWalk.EvaluatedChildren(node))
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
        Dictionary<string, HashSet<string>> graph,
        Dictionary<string, HashSet<string>>? alsoInto)
    {
        foreach (var (qualifier, calleeName) in CollectCalleeRefs(node))
        {
            var calleeQualified = ResolveCallee(qualifier, calleeName, callerModule, importedModules, importAliases, byShortName);
            if (calleeQualified is not null && graph.ContainsKey(calleeQualified))
            {
                graph[callerQualified].Add(calleeQualified);
                alsoInto?[callerQualified].Add(calleeQualified);
            }
        }
    }

    private static void CollectCallEdges(
        AstNode node,
        string callerQualified,
        string callerModule,
        HashSet<string> importedModules,
        Dictionary<string, List<Claimant>> importAliases,
        Dictionary<string, List<FunctionOwner>> byShortName,
        Dictionary<string, HashSet<string>> graph,
        Dictionary<string, HashSet<string>>? alsoInto)
    {
        foreach (var (qualifier, calleeName) in CollectCalleeRefs(node))
        {
            var calleeQualified = ResolveCallee(qualifier, calleeName, callerModule, importedModules, importAliases, byShortName);
            if (calleeQualified is not null && graph.ContainsKey(calleeQualified))
            {
                graph[callerQualified].Add(calleeQualified);
                alsoInto?[callerQualified].Add(calleeQualified);
            }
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
                if (byShortName.TryGetValue(shortName, out var declaring))
                {
                    foreach (var candidate in claimed)
                    {
                        for (var i = 0; i < declaring.Count; i++)
                        {
                            if (string.Equals(declaring[i].Module, candidate.Module, StringComparison.Ordinal))
                            {
                                if (candidate.Brings(declaring[i]))
                                    return candidate.Module + "." + shortName;
                                break;
                            }
                        }
                    }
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
                    && candidate.Brings(owner)))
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

    private static IEnumerable<(string? Qualifier, string Name)> CollectCalleeRefs(AstNode node)
    {
        if (node is CallExpr call)
        {
            switch (call.Target)
            {
                case IdentifierExpr id:
                    yield return (null, id.Name);
                    break;
                case QualifiedIdentifierExpr qid when qid.Parts.Count >= 2:
                    var qual = string.Join(".", qid.Parts.Take(qid.Parts.Count - 1));
                    yield return (qual, qid.Parts[qid.Parts.Count - 1]);
                    break;
                case QualifiedIdentifierExpr qid:
                    yield return (null, qid.Parts[0]);
                    break;
                case MemberAccessExpr ma:
                    // UFCS: `obj.fn(args)` ≡ `fn(obj, args)`.
                    yield return (null, ma.MemberName);
                    break;
            }
        }

        foreach (var child in AstWalk.EvaluatedChildren(node))
            foreach (var r in CollectCalleeRefs(child))
                yield return r;
    }
}
