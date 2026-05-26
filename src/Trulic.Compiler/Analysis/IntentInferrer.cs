using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Infers intent types (emit) from function bodies and transitive calls.
/// Walks each function's AST for EmitStatement nodes, extracts the union
/// type name, and propagates through the call graph.
/// </summary>
public static class IntentInferrer
{
    /// <summary>
    /// Returns the set of <em>fully-qualified</em> union names
    /// (<c>"ModuleName.UnionName"</c>) that appear as the target of any
    /// <c>emit</c> statement anywhere in <paramref name="modules"/>.
    /// Used by codegen to decide which generated unions implement
    /// <c>IDomainEvent</c>.
    /// <para>
    /// Qualifying with the declaring module prevents cross-module false
    /// positives when two modules declare a union with the same short name
    /// and only one of them appears in an <c>emit</c> statement.
    /// </para>
    /// </summary>
    public static HashSet<string> InferEventUnionNames(IReadOnlyList<ModuleDecl> modules)
    {
        // Build a lookup of which modules declare a union with a given short
        // name, so we can resolve `emit T.Variant` to its owning module.
        var unionOwners = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var m in modules)
        {
            foreach (var u in m.Declarations.OfType<UnionDecl>())
            {
                if (!unionOwners.TryGetValue(u.Name, out var owners))
                {
                    owners = [];
                    unionOwners[u.Name] = owners;
                }
                owners.Add(m.Name);
            }
        }

        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in modules)
        {
            var importedModules = new HashSet<string>(
                m.Imports.Select(i => i.ModulePath),
                StringComparer.Ordinal);

            foreach (var f in m.Declarations.OfType<FunctionDecl>())
            {
                if (f.Body is null) continue;

                foreach (var shortName in FindAllDirectEmitTypes(f.Body))
                {
                    var qualified = ResolveOwningModule(shortName, m.Name, importedModules, unionOwners);
                    result.Add(qualified);
                }
            }
        }
        return result;
    }

    /// <summary>
    /// Resolve an unqualified union name to <c>"OwningModule.UnionName"</c>
    /// by checking the emitting module first, then its imports, and finally
    /// falling back to assuming local ownership. The fallback preserves the
    /// previous short-name semantics for sources where the union isn't
    /// declared anywhere visible (the caller's lookup will simply miss).
    /// </summary>
    private static string ResolveOwningModule(
        string shortName,
        string emittingModule,
        HashSet<string> importedModules,
        Dictionary<string, List<string>> unionOwners)
    {
        if (!unionOwners.TryGetValue(shortName, out var owners) || owners.Count == 0)
            return emittingModule + "." + shortName;

        // Same-module wins (the common case).
        if (owners.Contains(emittingModule))
            return emittingModule + "." + shortName;

        // Otherwise the first imported owner.
        foreach (var owner in owners)
            if (importedModules.Contains(owner))
                return owner + "." + shortName;

        // Unresolvable across imports — fall back to local qualification.
        return emittingModule + "." + shortName;
    }

    /// <summary>
    /// Returns a map of function name → inferred emit type name for all
    /// functions in the module that directly or transitively emit events.
    /// </summary>
    public static IReadOnlyDictionary<string, string> InferEmits(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? allModules = null)
    {
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();

        // Build a lookup of all known functions (current module + imported modules)
        // so transitive inference can resolve calls to imported emitting functions
        var allFunctions = new List<FunctionDecl>(functions);
        if (allModules is not null)
        {
            foreach (var m in allModules)
                foreach (var f in m.Declarations.OfType<FunctionDecl>())
                    allFunctions.Add(f);
        }

        // Collect known union type names for validation
        var unionNames = new HashSet<string>();
        unionNames.UnionWith(module.Declarations.OfType<UnionDecl>().Select(u => u.Name));
        if (allModules is not null)
            foreach (var m in allModules)
                unionNames.UnionWith(m.Declarations.OfType<UnionDecl>().Select(u => u.Name));

        // Phase 1: Direct inference — find all emit statements in each function body
        var directEmits = new Dictionary<string, string>();
        foreach (var func in allFunctions)
        {
            if (func.Body is null) continue;
            var emitTypes = FindAllDirectEmitTypes(func.Body);
            if (emitTypes.Count == 0) continue;

            // Use the first valid union type; multiple distinct types would be
            // a semantic error caught elsewhere
            var validType = emitTypes.FirstOrDefault(t => unionNames.Contains(t))
                            ?? emitTypes.First();
            directEmits[func.Name] = validType;
        }

        // Phase 2: Transitive inference — propagate through call graph
        // Only produce results for functions in the current module
        var result = new Dictionary<string, string>();
        foreach (var kvp in directEmits)
            if (functions.Any(f => f.Name == kvp.Key))
                result[kvp.Key] = kvp.Value;

        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var func in functions)
            {
                if (func.Body is null || result.ContainsKey(func.Name)) continue;

                foreach (var calleeName in FindCallTargets(func.Body))
                {
                    if (directEmits.TryGetValue(calleeName, out var emitType)
                        || result.TryGetValue(calleeName, out emitType))
                    {
                        result[func.Name] = emitType;
                        changed = true;
                        break;
                    }
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Walks an AST node tree to find all EmitStatement nodes and collects
    /// the distinct union type names from the emitted expressions.
    /// </summary>
    private static HashSet<string> FindAllDirectEmitTypes(AstNode node)
    {
        var types = new HashSet<string>();
        CollectEmitTypes(node, types);
        return types;
    }

    private static void CollectEmitTypes(AstNode node, HashSet<string> types)
    {
        switch (node)
        {
            case EmitStatement emit:
                var typeName = ExtractEmitTypeName(emit.Event);
                if (typeName is not null)
                    types.Add(typeName);
                break;

            case Block block:
                foreach (var stmt in block.Statements)
                    CollectEmitTypes(stmt, types);
                if (block.TrailingExpr is not null)
                    CollectEmitTypes(block.TrailingExpr, types);
                break;

            case IfStatement ifs:
                CollectEmitTypes(ifs.ThenBlock, types);
                if (ifs.ElseBlock is not null)
                    CollectEmitTypes(ifs.ElseBlock, types);
                break;

            case MatchExpr match:
                foreach (var arm in match.Arms)
                    CollectEmitTypes(arm.Body, types);
                break;
        }
    }

    /// <summary>
    /// Extracts the union type name from an emit expression.
    /// e.g. OrderEvent.OrderSubmitted(...) → "OrderEvent"
    /// e.g. OrderEvent.OrderSubmitted { ... } → "OrderEvent"
    /// </summary>
    private static string? ExtractEmitTypeName(AstNode eventExpr)
    {
        switch (eventExpr)
        {
            // emit OrderEvent.OrderSubmitted(...) — CallExpr with QualifiedIdentifierExpr target
            case CallExpr { Target: QualifiedIdentifierExpr qid } when qid.Parts.Count >= 2:
                return qid.Parts[0];

            // emit OrderEvent.OrderSubmitted { ... } — ConstructExpr with dotted type name
            case ConstructExpr ctor when ctor.Type.Name.Contains('.'):
                return ctor.Type.Name.Split('.')[0];

            // emit OrderEvent.OrderSubmitted — bare QualifiedIdentifierExpr (no args)
            case QualifiedIdentifierExpr qid when qid.Parts.Count >= 2:
                return qid.Parts[0];

            default:
                return null;
        }
    }

    /// <summary>
    /// Comprehensive call target finder — traverses the full AST to find all
    /// function call sites, including nested calls in arguments, binary
    /// expressions, with-expressions, constructors, match arms, etc.
    /// </summary>
    private static IEnumerable<string> FindCallTargets(AstNode node)
    {
        switch (node)
        {
            case Block block:
                foreach (var stmt in block.Statements)
                    foreach (var target in FindCallTargets(stmt))
                        yield return target;
                if (block.TrailingExpr is not null)
                    foreach (var target in FindCallTargets(block.TrailingExpr))
                        yield return target;
                break;
            case ExprStatement expr:
                foreach (var target in FindCallTargets(expr.Expression))
                    yield return target;
                break;
            case ReturnStatement ret:
                foreach (var target in FindCallTargets(ret.Value))
                    yield return target;
                break;
            case LetStatement let:
                foreach (var target in FindCallTargets(let.Value))
                    yield return target;
                break;
            case IfStatement ifs:
                foreach (var target in FindCallTargets(ifs.Condition))
                    yield return target;
                foreach (var target in FindCallTargets(ifs.ThenBlock))
                    yield return target;
                if (ifs.ElseBlock is not null)
                    foreach (var target in FindCallTargets(ifs.ElseBlock))
                        yield return target;
                break;
            case CallExpr call:
                if (call.Target is IdentifierExpr id)
                    yield return id.Name;
                foreach (var arg in call.Arguments)
                    foreach (var target in FindCallTargets(arg))
                        yield return target;
                break;
            case BinaryExpr bin:
                foreach (var target in FindCallTargets(bin.Left))
                    yield return target;
                foreach (var target in FindCallTargets(bin.Right))
                    yield return target;
                break;
            case WithExpr with:
                foreach (var target in FindCallTargets(with.Base))
                    yield return target;
                foreach (var assignment in with.Assignments)
                    foreach (var target in FindCallTargets(assignment))
                        yield return target;
                break;
            case FieldAssignment field:
                foreach (var target in FindCallTargets(field.Value))
                    yield return target;
                break;
            case IndexedFieldAssignment indexed:
                foreach (var seg in indexed.Segments)
                    if (seg.Index is not null)
                        foreach (var target in FindCallTargets(seg.Index))
                            yield return target;
                foreach (var target in FindCallTargets(indexed.Value))
                    yield return target;
                break;
            case ConstructExpr ctor:
                foreach (var assignment in ctor.Assignments)
                    foreach (var target in FindCallTargets(assignment.Value))
                        yield return target;
                break;
            case EmitStatement emit:
                foreach (var target in FindCallTargets(emit.Event))
                    yield return target;
                break;
            case RejectStatement rej:
                foreach (var target in FindCallTargets(rej.Error))
                    yield return target;
                break;
            case MatchExpr match:
                foreach (var target in FindCallTargets(match.Subject))
                    yield return target;
                foreach (var arm in match.Arms)
                {
                    foreach (var target in FindCallTargets(arm.Body))
                        yield return target;
                    if (arm.Guard is not null)
                        foreach (var target in FindCallTargets(arm.Guard))
                            yield return target;
                }
                break;
            case LambdaExpr lambda:
                foreach (var target in FindCallTargets(lambda.Body))
                    yield return target;
                break;
        }
    }
}
