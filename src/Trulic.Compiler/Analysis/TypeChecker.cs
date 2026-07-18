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
            // #391: offer a Damerau-Levenshtein "did you mean?" over every
            // resolvable type name, so a typo'd type is a one-edit fix.
            var suggestion = Syntax.Parsing.Suggestions.ClosestKeyword(
                typeRef.Name, _symbols.TypeNameCandidates(includeErrorTypes));
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UndefinedType,
                suggestion is null
                    ? $"Type '{typeRef.Name}' is not defined"
                    : $"Type '{typeRef.Name}' is not defined; did you mean '{suggestion}'?",
                DiagnosticSeverity.Error,
                typeRef.Location));
        }

        // Check generic arity. #463: this must cover the whole vocabulary —
        // built-in generics (a bare `List` or one-arg `Map` emits uncompilable
        // C#), type args on non-generic declarations and built-in scalars
        // (`Point<Integer>`, `Integer<String>`), and user generics — not just
        // user-declared types with a nonzero arity.
        if (resolved is not null)
        {
            var expectedArity = resolved.Declaration switch
            {
                ShapeDecl s => s.TypeParams.Count,
                EntityDecl en => en.TypeParams.Count,
                UnionDecl u => u.TypeParams.Count,
                BuiltInMarker b => BuiltInGenericArity(b.TypeName),
                _ => 0
            };

            if (typeRef.TypeArgs.Count != expectedArity)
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

    /// <summary>
    /// Declared arity of the built-in generic containers; every other built-in
    /// (scalars, domain primitives, built-in error types) is non-generic.
    /// Mirrors <c>SymbolTable.BuiltInGenericNames</c>.
    /// </summary>
    private static int BuiltInGenericArity(string name) => name switch
    {
        "List" => 1,
        "Option" => 1,
        "Map" => 2,
        "Result" => 2,
        _ => 0
    };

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
            // Direct field match. #463: compare the full parameterized type,
            // not just the outer name — `List<Money>` must not satisfy a trait
            // field requiring `List<Decimal>` (codegen emits the trait as a C#
            // interface, so the mismatch surfaces as an uncompilable .g.cs).
            if (fieldTypes.TryGetValue(required.Name, out var actual))
            {
                if (!TypeRef.StructurallyEquals(actual, required.Type))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TraitNotSatisfied,
                        $"{capitalizedKind} '{declName}' field '{required.Name}' has type '{actual.Format()}' but trait '{trait.Name}' requires '{required.Type.Format()}'",
                        DiagnosticSeverity.Error,
                        declLocation));
                }
            }
            // Alias mapping via implement block
            else if (aliasMap.TryGetValue(required.Name, out var sourcePath))
            {
                var mappingLocation = implementBlock!.Mappings
                    .First(m => m.TraitField == required.Name).Location;
                if (!fieldTypes.TryGetValue(sourcePath[0], out var rootType))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidTraitFieldAlias,
                        $"Implement block for '{trait.Name}' maps '{required.Name}' to '{string.Join(".", sourcePath)}', but field '{sourcePath[0]}' does not exist on {kind} '{declName}'",
                        DiagnosticSeverity.Error,
                        mappingLocation));
                }
                else
                {
                    // #463: existence alone is not conformance — the mapped
                    // path's resolved type must match the trait requirement.
                    // Paths that traverse a type whose fields the module can't
                    // see (a built-in, an unresolved import) stay unchecked, as
                    // before.
                    var mappedType = ResolveFieldPathType(rootType, sourcePath);
                    if (mappedType is not null &&
                        !TypeRef.StructurallyEquals(mappedType, required.Type))
                    {
                        _diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.TraitNotSatisfied,
                            $"{capitalizedKind} '{declName}' maps trait field '{required.Name}' to " +
                            $"'{string.Join(".", sourcePath)}' of type '{mappedType.Format()}' but " +
                            $"trait '{trait.Name}' requires '{required.Type.Format()}'",
                            DiagnosticSeverity.Error,
                            mappingLocation));
                    }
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

    /// <summary>
    /// Resolves the type at the end of a dotted field path whose first segment
    /// has type <paramref name="rootType"/>, walking shape/entity field
    /// declarations. Returns null when any intermediate type's fields are not
    /// visible (built-in, trait, unresolved), leaving that path unchecked.
    /// </summary>
    private TypeRef? ResolveFieldPathType(TypeRef rootType, IReadOnlyList<string> path)
    {
        var current = rootType;
        for (var i = 1; i < path.Count; i++)
        {
            var fields = _symbols.ResolveType(current.Name)?.Declaration switch
            {
                ShapeDecl s => s.Fields,
                EntityDecl e => e.Fields,
                _ => null
            };
            var next = fields?.FirstOrDefault(f => f.Name == path[i])?.Type;
            if (next is null)
                return null;
            current = next;
        }
        return current;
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

    // #463: this walk must reach every expression position — a with-expression
    // nested under member access, binary/unary operators, construct values,
    // list literals, table cells, emit/reject payloads, or a match-arm block
    // body used to skip validation entirely and ship the invalid field to
    // codegen, which emitted an uncompilable .g.cs.
    private void CheckWithExpressionsInNode(AstNode node)
    {
        switch (node)
        {
            case WithExpr withExpr:
                CheckWithExpr(withExpr);
                CheckWithExpressionsInNode(withExpr.Base);
                foreach (var assignment in withExpr.Assignments)
                    CheckWithExpressionsInNode(assignment);
                break;
            case Block block:
                CheckWithExpressionsInBlock(block);
                break;
            case LetStatement let:
                CheckWithExpressionsInNode(let.Value);
                break;
            case ReturnStatement ret:
                CheckWithExpressionsInNode(ret.Value);
                break;
            case RejectStatement reject:
                CheckWithExpressionsInNode(reject.Error);
                break;
            case EmitStatement emit:
                CheckWithExpressionsInNode(emit.Event);
                break;
            case ExprStatement exprStmt:
                CheckWithExpressionsInNode(exprStmt.Expression);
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
                {
                    if (arm.Guard is not null)
                        CheckWithExpressionsInNode(arm.Guard);
                    CheckWithExpressionsInNode(arm.Body);
                }
                break;
            case CallExpr call:
                CheckWithExpressionsInNode(call.Target);
                foreach (var arg in call.Arguments)
                    CheckWithExpressionsInNode(arg);
                break;
            case BinaryExpr bin:
                CheckWithExpressionsInNode(bin.Left);
                CheckWithExpressionsInNode(bin.Right);
                break;
            case UnaryExpr un:
                CheckWithExpressionsInNode(un.Operand);
                break;
            case MemberAccessExpr member:
                CheckWithExpressionsInNode(member.Object);
                break;
            case IndexExpr index:
                CheckWithExpressionsInNode(index.Collection);
                CheckWithExpressionsInNode(index.Index);
                break;
            case ListExpr list:
                foreach (var element in list.Elements)
                    CheckWithExpressionsInNode(element);
                break;
            case SomeExpr some:
                CheckWithExpressionsInNode(some.Value);
                break;
            case ConstructExpr construct:
                foreach (var assignment in construct.Assignments)
                    CheckWithExpressionsInNode(assignment);
                break;
            case FieldAssignment fieldAssignment:
                CheckWithExpressionsInNode(fieldAssignment.Value);
                break;
            case IndexedFieldAssignment indexed:
                foreach (var segment in indexed.Segments)
                    if (segment.Index is not null)
                        CheckWithExpressionsInNode(segment.Index);
                CheckWithExpressionsInNode(indexed.Value);
                break;
            case TableExpr tableExpr:
                foreach (var row in tableExpr.Rows)
                {
                    foreach (var pattern in row.Patterns)
                        CheckWithExpressionsInNode(pattern);
                    CheckWithExpressionsInNode(row.Result);
                }
                break;
            case RoundedDivisionExpr rounded:
                CheckWithExpressionsInNode(rounded.Left);
                CheckWithExpressionsInNode(rounded.Right);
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

    /// <summary>A resolvable call written in a function body: the call node
    /// (its identity distinguishes sites that share a callee name), the
    /// optional qualifier written before the name (an import alias or module
    /// path), and the short callee name.</summary>
    private readonly record struct RejectionCallSite(CallExpr Call, string? Qualifier, string Name);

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

            // Calls whose result is the subject of an enclosing `match` are
            // explicitly handled. Tracked per call *site* (reference identity),
            // not by callee name — one handled `match Parse(x)` must not
            // suppress a different, unhandled `Parse(x)` elsewhere in the same
            // function (#468(a)).
            var handledSites = new HashSet<CallExpr>(ReferenceComparer<CallExpr>.Instance);
            foreach (var site in FindMatchSubjectCallSites(func.Body))
                handledSites.Add(site);

            foreach (var site in FindCallSites(func.Body))
            {
                if (handledSites.Contains(site.Call))
                    continue;

                // Unresolved call target (e.g. a typo, or a variant
                // constructor) — leave it to undefined-symbol diagnostics
                // rather than crashing on a null callee.
                var callee = ResolveCallee(site.Qualifier, site.Name, functionsByName);
                if (callee is null)
                    continue;

                var calleeRejects = ExternContracts.GetEffectiveRejects(callee);
                if (calleeRejects is null)
                    continue;

                var written = site.Qualifier is null ? site.Name : site.Qualifier + "." + site.Name;

                if (func.Rejects is null)
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.UnhandledRejection,
                        $"Function '{func.Name}' calls '{written}' which rejects '{calleeRejects.Name}', but '{func.Name}' does not declare a rejects clause",
                        DiagnosticSeverity.Error,
                        func.Location));
                }
                else if (func.Rejects.Name != calleeRejects.Name)
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.IncompatibleRejection,
                        $"Function '{func.Name}' rejects '{func.Rejects.Name}' but calls '{written}' which rejects '{calleeRejects.Name}'; use match to handle the rejection",
                        DiagnosticSeverity.Error,
                        func.Location));
                }
            }
        }
    }

    /// <summary>
    /// Resolve a written call target to its declaring function. Bare names
    /// prefer a module-local function, then any imported one. A qualified
    /// target (<c>E1.Risky</c>) resolves through the alias-qualified name the
    /// symbol table registers on import (<c>"{alias}.{name}"</c>), falling back
    /// to the qualifier's last segment for a direct module-path call
    /// (<c>Lib.Validation.Risky</c>). Returns <c>null</c> when nothing resolves
    /// — a variant constructor or an out-of-scope name.
    /// </summary>
    private FunctionDecl? ResolveCallee(string? qualifier, string name, Dictionary<string, FunctionDecl> functionsByName)
    {
        if (qualifier is null)
        {
            if (functionsByName.TryGetValue(name, out var local))
                return local;
            return _symbols.ResolveFunction(name)?.Declaration as FunctionDecl;
        }

        if (_symbols.ResolveFunction(qualifier + "." + name)?.Declaration is FunctionDecl direct)
            return direct;

        var lastSegment = LastSegment(qualifier);
        if (!string.Equals(lastSegment, qualifier, StringComparison.Ordinal)
            && _symbols.ResolveFunction(lastSegment + "." + name)?.Declaration is FunctionDecl viaLastSegment)
            return viaLastSegment;

        return null;
    }

    private static string LastSegment(string qualified)
    {
        var idx = qualified.LastIndexOf('.');
        return idx < 0 ? qualified : qualified.Substring(idx + 1);
    }

    /// <summary>Reference-identity comparer so a value-equality record (every
    /// AST node) can key a set on node identity rather than structural
    /// equality.</summary>
    private sealed class ReferenceComparer<T> : IEqualityComparer<T> where T : class
    {
        public static readonly ReferenceComparer<T> Instance = new();
        public bool Equals(T? a, T? b) => ReferenceEquals(a, b);
        public int GetHashCode(T obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    /// <summary>
    /// Yields every <see cref="CallExpr"/> that is the direct subject of a
    /// <c>match</c> — these are explicitly handled. Yields the call node itself
    /// (not its name), so the caller keys handled state on site identity, and
    /// regardless of whether the subject was written bare (<c>Parse(x)</c>) or
    /// qualified (<c>E1.Parse(x)</c>).
    /// </summary>
    private static IEnumerable<CallExpr> FindMatchSubjectCallSites(AstNode node)
    {
        switch (node)
        {
            case Block block:
                foreach (var stmt in block.Statements)
                    foreach (var target in FindMatchSubjectCallSites(stmt))
                        yield return target;
                if (block.TrailingExpr is not null)
                    foreach (var target in FindMatchSubjectCallSites(block.TrailingExpr))
                        yield return target;
                break;
            case ExprStatement expr:
                foreach (var target in FindMatchSubjectCallSites(expr.Expression))
                    yield return target;
                break;
            case ReturnStatement ret:
                foreach (var target in FindMatchSubjectCallSites(ret.Value))
                    yield return target;
                break;
            case LetStatement let:
                foreach (var target in FindMatchSubjectCallSites(let.Value))
                    yield return target;
                break;
            case IfStatement ifs:
                foreach (var target in FindMatchSubjectCallSites(ifs.Condition))
                    yield return target;
                foreach (var target in FindMatchSubjectCallSites(ifs.ThenBlock))
                    yield return target;
                if (ifs.ElseBlock is not null)
                    foreach (var target in FindMatchSubjectCallSites(ifs.ElseBlock))
                        yield return target;
                break;
            case MatchExpr match:
                // The subject call itself is "handled", whatever its target kind.
                if (match.Subject is CallExpr call)
                    yield return call;
                // Walk the match subject expression tree for nested match-subject
                // calls (e.g. inside `match outer(inner(...)) { ... }`).
                foreach (var target in FindMatchSubjectCallSites(match.Subject))
                    yield return target;
                foreach (var arm in match.Arms)
                    foreach (var target in FindMatchSubjectCallSites(arm.Body))
                        yield return target;
                break;
            case CallExpr callExpr:
                // Don't yield the call itself — only match-subject calls are
                // "handled". Just traverse arguments to find nested matches.
                foreach (var arg in callExpr.Arguments)
                    foreach (var target in FindMatchSubjectCallSites(arg))
                        yield return target;
                break;
            case LambdaExpr lambda:
                foreach (var target in FindMatchSubjectCallSites(lambda.Body))
                    yield return target;
                break;
        }
    }

    /// <summary>
    /// Yields every resolvable call site in an expression tree: calls whose
    /// target is a bare identifier (<c>Fn(x)</c>) or a qualified identifier
    /// (<c>E1.Fn(x)</c> — an import alias or module path). Qualified targets
    /// were previously invisible, so an alias-qualified rejecter escaped the
    /// call-graph obligations entirely (#468(b)). UFCS member calls are lowered
    /// to bare static calls before this runs, so member-access targets carry no
    /// resolvable rejection callee and are skipped.
    /// </summary>
    private static IEnumerable<RejectionCallSite> FindCallSites(AstNode node)
    {
        switch (node)
        {
            case Block block:
                foreach (var stmt in block.Statements)
                    foreach (var site in FindCallSites(stmt))
                        yield return site;
                if (block.TrailingExpr is not null)
                    foreach (var site in FindCallSites(block.TrailingExpr))
                        yield return site;
                break;
            case ExprStatement expr:
                foreach (var site in FindCallSites(expr.Expression))
                    yield return site;
                break;
            case ReturnStatement ret:
                foreach (var site in FindCallSites(ret.Value))
                    yield return site;
                break;
            case LetStatement let:
                foreach (var site in FindCallSites(let.Value))
                    yield return site;
                break;
            case IfStatement ifs:
                foreach (var site in FindCallSites(ifs.Condition))
                    yield return site;
                foreach (var site in FindCallSites(ifs.ThenBlock))
                    yield return site;
                if (ifs.ElseBlock is not null)
                    foreach (var site in FindCallSites(ifs.ElseBlock))
                        yield return site;
                break;
            case CallExpr call:
                switch (call.Target)
                {
                    case IdentifierExpr id:
                        yield return new RejectionCallSite(call, null, id.Name);
                        break;
                    case QualifiedIdentifierExpr qid when qid.Parts.Count >= 2:
                        yield return new RejectionCallSite(
                            call,
                            string.Join(".", qid.Parts.Take(qid.Parts.Count - 1)),
                            qid.Parts[^1]);
                        break;
                }
                foreach (var arg in call.Arguments)
                    foreach (var site in FindCallSites(arg))
                        yield return site;
                break;
            case BinaryExpr bin:
                foreach (var site in FindCallSites(bin.Left))
                    yield return site;
                foreach (var site in FindCallSites(bin.Right))
                    yield return site;
                break;
            case WithExpr with:
                foreach (var site in FindCallSites(with.Base))
                    yield return site;
                foreach (var assignment in with.Assignments)
                    foreach (var site in FindCallSites(assignment))
                        yield return site;
                break;
            case FieldAssignment field:
                foreach (var site in FindCallSites(field.Value))
                    yield return site;
                break;
            case IndexedFieldAssignment indexed:
                foreach (var seg in indexed.Segments)
                    if (seg.Index is not null)
                        foreach (var site in FindCallSites(seg.Index))
                            yield return site;
                foreach (var site in FindCallSites(indexed.Value))
                    yield return site;
                break;
            case ConstructExpr ctor:
                foreach (var assignment in ctor.Assignments)
                    foreach (var site in FindCallSites(assignment.Value))
                        yield return site;
                break;
            case EmitStatement emit:
                foreach (var site in FindCallSites(emit.Event))
                    yield return site;
                break;
            case RejectStatement rej:
                foreach (var site in FindCallSites(rej.Error))
                    yield return site;
                break;
            case MatchExpr match:
                foreach (var site in FindCallSites(match.Subject))
                    yield return site;
                foreach (var arm in match.Arms)
                {
                    foreach (var site in FindCallSites(arm.Body))
                        yield return site;
                    if (arm.Guard is not null)
                        foreach (var site in FindCallSites(arm.Guard))
                            yield return site;
                }
                break;
            case LambdaExpr lambda:
                foreach (var site in FindCallSites(lambda.Body))
                    yield return site;
                break;
        }
    }
}
