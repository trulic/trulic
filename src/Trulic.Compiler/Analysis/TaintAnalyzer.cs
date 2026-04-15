using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Tracks tag propagation through function calls and enforces blocking rules.
/// v0.4: taint analysis, tag flow, declassification, blocking.
/// </summary>
public static class TaintAnalyzer
{
    /// <summary>
    /// Analyze tag propagation for all functions in the module.
    /// Returns diagnostics for propagation violations and blocking errors.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable symbols)
    {
        // TODO: Use symbols for cross-module call resolution in taint tracking.
        _ = symbols;
        var diagnostics = new List<Diagnostic>();

        // Collect tag declarations from the module
        var tagDecls = new Dictionary<string, TagDecl>();
        foreach (var decl in module.Declarations.OfType<TagDecl>())
            tagDecls[decl.Name] = decl;

        // Collect field tags for both shapes and entities. The tag/field structure
        // is identical between the two, so we walk them through a single helper.
        var shapeFieldTags = new Dictionary<string, Dictionary<string, HashSet<string>>>();
        foreach (var shape in module.Declarations.OfType<ShapeDecl>())
            CollectFieldTags(shape.Name, shape.Fields, shapeFieldTags);
        foreach (var entity in module.Declarations.OfType<EntityDecl>())
            CollectFieldTags(entity.Name, entity.Fields, shapeFieldTags);

        // Analyze each function
        foreach (var func in module.Declarations.OfType<FunctionDecl>())
        {
            AnalyzeFunction(func, tagDecls, shapeFieldTags, symbols, diagnostics);
        }

        return diagnostics;
    }

    /// <summary>
    /// Collect tagged fields from a shape or entity into the shared field-tag map.
    /// Extracted to avoid duplicating the collection logic between ShapeDecl and EntityDecl.
    /// </summary>
    private static void CollectFieldTags(
        string declName,
        IReadOnlyList<FieldDecl> fields,
        Dictionary<string, Dictionary<string, HashSet<string>>> destination)
    {
        var fieldTags = new Dictionary<string, HashSet<string>>();
        foreach (var field in fields)
        {
            if (field.Tags.Count > 0)
                fieldTags[field.Name] = new HashSet<string>(field.Tags.Select(t => t.Name));
        }
        if (fieldTags.Count > 0)
            destination[declName] = fieldTags;
    }

    private static void AnalyzeFunction(
        FunctionDecl func,
        Dictionary<string, TagDecl> tagDecls,
        Dictionary<string, Dictionary<string, HashSet<string>>> shapeFieldTags,
        SymbolTable symbols,
        List<Diagnostic> diagnostics)
    {
        // TODO: Use symbols for cross-module call resolution in taint tracking.
        _ = symbols;
        // Collect propagating tags from parameters
        var inputTags = new HashSet<string>();
        foreach (var param in func.Params)
        {
            foreach (var tag in param.Tags)
            {
                if (tagDecls.TryGetValue(tag.Name, out var tagDecl) && tagDecl.Propagates)
                    inputTags.Add(tag.Name);
            }
        }

        // TODO: Use output tags for declassification checks once return-type tag
        // annotations are supported in the parser. Currently a no-op placeholder.
        _ = InferOutputTags(func, inputTags, tagDecls, shapeFieldTags);

        // Check blocking: if any input tag blocks a capability used by the function
        CheckBlockingViolations(func, inputTags, tagDecls, diagnostics);

        // Check tag propagation in construct expressions
        if (func.Body is not null)
        {
            CheckConstructPropagation(func.Body, inputTags, tagDecls, shapeFieldTags, func, diagnostics);
        }
    }

    private static HashSet<string> InferOutputTags(
        FunctionDecl func,
        HashSet<string> inputTags,
        Dictionary<string, TagDecl> tagDecls,
        Dictionary<string, Dictionary<string, HashSet<string>>> shapeFieldTags)
    {
        // Currently only inputTags are used; others are kept for future return-type analysis.
        _ = func;
        _ = tagDecls;
        _ = shapeFieldTags;

        // Output tags = propagating input tags, minus any explicitly declassified
        // Declassification happens when the return type has explicit tag annotations
        // that don't include the propagating tag
        var outputTags = new HashSet<string>(inputTags);

        // Check if return type has explicit annotations (would be on the function signature)
        // For now, we don't have return-type tag annotations in the AST
        // This will be expanded in later iterations

        return outputTags;
    }

    private static void CheckBlockingViolations(
        FunctionDecl func,
        HashSet<string> inputTags,
        Dictionary<string, TagDecl> tagDecls,
        List<Diagnostic> diagnostics)
    {
        foreach (var tagName in inputTags)
        {
            if (!tagDecls.TryGetValue(tagName, out var tagDecl))
                continue;

            // Check if any blocked capability is used by this function
            foreach (var blockedCap in tagDecl.Blocks)
            {
                if (func.Capabilities.Contains(blockedCap))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TagBlockingViolation,
                        $"Tag '@{tagName}' blocks capability '{blockedCap}' but function '{func.Name}' uses it",
                        DiagnosticSeverity.Error,
                        func.Location));
                }
            }
        }
    }

    private static void CheckConstructPropagation(
        AstNode node,
        HashSet<string> taintedTags,
        Dictionary<string, TagDecl> tagDecls,
        Dictionary<string, Dictionary<string, HashSet<string>>> shapeFieldTags,
        FunctionDecl func,
        List<Diagnostic> diagnostics)
    {
        // Walk the AST looking for construct expressions that assign tainted values
        // to non-tainted fields (propagation violation)
        switch (node)
        {
            case Block block:
                foreach (var stmt in block.Statements)
                    CheckConstructPropagation(stmt, taintedTags, tagDecls, shapeFieldTags, func, diagnostics);
                if (block.TrailingExpr is not null)
                    CheckConstructPropagation(block.TrailingExpr, taintedTags, tagDecls, shapeFieldTags, func, diagnostics);
                break;

            case ReturnStatement ret:
                CheckConstructPropagation(ret.Value, taintedTags, tagDecls, shapeFieldTags, func, diagnostics);
                break;

            case LetStatement let:
                CheckConstructPropagation(let.Value, taintedTags, tagDecls, shapeFieldTags, func, diagnostics);
                break;

            case IfStatement ifs:
                CheckConstructPropagation(ifs.ThenBlock, taintedTags, tagDecls, shapeFieldTags, func, diagnostics);
                if (ifs.ElseBlock is not null)
                    CheckConstructPropagation(ifs.ElseBlock, taintedTags, tagDecls, shapeFieldTags, func, diagnostics);
                break;

            case ConstructExpr construct:
                // Check if we're constructing a type and assigning tainted values to non-tainted fields
                CheckConstructAssignments(construct, taintedTags, tagDecls, shapeFieldTags, func, diagnostics);
                break;

            // TODO: RejectStatement, EmitStatement, and ExprStatement are intentionally
            // not handled yet. These push data out of the function boundary and should
            // be checked for taint propagation in a future iteration.
        }
    }

    private static void CheckConstructAssignments(
        ConstructExpr construct,
        HashSet<string> paramTaintedTags,
        Dictionary<string, TagDecl> tagDecls,
        Dictionary<string, Dictionary<string, HashSet<string>>> shapeFieldTags,
        FunctionDecl func,
        List<Diagnostic> diagnostics)
    {
        var targetTypeName = construct.Type.Name;

        // Check if the target shape has field-level tag annotations
        shapeFieldTags.TryGetValue(targetTypeName, out var targetFieldTags);

        foreach (var assignment in construct.Assignments)
        {
            var fieldName = assignment.Path.Count > 0 ? assignment.Path[0] : null;
            if (fieldName is null) continue;

            // Infer tags on the value being assigned
            var valueTags = InferExpressionTags(
                assignment.Value, paramTaintedTags, tagDecls, shapeFieldTags, func);
            if (valueTags.Count == 0) continue;

            // If the target field doesn't have the same propagating tags, this is a violation
            var targetTags = targetFieldTags is not null &&
                             targetFieldTags.TryGetValue(fieldName, out var existing)
                ? existing : new HashSet<string>();

            foreach (var tag in valueTags)
            {
                if (tagDecls.TryGetValue(tag, out var td) && td.Propagates &&
                    !targetTags.Contains(tag))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TagPropagationViolation,
                        $"Propagating tag '@{tag}' on data flows into field '{fieldName}' " +
                            $"of '{targetTypeName}' which is not tagged with '@{tag}'",
                        DiagnosticSeverity.Warning,
                        assignment.Location));
                }
            }
        }
    }

    /// <summary>
    /// Infer which propagating tags an expression carries.
    /// </summary>
    private static HashSet<string> InferExpressionTags(
        AstNode expr,
        HashSet<string> paramTaintedTags,
        Dictionary<string, TagDecl> tagDecls,
        Dictionary<string, Dictionary<string, HashSet<string>>> shapeFieldTags,
        FunctionDecl func)
    {
        var tags = new HashSet<string>();

        switch (expr)
        {
            case IdentifierExpr id:
                // Check if this refers to a parameter with tags
                var param = func.Params.FirstOrDefault(p => p.Name == id.Name);
                if (param is not null)
                {
                    foreach (var tag in param.Tags)
                        if (tagDecls.TryGetValue(tag.Name, out var td) && td.Propagates)
                            tags.Add(tag.Name);
                }
                break;

            case MemberAccessExpr member:
                // Check if we're accessing a tagged field of a shape-typed variable
                // e.g., user.Email where Email is @PII
                if (member.Object is IdentifierExpr targetId)
                {
                    var targetParam = func.Params.FirstOrDefault(p => p.Name == targetId.Name);
                    if (targetParam is not null)
                    {
                        var typeName = targetParam.Type.Name;
                        if (shapeFieldTags.TryGetValue(typeName, out var fieldTags) &&
                            fieldTags.TryGetValue(member.MemberName, out var fieldTagSet))
                        {
                            foreach (var tag in fieldTagSet)
                                if (tagDecls.TryGetValue(tag, out var td) && td.Propagates)
                                    tags.Add(tag);
                        }
                    }
                }
                // Also inherit parameter-level taint
                tags.UnionWith(InferExpressionTags(member.Object, paramTaintedTags, tagDecls, shapeFieldTags, func));
                break;

            case CallExpr call:
                // Calls propagate taint from their arguments
                foreach (var arg in call.Arguments)
                    tags.UnionWith(InferExpressionTags(arg, paramTaintedTags, tagDecls, shapeFieldTags, func));
                break;

            default:
                break;
        }

        return tags;
    }
}
