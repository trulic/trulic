using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Validates type references, trait conformance, function signatures,
/// capabilities, example fields, and with-expression field names.
/// </summary>
public sealed class TypeChecker
{
    // Seed was withdrawn (ADR-0017): its only documented consumption API
    // (Seed.nextInteger via tuple destructuring) never existed, so `using [Seed]`
    // now resolves to the unknown-capability diagnostic like any other typo.
    private static readonly HashSet<string> ValidCapabilities = new()
    {
        "Moment", "CauseId"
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
                case TagDecl t:
                    CheckTag(t);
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
    // Shape / Entity
    //
    // Shape and Entity declarations share all structural checks (field types,
    // trait conformance, example field existence). The only difference is the
    // kind label used in diagnostics ("shape" vs "entity"). We dispatch both
    // through CheckStructureDeclaration so there is a single implementation of
    // the rules and diagnostic messages stay consistent.
    // -----------------------------------------------------------------------

    private void CheckShape(ShapeDecl shape) =>
        CheckStructureDeclaration(
            kind: "shape",
            capitalizedKind: "Shape",
            name: shape.Name,
            location: shape.Location,
            typeParams: shape.TypeParams,
            fields: shape.Fields,
            traitImpls: shape.TraitImpls,
            examples: shape.Examples,
            implementBlocks: shape.ImplementBlocks);

    private void CheckEntity(EntityDecl entity) =>
        CheckStructureDeclaration(
            kind: "entity",
            capitalizedKind: "Entity",
            name: entity.Name,
            location: entity.Location,
            typeParams: entity.TypeParams,
            fields: entity.Fields,
            traitImpls: entity.TraitImpls,
            examples: entity.Examples,
            implementBlocks: entity.ImplementBlocks);

    private void CheckStructureDeclaration(
        string kind,
        string capitalizedKind,
        string name,
        SourceLocation location,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<TypeRef> traitImpls,
        IReadOnlyList<ExampleBlock> examples,
        IReadOnlyList<ImplementBlock> implementBlocks)
    {
        // Register generic type params for this scope
        foreach (var tp in typeParams)
            _typeParamsInScope.Add(tp);

        // Duplicate field names — report once per repeated name, keeping the first
        // occurrence so downstream analysis still has a stable field to reference.
        var seenFields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (!seenFields.Add(field.Name))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.DuplicateFieldName,
                    $"{capitalizedKind} '{name}' declares duplicate field '{field.Name}'",
                    DiagnosticSeverity.Error,
                    field.Location));
            }
        }

        // Check field types
        foreach (var field in fields)
            CheckTypeRef(field.Type);

        // Trait conformance
        foreach (var traitRef in traitImpls)
        {
            CheckTypeRef(traitRef);
            var resolved = _symbols.ResolveType(traitRef.Name);
            if (resolved?.Declaration is TraitDecl trait)
                CheckTraitConformance(kind, capitalizedKind, name, location, fields, implementBlocks, trait);
        }

        // Examples: field names must exist on the declaration, and every
        // declared field must be assigned — examples lower to the record's
        // full positional constructor, so a partial example is uncompilable
        // in the generated C# (#502).
        var fieldNames = new HashSet<string>(fields.Select(f => f.Name));
        foreach (var example in examples)
        {
            var assignedRoots = new HashSet<string>(StringComparer.Ordinal);
            foreach (var assignment in example.Assignments)
            {
                var rootField = assignment.Path[0];
                assignedRoots.Add(rootField);
                if (!fieldNames.Contains(rootField))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidFieldAccess,
                        $"Example '{example.Name}' assigns unknown field '{rootField}' on {kind} '{name}'",
                        DiagnosticSeverity.Error,
                        assignment.Location));
                }
            }

            var missing = fields
                .Select(f => f.Name)
                .Where(f => !assignedRoots.Contains(f))
                .ToList();
            if (missing.Count > 0)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ExampleMissingField,
                    $"Example '{example.Name}' on {kind} '{name}' does not assign " +
                    $"field{(missing.Count == 1 ? "" : "s")} {string.Join(", ", missing.Select(m => $"'{m}'"))}; " +
                    "examples construct the full record, so every field must be assigned",
                    DiagnosticSeverity.Error,
                    example.Location));
            }
        }

        // Clean up type params
        foreach (var tp in typeParams)
            _typeParamsInScope.Remove(tp);
    }

    /// <summary>
    /// Tag field types must be usable as C# attribute arguments — tags lower
    /// to attribute classes and their applications to attribute usages, where
    /// only compile-time-constant types are legal (#502). <c>Decimal</c>,
    /// <c>Uuid</c>, <c>DateTime</c>, lists, and every other type are CS0181 at
    /// each application site, so reject them at the declaration in Trulic terms.
    /// </summary>
    private static readonly HashSet<string> AttributeLegalTagFieldTypes = new()
    {
        "String", "Integer", "Int64", "Int32", "Boolean"
    };

    private void CheckTag(TagDecl tag)
    {
        foreach (var field in tag.Fields)
        {
            if (!AttributeLegalTagFieldTypes.Contains(field.Type.Name))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.UnsupportedTagFieldType,
                    $"Tag '{tag.Name}' declares field '{field.Name}' of type '{field.Type.Name}', which " +
                    "cannot be a C# attribute argument; tag fields must be String, Integer, Int64, Int32, " +
                    "or Boolean",
                    DiagnosticSeverity.Error,
                    field.Location));
            }
        }
    }

    private void CheckTraitConformance(
        string kind,
        string capitalizedKind,
        string declName,
        SourceLocation declLocation,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<ImplementBlock> implementBlocks,
        TraitDecl trait)
    {
        // Group-first so a duplicate field name (already reported by
        // CheckStructureDeclaration) doesn't crash the trait-conformance check.
        var fieldTypes = fields
            .GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Type, StringComparer.Ordinal);

        // Check for implement block that maps trait fields to declaration fields
        var implementBlock = implementBlocks.FirstOrDefault(b => b.TraitName == trait.Name);
        var aliasMap = new Dictionary<string, IReadOnlyList<string>>();
        if (implementBlock is not null)
        {
            foreach (var mapping in implementBlock.Mappings)
            {
                if (aliasMap.ContainsKey(mapping.TraitField))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidTraitFieldAlias,
                        $"Implement block for trait '{trait.Name}' on {kind} '{declName}' contains duplicate mapping for trait field '{mapping.TraitField}'",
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
            if (fieldTypes.TryGetValue(required.Name, out var actual))
            {
                if (actual.Name != required.Type.Name)
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TraitNotSatisfied,
                        $"{capitalizedKind} '{declName}' field '{required.Name}' has type '{actual.Name}' but trait '{trait.Name}' requires '{required.Type.Name}'",
                        DiagnosticSeverity.Error,
                        declLocation));
                }
            }
            // Alias mapping via implement block
            else if (aliasMap.TryGetValue(required.Name, out var sourcePath))
            {
                if (!fieldTypes.ContainsKey(sourcePath[0]))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidTraitFieldAlias,
                        $"Implement block for '{trait.Name}' maps '{required.Name}' to '{string.Join(".", sourcePath)}', but field '{sourcePath[0]}' does not exist on {kind} '{declName}'",
                        DiagnosticSeverity.Error,
                        implementBlock!.Mappings.First(m => m.TraitField == required.Name).Location));
                }
            }
            // Missing entirely
            else
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TraitNotSatisfied,
                    $"{capitalizedKind} '{declName}' is missing trait field '{required.Name}' required by '{trait.Name}'",
                    DiagnosticSeverity.Error,
                    declLocation));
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

                // Unresolved call target (e.g. a typo) — leave it to undefined-
                // symbol diagnostics rather than crashing on a null callee.
                if (callee is null)
                    continue;

                var calleeRejects = ExternContracts.GetEffectiveRejects(callee);
                if (calleeRejects is null)
                    continue;

                if (func.Rejects is null)
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.UnhandledRejection,
                        $"Function '{func.Name}' calls '{calleeName}' which rejects '{calleeRejects.Name}', but '{func.Name}' does not declare a rejects clause",
                        DiagnosticSeverity.Error,
                        func.Location));
                }
                else if (func.Rejects.Name != calleeRejects.Name)
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.IncompatibleRejection,
                        $"Function '{func.Name}' rejects '{func.Rejects.Name}' but calls '{calleeName}' which rejects '{calleeRejects.Name}'; use match to handle the rejection",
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
