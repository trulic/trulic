using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// A shared, cross-module directed call graph keyed on fully-qualified
/// function names (<c>"Module.Function"</c>), with edges pointing from caller
/// to callee. Consolidates the graph construction, AST call-target extraction,
/// and import-aware callee resolution that were previously inlined in
/// <see cref="RecursionAnalyzer"/>, so every reachability analysis
/// (recursion-cycle detection, extern-taint propagation) builds on one
/// traversal and one resolver instead of a bespoke copy each.
/// <para>
/// Unlike the old per-analysis graph, <c>extern</c> declarations are kept as
/// <em>sink nodes</em>: they are registered (and recorded in
/// <see cref="ExternNodes"/>) so a call can resolve to them, but they have no
/// outgoing edges because they have no body the spec can see through. A sink
/// can never participate in a cycle, so this is transparent to recursion
/// detection while giving <see cref="ExternTaintAnalyzer"/> the boundary nodes
/// it needs.
/// </para>
/// </summary>
public sealed class CallGraph
{
    /// <summary>
    /// Adjacency: caller FQN → set of callee FQNs, over <em>every</em>
    /// expression context (body, check clauses, and verify-block assertions).
    /// This is the graph recursion detection runs on — a self-call hidden in
    /// a verify input still breaks the termination guarantee.
    /// </summary>
    public IReadOnlyDictionary<string, HashSet<string>> Edges { get; }

    /// <summary>
    /// Adjacency restricted to a function's executable semantics: body and
    /// check-clause edges only, <em>excluding</em> verify-block edges. Proof
    /// discharge encodes only bodies and checks, so reachability questions
    /// about what the SMT encoder can see (extern taint, <c>reachesExtern</c>)
    /// must use this graph — a test fixture that calls an extern does not make
    /// the function under test depend on it.
    /// </summary>
    public IReadOnlyDictionary<string, HashSet<string>> BodyEdges { get; }

    /// <summary>Declaration location per function FQN, for diagnostics.</summary>
    public IReadOnlyDictionary<string, SourceLocation> Locations { get; }

    /// <summary>Short (unqualified) display name per function FQN.</summary>
    public IReadOnlyDictionary<string, string> DisplayNames { get; }

    /// <summary>The subset of nodes that are <c>extern</c> declarations.</summary>
    public IReadOnlyCollection<string> ExternNodes => _externNodes;

    private readonly HashSet<string> _externNodes;
    private readonly Dictionary<string, List<string>> _byShortName;
    private readonly Dictionary<string, ModuleImports> _importsByModule;

    private CallGraph(
        Dictionary<string, HashSet<string>> edges,
        Dictionary<string, HashSet<string>> bodyEdges,
        Dictionary<string, SourceLocation> locations,
        Dictionary<string, string> displayNames,
        HashSet<string> externNodes,
        Dictionary<string, List<string>> byShortName,
        Dictionary<string, ModuleImports> importsByModule)
    {
        Edges = edges;
        BodyEdges = bodyEdges;
        Locations = locations;
        DisplayNames = displayNames;
        _externNodes = externNodes;
        _byShortName = byShortName;
        _importsByModule = importsByModule;
    }

    private readonly record struct ModuleImports(
        HashSet<string> Modules,
        Dictionary<string, string> Aliases);

    /// <summary>Whether the given FQN is an <c>extern</c> declaration node.</summary>
    public bool IsExtern(string fqn) => _externNodes.Contains(fqn);

    /// <summary>
    /// Resolve a written call target — its optional qualifier path and short
    /// name, as produced by the call-graph extractor — to a callee FQN, using
    /// <paramref name="callerModule"/>'s import context. Returns <c>null</c>
    /// when the target resolves to no known function node (e.g. a variant
    /// constructor or an unresolved name).
    /// </summary>
    public string? Resolve(string? qualifier, string shortName, string callerModule)
    {
        var imports = _importsByModule.TryGetValue(callerModule, out var mi)
            ? mi
            : new ModuleImports(new HashSet<string>(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.Ordinal));
        var resolved = ResolveCallee(qualifier, shortName, callerModule, imports.Modules, imports.Aliases, _byShortName);
        return resolved is not null && Edges.ContainsKey(resolved) ? resolved : null;
    }

    /// <summary>
    /// Build the call graph across <paramref name="modules"/>. Every user
    /// function (extern and bodied) becomes a node; edges are collected from
    /// each bodied function's body, check clauses, and verify-block
    /// assertions.
    /// </summary>
    public static CallGraph Build(IReadOnlyList<ModuleDecl> modules)
    {
        var graph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var bodyGraph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var locations = new Dictionary<string, SourceLocation>(StringComparer.Ordinal);
        var displayNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var externNodes = new HashSet<string>(StringComparer.Ordinal);

        // First pass: register every user function so name resolution can see
        // them, regardless of import visibility. Only genuine `extern`
        // declarations are recorded in ExternNodes — a bodyless non-extern
        // function (degenerate; the parser requires a body for
        // pure/contextual) is still a sink (it contributes no edges) but must
        // not seed extern taint, so callers of one classify as out-of-module
        // rather than being mislabelled as crossing the extern boundary.
        var byShortName = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        // Constrained types (aliases / shapes / entities with `check` clauses)
        // get a synthetic "check node": constructing the type re-runs its
        // checks, so a check that (transitively) constructs the type is a real
        // recursion vector the call graph must see (#432).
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
                if (func.Kind == FunctionKind.Extern)
                    externNodes.Add(qualified);

                if (!byShortName.TryGetValue(func.Name, out var owners))
                {
                    owners = [];
                    byShortName[func.Name] = owners;
                }
                owners.Add(module.Name);
            }

            foreach (var decl in module.Declarations)
            {
                var typeName = TypeDeclName(decl);
                var checks = ChecksOf(decl);
                if (typeName is null || checks is null || checks.Count == 0) continue;

                // Check nodes live only in the recursion graph (Edges), not in
                // BodyEdges — extern-taint reachability reasons over function
                // bodies, and a type's checks are not a function-body edge.
                var key = CheckNodeKey(module.Name, typeName);
                graph[key] = new HashSet<string>(StringComparer.Ordinal);
                locations[key] = decl.Location;
                displayNames[key] = typeName + " (check)";
                constrainedTypes.Add((module.Name, typeName, key, checks));

                if (!typeByShortName.TryGetValue(typeName, out var towners))
                {
                    towners = [];
                    typeByShortName[typeName] = towners;
                }
                towners.Add(module.Name);
            }
        }

        // Second pass: walk each bodied function and collect call edges. Sink
        // nodes (externs) contribute no edges. The per-module import context
        // is retained so cross-module resolution (Resolve) can be replayed
        // later without re-deriving it.
        var importsByModule = new Dictionary<string, ModuleImports>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            var importedModules = new HashSet<string>(
                module.Imports.Select(i => i.ModulePath),
                StringComparer.Ordinal);

            // Import aliases: every import implicitly aliases to the last
            // segment of its module path (matching SymbolTable.ImportFrom);
            // `import X as Y` overrides that with an explicit alias.
            var importAliases = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var imp in module.Imports)
            {
                var alias = string.IsNullOrEmpty(imp.Alias)
                    ? imp.ModulePath.Split('.').Last()
                    : imp.Alias!;
                importAliases[alias] = imp.ModulePath;
            }
            importsByModule[module.Name] = new ModuleImports(importedModules, importAliases);

            foreach (var func in module.Declarations.OfType<FunctionDecl>())
            {
                if (func.Kind == FunctionKind.Extern || func.Body is null) continue;

                var qualified = module.Name + "." + func.Name;
                CollectFromFunction(func, qualified, module.Name, importedModules, importAliases, byShortName, graph, bodyGraph);

                // Construction edges: a function that constructs a constrained
                // type T runs T's checks, so it depends on T's check node.
                CollectConstructionEdges(func.Body, qualified, module.Name, importedModules, importAliases, typeByShortName, graph);
                foreach (var check in func.Checks)
                {
                    CollectConstructionEdges(check.Condition, qualified, module.Name, importedModules, importAliases, typeByShortName, graph);
                    CollectConstructionEdges(check.RejectsExpr, qualified, module.Name, importedModules, importAliases, typeByShortName, graph);
                }
            }
        }

        // Check-node edges: a constrained type's checks may call functions and
        // may themselves construct constrained types. Both edges originate at
        // the type's check node, so a check → function → constructs-T → check
        // cycle is visible to recursion detection (#432).
        foreach (var (typeModule, _, key, checks) in constrainedTypes)
        {
            var imports = importsByModule[typeModule];
            foreach (var check in checks)
            {
                CollectCallEdges(check.Condition, key, typeModule, imports.Modules, imports.Aliases, byShortName, graph, alsoInto: null);
                CollectCallEdges(check.RejectsExpr, key, typeModule, imports.Modules, imports.Aliases, byShortName, graph, alsoInto: null);
                CollectConstructionEdges(check.Condition, key, typeModule, imports.Modules, imports.Aliases, typeByShortName, graph);
                CollectConstructionEdges(check.RejectsExpr, key, typeModule, imports.Modules, imports.Aliases, typeByShortName, graph);
            }
        }

        return new CallGraph(graph, bodyGraph, locations, displayNames, externNodes, byShortName, importsByModule);
    }

    /// <summary>
    /// Collect call edges from every expression context inside a function
    /// declaration — body, check-clause conditions and reject expressions,
    /// and verify-block assertions (both inputs and expectation values).
    /// Body and check edges land in both <paramref name="graph"/> and
    /// <paramref name="bodyGraph"/>; verify-block edges are test fixtures,
    /// not executable semantics, so they land only in <paramref name="graph"/>.
    /// </summary>
    private static void CollectFromFunction(
        FunctionDecl func,
        string callerQualified,
        string callerModule,
        HashSet<string> importedModules,
        Dictionary<string, string> importAliases,
        Dictionary<string, List<string>> byShortName,
        Dictionary<string, HashSet<string>> graph,
        Dictionary<string, HashSet<string>> bodyGraph)
    {
        void WalkSemantic(AstNode node) =>
            CollectCallEdges(node, callerQualified, callerModule, importedModules, importAliases, byShortName, graph, bodyGraph);

        void WalkVerify(AstNode node) =>
            CollectCallEdges(node, callerQualified, callerModule, importedModules, importAliases, byShortName, graph, alsoInto: null);

        if (func.Body is not null)
            WalkSemantic(func.Body);

        foreach (var check in func.Checks)
        {
            WalkSemantic(check.Condition);
            WalkSemantic(check.RejectsExpr);
        }

        foreach (var verify in func.VerifyBlocks)
        {
            foreach (var assertion in verify.Assertions)
            {
                foreach (var input in assertion.Inputs)
                    WalkVerify(input);

                var expected = assertion.Expected;
                if (expected.EqualityValue is not null) WalkVerify(expected.EqualityValue);
                if (expected.RejectsValue is not null) WalkVerify(expected.RejectsValue);
                if (expected.PatternItems is not null)
                    foreach (var item in expected.PatternItems)
                        WalkVerify(item.Field ?? item.Predicate!);
                if (expected.EmitsValues is not null)
                    foreach (var emit in expected.EmitsValues)
                        WalkVerify(emit);
            }
        }
    }

    /// <summary>The synthetic graph-node key for a constrained type's checks.</summary>
    private static string CheckNodeKey(string module, string typeName) =>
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

    /// <summary>
    /// Add an edge from <paramref name="callerQualified"/> to the check node of
    /// every constrained type constructed anywhere in <paramref name="node"/> —
    /// a shape/entity literal (<c>T { ... }</c>) or a <c>T.Create</c> /
    /// <c>T.Parse</c> call. Constructing a type re-runs its checks, so this edge
    /// makes construction-mediated recursion visible to cycle detection (#432).
    /// </summary>
    private static void CollectConstructionEdges(
        AstNode? node,
        string callerQualified,
        string callerModule,
        HashSet<string> importedModules,
        Dictionary<string, string> importAliases,
        Dictionary<string, List<string>> typeByShortName,
        Dictionary<string, HashSet<string>> graph)
    {
        if (node is null) return;
        foreach (var typeName in CollectConstructedTypeRefs(node))
        {
            var owner = ResolveConstrainedType(typeName, callerModule, importedModules, typeByShortName);
            if (owner is null) continue;
            var key = CheckNodeKey(owner, typeName);
            if (graph.ContainsKey(key))
                graph[callerQualified].Add(key);
        }
    }

    /// <summary>
    /// Resolve a constructed type's short name to the module that declares it as
    /// a constrained type, preferring the caller's own module then its imports —
    /// the same first-wins discipline as function resolution.
    /// </summary>
    private static string? ResolveConstrainedType(
        string typeName,
        string callerModule,
        HashSet<string> importedModules,
        Dictionary<string, List<string>> typeByShortName)
    {
        if (!typeByShortName.TryGetValue(typeName, out var owners) || owners.Count == 0)
            return null;
        if (owners.Contains(callerModule)) return callerModule;
        foreach (var owner in owners)
            if (importedModules.Contains(owner)) return owner;
        return null;
    }

    /// <summary>
    /// Walk the AST and yield the short name of every constructed type: a
    /// <see cref="ConstructExpr"/> target, or the receiver of a <c>.Create</c> /
    /// <c>.Parse</c> call (how constrained aliases are constructed).
    /// </summary>
    private static IEnumerable<string> CollectConstructedTypeRefs(AstNode node)
    {
        switch (node)
        {
            case ConstructExpr ctor:
                yield return ctor.Type.Name;
                foreach (var a in ctor.Assignments)
                    foreach (var r in CollectConstructedTypeRefs(a.Value))
                        yield return r;
                break;
            case CallExpr call:
                if (call.Target is QualifiedIdentifierExpr qid && qid.Parts.Count >= 2
                    && qid.Parts[^1] is "Create" or "Parse")
                {
                    // `T.Create(...)` / `Mod.T.Create(...)` — the type is the
                    // segment before the factory name.
                    yield return qid.Parts[^2];
                }
                foreach (var r in CollectConstructedTypeRefs(call.Target))
                    yield return r;
                foreach (var arg in call.Arguments)
                    foreach (var r in CollectConstructedTypeRefs(arg))
                        yield return r;
                break;
            default:
                foreach (var child in ChildNodes(node))
                    foreach (var r in CollectConstructedTypeRefs(child))
                        yield return r;
                break;
        }
    }

    /// <summary>
    /// Immediate AST children of <paramref name="node"/> that may contain
    /// further expressions — the traversal surface
    /// <see cref="CollectConstructedTypeRefs"/> recurses over. Mirrors the node
    /// shapes <see cref="CollectCalleeRefs"/> walks so a construction site is
    /// never missed.
    /// </summary>
    private static IEnumerable<AstNode> ChildNodes(AstNode node)
    {
        switch (node)
        {
            case Block block:
                foreach (var s in block.Statements) yield return s;
                if (block.TrailingExpr is not null) yield return block.TrailingExpr;
                break;
            case ExprStatement expr: yield return expr.Expression; break;
            case ReturnStatement ret: yield return ret.Value; break;
            case LetStatement let: yield return let.Value; break;
            case IfStatement ifs:
                yield return ifs.Condition;
                yield return ifs.ThenBlock;
                if (ifs.ElseBlock is not null) yield return ifs.ElseBlock;
                break;
            case MemberAccessExpr member: yield return member.Object; break;
            case BinaryExpr bin: yield return bin.Left; yield return bin.Right; break;
            case UnaryExpr una: yield return una.Operand; break;
            case IfExpr ife:
                yield return ife.Condition; yield return ife.ThenBranch; yield return ife.ElseBranch;
                break;
            case IndexExpr idx: yield return idx.Collection; yield return idx.Index; break;
            case ListExpr list:
                foreach (var e in list.Elements) yield return e;
                break;
            case TableExpr table:
                foreach (var v in table.InputVars) yield return v;
                foreach (var row in table.Rows)
                {
                    foreach (var p in row.Patterns) yield return p;
                    yield return row.Result;
                }
                break;
            case SomeExpr some: yield return some.Value; break;
            case RoundedDivisionExpr rd: yield return rd.Left; yield return rd.Right; break;
            case WithExpr with:
                yield return with.Base;
                foreach (var a in with.Assignments) yield return a;
                break;
            case FieldAssignment field: yield return field.Value; break;
            case IndexedFieldAssignment indexed:
                foreach (var seg in indexed.Segments)
                    if (seg.Index is not null) yield return seg.Index;
                yield return indexed.Value;
                break;
            case EmitStatement emit: yield return emit.Event; break;
            case RejectStatement rej: yield return rej.Error; break;
            case MatchExpr match:
                yield return match.Subject;
                foreach (var arm in match.Arms)
                {
                    yield return arm.Pattern;
                    if (arm.Guard is not null) yield return arm.Guard;
                    yield return arm.Body;
                }
                break;
            case LambdaExpr lambda: yield return lambda.Body; break;
        }
    }

    private static void CollectCallEdges(
        AstNode node,
        string callerQualified,
        string callerModule,
        HashSet<string> importedModules,
        Dictionary<string, string> importAliases,
        Dictionary<string, List<string>> byShortName,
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

    /// <summary>
    /// Resolve a call to its owning module. When the call is qualified
    /// (<c>X.F(...)</c>), prefer the explicit qualifier: it may name an
    /// import alias or a module path directly. Unqualified calls fall
    /// through to the caller's own module first, then its imports.
    /// </summary>
    private static string? ResolveCallee(
        string? qualifier,
        string shortName,
        string callerModule,
        HashSet<string> importedModules,
        Dictionary<string, string> importAliases,
        Dictionary<string, List<string>> byShortName)
    {
        if (qualifier is not null)
        {
            // Aliased import: qualifier is the alias, resolve to underlying module.
            if (importAliases.TryGetValue(qualifier, out var aliased))
                return aliased + "." + shortName;

            // Direct module path (e.g. `Test.B.F()`).
            if (importedModules.Contains(qualifier) || string.Equals(qualifier, callerModule, StringComparison.Ordinal))
                return qualifier + "." + shortName;

            // A qualifier that doesn't match any module or alias is most
            // likely a union/error variant constructor (e.g.
            // `Status.Cancelled(arg)`). Returning null prevents a spurious
            // edge to any function that happens to share the short name.
            return null;
        }

        if (!byShortName.TryGetValue(shortName, out var owners) || owners.Count == 0)
            return null;

        if (owners.Contains(callerModule))
            return callerModule + "." + shortName;

        // First-wins across imports. Safe in well-formed code because
        // SymbolTable.ImportFrom rejects short-name conflicts upstream with
        // TRULIC2003 (DuplicateDeclaration).
        foreach (var owner in owners)
            if (importedModules.Contains(owner))
                return owner + "." + shortName;

        return null;
    }

    /// <summary>
    /// Walk the AST and yield <c>(qualifier?, name)</c> for every call
    /// target. <c>qualifier</c> is non-null when the call was written as
    /// <c>X.F(...)</c>; <c>X</c> may be an import alias, a module path, or a
    /// type name (the resolver disambiguates). UFCS calls
    /// (<c>obj.fn(args)</c>, represented pre-rewrite as
    /// <c>CallExpr(MemberAccessExpr(obj, "fn"), args)</c>) yield the bare
    /// member name.
    /// </summary>
    private static IEnumerable<(string? Qualifier, string Name)> CollectCalleeRefs(AstNode node)
    {
        switch (node)
        {
            case Block block:
                foreach (var stmt in block.Statements)
                    foreach (var r in CollectCalleeRefs(stmt))
                        yield return r;
                if (block.TrailingExpr is not null)
                    foreach (var r in CollectCalleeRefs(block.TrailingExpr))
                        yield return r;
                break;
            case ExprStatement expr:
                foreach (var r in CollectCalleeRefs(expr.Expression))
                    yield return r;
                break;
            case ReturnStatement ret:
                foreach (var r in CollectCalleeRefs(ret.Value))
                    yield return r;
                break;
            case LetStatement let:
                foreach (var r in CollectCalleeRefs(let.Value))
                    yield return r;
                break;
            case IfStatement ifs:
                foreach (var r in CollectCalleeRefs(ifs.Condition))
                    yield return r;
                foreach (var r in CollectCalleeRefs(ifs.ThenBlock))
                    yield return r;
                if (ifs.ElseBlock is not null)
                    foreach (var r in CollectCalleeRefs(ifs.ElseBlock))
                        yield return r;
                break;
            case CallExpr call:
                switch (call.Target)
                {
                    case IdentifierExpr id:
                        yield return (null, id.Name);
                        break;
                    case QualifiedIdentifierExpr qid when qid.Parts.Count >= 2:
                        // Treat all but the last segment as the qualifier
                        // path. For `A.B.F()` the qualifier is "A.B".
                        var qual = string.Join(".", qid.Parts.Take(qid.Parts.Count - 1));
                        yield return (qual, qid.Parts[^1]);
                        break;
                    case QualifiedIdentifierExpr qid:
                        // Defensive: a single-segment qualified path
                        // degrades to an unqualified call.
                        yield return (null, qid.Parts[0]);
                        break;
                    case MemberAccessExpr ma:
                        // UFCS: `obj.fn(args)` ≡ `fn(obj, args)`.
                        yield return (null, ma.MemberName);
                        foreach (var r in CollectCalleeRefs(ma.Object))
                            yield return r;
                        break;
                    default:
                        foreach (var r in CollectCalleeRefs(call.Target))
                            yield return r;
                        break;
                }
                foreach (var arg in call.Arguments)
                    foreach (var r in CollectCalleeRefs(arg))
                        yield return r;
                break;
            case MemberAccessExpr member:
                foreach (var r in CollectCalleeRefs(member.Object))
                    yield return r;
                break;
            case BinaryExpr bin:
                foreach (var r in CollectCalleeRefs(bin.Left))
                    yield return r;
                foreach (var r in CollectCalleeRefs(bin.Right))
                    yield return r;
                break;
            case UnaryExpr una:
                foreach (var r in CollectCalleeRefs(una.Operand))
                    yield return r;
                break;
            case IfExpr ife:
                foreach (var r in CollectCalleeRefs(ife.Condition))
                    yield return r;
                foreach (var r in CollectCalleeRefs(ife.ThenBranch))
                    yield return r;
                foreach (var r in CollectCalleeRefs(ife.ElseBranch))
                    yield return r;
                break;
            case IndexExpr idx:
                foreach (var r in CollectCalleeRefs(idx.Collection))
                    yield return r;
                foreach (var r in CollectCalleeRefs(idx.Index))
                    yield return r;
                break;
            case ListExpr list:
                foreach (var element in list.Elements)
                    foreach (var r in CollectCalleeRefs(element))
                        yield return r;
                break;
            case TableExpr table:
                foreach (var inp in table.InputVars)
                    foreach (var r in CollectCalleeRefs(inp))
                        yield return r;
                foreach (var row in table.Rows)
                {
                    foreach (var pat in row.Patterns)
                        foreach (var r in CollectCalleeRefs(pat))
                            yield return r;
                    foreach (var r in CollectCalleeRefs(row.Result))
                        yield return r;
                }
                break;
            case SomeExpr some:
                foreach (var r in CollectCalleeRefs(some.Value))
                    yield return r;
                break;
            case RoundedDivisionExpr rd:
                foreach (var r in CollectCalleeRefs(rd.Left))
                    yield return r;
                foreach (var r in CollectCalleeRefs(rd.Right))
                    yield return r;
                break;
            case WithExpr with:
                foreach (var r in CollectCalleeRefs(with.Base))
                    yield return r;
                foreach (var assignment in with.Assignments)
                    foreach (var r in CollectCalleeRefs(assignment))
                        yield return r;
                break;
            case FieldAssignment field:
                foreach (var r in CollectCalleeRefs(field.Value))
                    yield return r;
                break;
            case IndexedFieldAssignment indexed:
                foreach (var seg in indexed.Segments)
                    if (seg.Index is not null)
                        foreach (var r in CollectCalleeRefs(seg.Index))
                            yield return r;
                foreach (var r in CollectCalleeRefs(indexed.Value))
                    yield return r;
                break;
            case ConstructExpr ctor:
                foreach (var assignment in ctor.Assignments)
                    foreach (var r in CollectCalleeRefs(assignment.Value))
                        yield return r;
                break;
            case EmitStatement emit:
                foreach (var r in CollectCalleeRefs(emit.Event))
                    yield return r;
                break;
            case RejectStatement rej:
                foreach (var r in CollectCalleeRefs(rej.Error))
                    yield return r;
                break;
            case MatchExpr match:
                foreach (var r in CollectCalleeRefs(match.Subject))
                    yield return r;
                foreach (var arm in match.Arms)
                {
                    foreach (var r in CollectCalleeRefs(arm.Pattern))
                        yield return r;
                    foreach (var r in CollectCalleeRefs(arm.Body))
                        yield return r;
                    if (arm.Guard is not null)
                        foreach (var r in CollectCalleeRefs(arm.Guard))
                            yield return r;
                }
                break;
            case LambdaExpr lambda:
                foreach (var r in CollectCalleeRefs(lambda.Body))
                    yield return r;
                break;
        }
    }
}
