using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Validates type references, trait conformance, function signatures,
/// capabilities, example fields, and with-expression field names.
/// </summary>
public sealed class TypeChecker
{
    private static readonly HashSet<string> ValidCapabilities = new()
    {
        "Moment", "CauseId", "Seed"
    };

    private readonly SymbolTable _symbols;
    private readonly List<Diagnostic> _diagnostics = new();
    private readonly HashSet<string> _typeParamsInScope = new();

    public TypeChecker(SymbolTable symbols)
    {
        _symbols = symbols;
    }

    public IReadOnlyList<Diagnostic> Check(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case ShapeDecl s:
                    CheckShape(s);
                    break;
                case EntityDecl en:
                    CheckEntity(en);
                    break;
                case UnionDecl u:
                    CheckUnion(u);
                    break;
                case ErrorDecl e:
                    CheckError(e);
                    break;
                case TypeAliasDecl a:
                    CheckTypeRef(a.BaseType);
                    if (a.RejectsType is not null)
                        CheckTypeRef(a.RejectsType, includeErrorTypes: true);
                    break;
                case FunctionDecl f:
                    CheckFunction(f);
                    break;
                case ProjectionDecl p:
                    CheckTypeRef(p.EventUnion);
                    break;
            }
        }

        // Rejection call-graph analysis: check rejection type compatibility across calls
        CheckRejectionCallGraph(module);

        return _diagnostics;
    }

    // -----------------------------------------------------------------------
    // Type reference resolution
    // -----------------------------------------------------------------------

    private void CheckTypeRef(TypeRef typeRef, bool includeErrorTypes = false)
    {
        var resolved = _symbols.ResolveType(typeRef.Name, includeErrorTypes);
        if (resolved is null && !_typeParamsInScope.Contains(typeRef.Name))
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UndefinedType,
                $"Type '{typeRef.Name}' is not defined",
                DiagnosticSeverity.Error,
                typeRef.Location));
        }

        // Check generic arity for user-declared types with type parameters
        if (resolved is not null)
        {
            var expectedArity = resolved.Declaration switch
            {
                ShapeDecl s => s.TypeParams.Count,
                EntityDecl en => en.TypeParams.Count,
                UnionDecl u => u.TypeParams.Count,
                _ => 0
            };

            if (expectedArity > 0 && typeRef.TypeArgs.Count != expectedArity)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.GenericArityMismatch,
                    $"Type '{typeRef.Name}' expects {expectedArity} type argument(s) but got {typeRef.TypeArgs.Count}",
                    DiagnosticSeverity.Error,
                    typeRef.Location));
            }
        }

        foreach (var arg in typeRef.TypeArgs)
            CheckTypeRef(arg);
    }

    // -----------------------------------------------------------------------
    // Shape
    // -----------------------------------------------------------------------

    private void CheckShape(ShapeDecl shape)
    {
        // Register generic type params for this scope
        foreach (var tp in shape.TypeParams)
            _typeParamsInScope.Add(tp);

        // Check field types
        foreach (var field in shape.Fields)
            CheckTypeRef(field.Type);

        // Trait conformance
        foreach (var traitRef in shape.TraitImpls)
        {
            CheckTypeRef(traitRef);
            var resolved = _symbols.ResolveType(traitRef.Name);
            if (resolved?.Declaration is TraitDecl trait)
                CheckTraitConformance(shape, trait);
        }

        // Examples: field names must match shape fields
        var fieldNames = new HashSet<string>(shape.Fields.Select(f => f.Name));
        foreach (var example in shape.Examples)
        {
            foreach (var assignment in example.Assignments)
            {
                var rootField = assignment.Path[0];
                if (!fieldNames.Contains(rootField))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidFieldAccess,
                        $"Example '{example.Name}' assigns unknown field '{rootField}' on shape '{shape.Name}'",
                        DiagnosticSeverity.Error,
                        assignment.Location));
                }
            }
        }

        // Clean up type params
        foreach (var tp in shape.TypeParams)
            _typeParamsInScope.Remove(tp);
    }

    // -----------------------------------------------------------------------
    // Entity
    // -----------------------------------------------------------------------

    private void CheckEntity(EntityDecl entity)
    {
        foreach (var tp in entity.TypeParams)
            _typeParamsInScope.Add(tp);

        foreach (var field in entity.Fields)
            CheckTypeRef(field.Type);

        foreach (var traitRef in entity.TraitImpls)
        {
            CheckTypeRef(traitRef);
            var resolved = _symbols.ResolveType(traitRef.Name);
            if (resolved?.Declaration is TraitDecl trait)
                CheckEntityTraitConformance(entity, trait);
        }

        var fieldNames = new HashSet<string>(entity.Fields.Select(f => f.Name));
        foreach (var example in entity.Examples)
        {
            foreach (var assignment in example.Assignments)
            {
                var rootField = assignment.Path[0];
                if (!fieldNames.Contains(rootField))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidFieldAccess,
                        $"Example '{example.Name}' assigns unknown field '{rootField}' on entity '{entity.Name}'",
                        DiagnosticSeverity.Error,
                        assignment.Location));
                }
            }
        }

        foreach (var tp in entity.TypeParams)
            _typeParamsInScope.Remove(tp);
    }

    private void CheckTraitConformance(ShapeDecl shape, TraitDecl trait)
    {
        var shapeFields = shape.Fields.ToDictionary(f => f.Name, f => f.Type);

        // Check for implement block that maps trait fields to shape fields
        var implementBlock = shape.ImplementBlocks.FirstOrDefault(b => b.TraitName == trait.Name);
        var aliasMap = new Dictionary<string, IReadOnlyList<string>>();
        if (implementBlock is not null)
        {
            foreach (var mapping in implementBlock.Mappings)
            {
                if (aliasMap.ContainsKey(mapping.TraitField))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidTraitFieldAlias,
                        $"Implement block for trait '{trait.Name}' on shape '{shape.Name}' contains duplicate mapping for trait field '{mapping.TraitField}'",
                        DiagnosticSeverity.Error,
                        mapping.Location));
                }
                else
                {
                    aliasMap[mapping.TraitField] = mapping.SourcePath;
                }
            }
        }

        foreach (var required in trait.Fields)
        {
            // Direct field match
            if (shapeFields.TryGetValue(required.Name, out var actual))
            {
                if (actual.Name != required.Type.Name)
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TraitNotSatisfied,
                        $"Shape '{shape.Name}' field '{required.Name}' has type '{actual.Name}' but trait '{trait.Name}' requires '{required.Type.Name}'",
                        DiagnosticSeverity.Error,
                        shape.Location));
                }
            }
            // Alias mapping via implement block
            else if (aliasMap.TryGetValue(required.Name, out var sourcePath))
            {
                // Verify the source path root exists on the shape
                if (!shapeFields.ContainsKey(sourcePath[0]))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidTraitFieldAlias,
                        $"Implement block for '{trait.Name}' maps '{required.Name}' to '{string.Join(".", sourcePath)}', but field '{sourcePath[0]}' does not exist on shape '{shape.Name}'",
                        DiagnosticSeverity.Error,
                        implementBlock!.Mappings.First(m => m.TraitField == required.Name).Location));
                }
            }
            // Missing entirely
            else
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TraitNotSatisfied,
                    $"Shape '{shape.Name}' is missing trait field '{required.Name}' required by '{trait.Name}'",
                    DiagnosticSeverity.Error,
                    shape.Location));
            }
        }
    }

    private void CheckEntityTraitConformance(EntityDecl entity, TraitDecl trait)
    {
        var entityFields = entity.Fields.ToDictionary(f => f.Name, f => f.Type);

        var implementBlock = entity.ImplementBlocks.FirstOrDefault(b => b.TraitName == trait.Name);
        var aliasMap = new Dictionary<string, IReadOnlyList<string>>();
        if (implementBlock is not null)
        {
            foreach (var mapping in implementBlock.Mappings)
            {
                if (aliasMap.ContainsKey(mapping.TraitField))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidTraitFieldAlias,
                        $"Implement block for trait '{trait.Name}' on entity '{entity.Name}' contains duplicate mapping for trait field '{mapping.TraitField}'",
                        DiagnosticSeverity.Error,
                        mapping.Location));
                }
                else
                {
                    aliasMap[mapping.TraitField] = mapping.SourcePath;
                }
            }
        }

        foreach (var required in trait.Fields)
        {
            if (entityFields.TryGetValue(required.Name, out var actual))
            {
                if (actual.Name != required.Type.Name)
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TraitNotSatisfied,
                        $"Entity '{entity.Name}' field '{required.Name}' has type '{actual.Name}' but trait '{trait.Name}' requires '{required.Type.Name}'",
                        DiagnosticSeverity.Error,
                        entity.Location));
                }
            }
            else if (aliasMap.TryGetValue(required.Name, out var sourcePath))
            {
                if (!entityFields.ContainsKey(sourcePath[0]))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidTraitFieldAlias,
                        $"Implement block for '{trait.Name}' maps '{required.Name}' to '{string.Join(".", sourcePath)}', but field '{sourcePath[0]}' does not exist on entity '{entity.Name}'",
                        DiagnosticSeverity.Error,
                        implementBlock!.Mappings.First(m => m.TraitField == required.Name).Location));
                }
            }
            else
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TraitNotSatisfied,
                    $"Entity '{entity.Name}' is missing trait field '{required.Name}' required by '{trait.Name}'",
                    DiagnosticSeverity.Error,
                    entity.Location));
            }
        }
    }

    // -----------------------------------------------------------------------
    // Union / Error
    // -----------------------------------------------------------------------

    private void CheckUnion(UnionDecl union)
    {
        foreach (var tp in union.TypeParams)
            _typeParamsInScope.Add(tp);

        foreach (var variant in union.Variants)
            foreach (var field in variant.Fields)
                CheckTypeRef(field.Type);

        foreach (var tp in union.TypeParams)
            _typeParamsInScope.Remove(tp);
    }

    private void CheckError(ErrorDecl error)
    {
        foreach (var variant in error.Variants)
            foreach (var field in variant.Fields)
                CheckTypeRef(field.Type);
    }

    // -----------------------------------------------------------------------
    // Function
    // -----------------------------------------------------------------------

    private void CheckFunction(FunctionDecl func)
    {
        // Param types
        foreach (var param in func.Params)
            CheckTypeRef(param.Type);

        // Return type
        CheckTypeRef(func.ReturnType);

        // Rejects must reference an error decl (or built-in error like DivisionError)
        if (func.Rejects is not null)
        {
            CheckTypeRef(func.Rejects, includeErrorTypes: true);
            var resolved = _symbols.ResolveType(func.Rejects.Name, includeErrorTypes: true);
            if (resolved is not null
                && resolved.Declaration is not ErrorDecl
                && resolved.Declaration is not BuiltInMarker)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TypeMismatch,
                    $"Function '{func.Name}' rejects type '{func.Rejects.Name}' which is not an error declaration",
                    DiagnosticSeverity.Error,
                    func.Rejects.Location));
            }
        }

        // Capabilities
        foreach (var cap in func.Capabilities)
        {
            if (!ValidCapabilities.Contains(cap))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.InvalidCapability,
                    $"Unknown capability '{cap}' in function '{func.Name}'",
                    DiagnosticSeverity.Error,
                    func.Location));
            }
        }

        // Check with-expressions in body (skip for bodiless stdlib functions)
        if (func.Body is not null)
            CheckWithExpressionsInBlock(func.Body);
    }

    // -----------------------------------------------------------------------
    // With-expression field validation
    // -----------------------------------------------------------------------

    private void CheckWithExpressionsInBlock(Block block)
    {
        foreach (var stmt in block.Statements)
            CheckWithExpressionsInNode(stmt);

        if (block.TrailingExpr is not null)
            CheckWithExpressionsInNode(block.TrailingExpr);
    }

    private void CheckWithExpressionsInNode(AstNode node)
    {
        switch (node)
        {
            case WithExpr withExpr:
                CheckWithExpr(withExpr);
                break;
            case LetStatement let:
                CheckWithExpressionsInNode(let.Value);
                break;
            case ReturnStatement ret:
                CheckWithExpressionsInNode(ret.Value);
                break;
            case IfStatement ifStmt:
                CheckWithExpressionsInNode(ifStmt.Condition);
                CheckWithExpressionsInBlock(ifStmt.ThenBlock);
                if (ifStmt.ElseBlock is not null)
                    CheckWithExpressionsInBlock(ifStmt.ElseBlock);
                break;
            case IfExpr ifExpr:
                CheckWithExpressionsInNode(ifExpr.Condition);
                CheckWithExpressionsInNode(ifExpr.ThenBranch);
                CheckWithExpressionsInNode(ifExpr.ElseBranch);
                break;
            case MatchExpr matchExpr:
                CheckWithExpressionsInNode(matchExpr.Subject);
                foreach (var arm in matchExpr.Arms)
                    CheckWithExpressionsInNode(arm.Body);
                break;
            case CallExpr call:
                foreach (var arg in call.Arguments)
                    CheckWithExpressionsInNode(arg);
                break;
            case LambdaExpr lambda:
                CheckWithExpressionsInNode(lambda.Body);
                break;
        }
    }

    private void CheckWithExpr(WithExpr withExpr)
    {
        // Determine the shape from the base expression
        if (withExpr.Base is IdentifierExpr || withExpr.Base is QualifiedIdentifierExpr)
        {
            // v0.1: we cannot resolve variable types, so skip field validation
            // on identifier-based with-expressions.
        }

        if (withExpr.Base is ConstructExpr construct)
        {
            var fieldAssignments = withExpr.Assignments.OfType<FieldAssignment>().ToList();
            ValidateFieldAssignmentsAgainstShape(construct.Type.Name, fieldAssignments, withExpr.Location);

            // Also validate root fields of indexed assignments
            var resolved = _symbols.ResolveType(construct.Type.Name);
            var declFields = resolved?.Declaration switch
            {
                ShapeDecl s => s.Fields,
                EntityDecl e => e.Fields,
                _ => null
            };
            if (declFields is not null)
            {
                var fieldNames = new HashSet<string>(declFields.Select(f => f.Name));
                foreach (var indexed in withExpr.Assignments.OfType<IndexedFieldAssignment>())
                {
                    var rootField = indexed.Segments[0].FieldName;
                    if (!fieldNames.Contains(rootField))
                    {
                        _diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.InvalidFieldAccess,
                            $"Field '{rootField}' does not exist on '{construct.Type.Name}'",
                            DiagnosticSeverity.Error,
                            indexed.Location));
                    }
                }
            }
        }
    }

    private void ValidateFieldAssignmentsAgainstShape(string typeName, IReadOnlyList<FieldAssignment> assignments, SourceLocation location)
    {
        var resolved = _symbols.ResolveType(typeName);
        var declFields = resolved?.Declaration switch
        {
            ShapeDecl s => s.Fields,
            EntityDecl e => e.Fields,
            _ => null
        };
        if (declFields is not null)
        {
            var fieldNames = new HashSet<string>(declFields.Select(f => f.Name));
            foreach (var assignment in assignments)
            {
                var rootField = assignment.Path[0];
                if (!fieldNames.Contains(rootField))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidFieldAccess,
                        $"Field '{rootField}' does not exist on '{typeName}'",
                        DiagnosticSeverity.Error,
                        assignment.Location));
                }
            }
        }
    }

    // -----------------------------------------------------------------------
    // Rejection call-graph analysis
    // -----------------------------------------------------------------------

    private void CheckRejectionCallGraph(ModuleDecl module)
    {
        var functions = module.Declarations.OfType<FunctionDecl>().ToList();
        var functionsByName = new Dictionary<string, FunctionDecl>();
        foreach (var f in functions)
            if (!functionsByName.ContainsKey(f.Name))
                functionsByName[f.Name] = f;

        foreach (var func in functions)
        {
            if (func.Body is null) continue;

            // Collect calls that appear as direct match subjects — these are explicitly handled
            var handledCalls = new HashSet<string>(FindMatchSubjectCallTargets(func.Body));

            foreach (var calleeName in FindCallTargets(func.Body))
            {
                // Skip calls that are explicitly handled via match
                if (handledCalls.Contains(calleeName))
                    continue;

                FunctionDecl? callee = null;
                if (functionsByName.TryGetValue(calleeName, out var local))
                    callee = local;
                else if (_symbols.ResolveFunction(calleeName)?.Declaration is FunctionDecl resolved)
                    callee = resolved;

                if (callee?.Rejects is null)
                    continue;

                if (func.Rejects is null)
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.UnhandledRejection,
                        $"Function '{func.Name}' calls '{calleeName}' which rejects '{callee.Rejects.Name}', but '{func.Name}' does not declare a rejects clause",
                        DiagnosticSeverity.Error,
                        func.Location));
                }
                else if (func.Rejects.Name != callee.Rejects.Name)
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.IncompatibleRejection,
                        $"Function '{func.Name}' rejects '{func.Rejects.Name}' but calls '{calleeName}' which rejects '{callee.Rejects.Name}'; use match to handle the rejection",
                        DiagnosticSeverity.Error,
                        func.Location));
                }
            }
        }
    }

    /// <summary>
    /// Finds call target names that appear as direct subjects of match expressions.
    /// These calls are explicitly handled by the user and should not trigger rejection diagnostics.
    /// </summary>
    private static IEnumerable<string> FindMatchSubjectCallTargets(AstNode node)
    {
        switch (node)
        {
            case Block block:
                foreach (var stmt in block.Statements)
                    foreach (var target in FindMatchSubjectCallTargets(stmt))
                        yield return target;
                if (block.TrailingExpr is not null)
                    foreach (var target in FindMatchSubjectCallTargets(block.TrailingExpr))
                        yield return target;
                break;
            case ExprStatement expr:
                foreach (var target in FindMatchSubjectCallTargets(expr.Expression))
                    yield return target;
                break;
            case ReturnStatement ret:
                foreach (var target in FindMatchSubjectCallTargets(ret.Value))
                    yield return target;
                break;
            case LetStatement let:
                foreach (var target in FindMatchSubjectCallTargets(let.Value))
                    yield return target;
                break;
            case IfStatement ifs:
                foreach (var target in FindMatchSubjectCallTargets(ifs.Condition))
                    yield return target;
                foreach (var target in FindMatchSubjectCallTargets(ifs.ThenBlock))
                    yield return target;
                if (ifs.ElseBlock is not null)
                    foreach (var target in FindMatchSubjectCallTargets(ifs.ElseBlock))
                        yield return target;
                break;
            case MatchExpr match:
                // The subject call itself is "handled"
                if (match.Subject is CallExpr call && call.Target is IdentifierExpr id)
                    yield return id.Name;
                // Walk the match subject expression tree for nested match-subject
                // calls (e.g. inside `match outer(inner(...)) { ... }`).
                foreach (var target in FindMatchSubjectCallTargets(match.Subject))
                    yield return target;
                foreach (var arm in match.Arms)
                    foreach (var target in FindMatchSubjectCallTargets(arm.Body))
                        yield return target;
                break;
            case CallExpr callExpr:
                // Don't yield the call target itself — only match-subject calls
                // are "handled". Just traverse arguments to find nested matches.
                foreach (var arg in callExpr.Arguments)
                    foreach (var target in FindMatchSubjectCallTargets(arg))
                        yield return target;
                break;
            case LambdaExpr lambda:
                foreach (var target in FindMatchSubjectCallTargets(lambda.Body))
                    yield return target;
                break;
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
