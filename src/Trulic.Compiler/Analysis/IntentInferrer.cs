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
    /// Returns a map of function name → inferred emit type name for all
    /// functions in the module that directly or transitively emit events.
    /// </summary>
    public static IReadOnlyDictionary<string, string> InferEmits(
        ModuleDecl module, IReadOnlyList<ModuleDecl>? allModules = null)
    {
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();
        var functionsByName = new Dictionary<string, FunctionDecl>();
        foreach (var f in functions)
            if (!functionsByName.ContainsKey(f.Name))
                functionsByName[f.Name] = f;

        // Include imported module functions for transitive resolution
        if (allModules is not null)
        {
            foreach (var m in allModules)
            {
                foreach (var f in m.Declarations.OfType<FunctionDecl>())
                    if (!functionsByName.ContainsKey(f.Name))
                        functionsByName[f.Name] = f;
            }
        }

        // Phase 1: Direct inference — find emit statements in each function body
        var directEmits = new Dictionary<string, string>();
        foreach (var func in functions)
        {
            if (func.Body is null) continue;
            var emitType = FindDirectEmitType(func.Body);
            if (emitType is not null)
                directEmits[func.Name] = emitType;
        }

        // Phase 2: Transitive inference — propagate through call graph
        var result = new Dictionary<string, string>(directEmits);
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var func in functions)
            {
                if (func.Body is null || result.ContainsKey(func.Name)) continue;

                foreach (var calleeName in FindCallTargets(func.Body))
                {
                    if (result.TryGetValue(calleeName, out var emitType))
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
    /// Walks an AST node tree to find EmitStatement nodes and extracts the
    /// union type name from the emitted expression.
    /// </summary>
    private static string? FindDirectEmitType(AstNode node)
    {
        switch (node)
        {
            case EmitStatement emit:
                return ExtractEmitTypeName(emit.Event);

            case Block block:
                foreach (var stmt in block.Statements)
                {
                    var result = FindDirectEmitType(stmt);
                    if (result is not null) return result;
                }
                if (block.TrailingExpr is not null)
                    return FindDirectEmitType(block.TrailingExpr);
                break;

            case IfStatement ifs:
                var thenResult = FindDirectEmitType(ifs.ThenBlock);
                if (thenResult is not null) return thenResult;
                if (ifs.ElseBlock is not null)
                    return FindDirectEmitType(ifs.ElseBlock);
                break;

            case MatchExpr match:
                foreach (var arm in match.Arms)
                {
                    var armResult = FindDirectEmitType(arm.Body);
                    if (armResult is not null) return armResult;
                }
                break;

        }

        return null;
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
            case CallExpr call:
                if (call.Target is IdentifierExpr id)
                    yield return id.Name;
                break;
            case IfStatement ifs:
                foreach (var target in FindCallTargets(ifs.ThenBlock))
                    yield return target;
                if (ifs.ElseBlock is not null)
                    foreach (var target in FindCallTargets(ifs.ElseBlock))
                        yield return target;
                break;
            case MatchExpr match:
                foreach (var arm in match.Arms)
                    foreach (var target in FindCallTargets(arm.Body))
                        yield return target;
                break;
            case ExprStatement expr:
                foreach (var target in FindCallTargets(expr.Expression))
                    yield return target;
                break;
            case LetStatement let:
                foreach (var target in FindCallTargets(let.Value))
                    yield return target;
                break;
            case ReturnStatement ret:
                foreach (var target in FindCallTargets(ret.Value))
                    yield return target;
                break;
            case EmitStatement emit:
                foreach (var target in FindCallTargets(emit.Event))
                    yield return target;
                break;
        }
    }
}
