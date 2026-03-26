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

        return _diagnostics;
    }

    // -----------------------------------------------------------------------
    // Type reference resolution
    // -----------------------------------------------------------------------

    private void CheckTypeRef(TypeRef typeRef, bool includeErrorTypes = false)
    {
        if (_symbols.ResolveType(typeRef.Name, includeErrorTypes) is null && !_typeParamsInScope.Contains(typeRef.Name))
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UndefinedType,
                $"Type '{typeRef.Name}' is not defined",
                DiagnosticSeverity.Error,
                typeRef.Location));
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

    private void CheckTraitConformance(ShapeDecl shape, TraitDecl trait)
    {
        var shapeFields = shape.Fields.ToDictionary(f => f.Name, f => f.Type);

        foreach (var required in trait.Fields)
        {
            if (!shapeFields.TryGetValue(required.Name, out var actual))
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TraitNotSatisfied,
                    $"Shape '{shape.Name}' is missing trait field '{required.Name}' required by '{trait.Name}'",
                    DiagnosticSeverity.Error,
                    shape.Location));
            }
            else if (actual.Name != required.Type.Name)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TraitNotSatisfied,
                    $"Shape '{shape.Name}' field '{required.Name}' has type '{actual.Name}' but trait '{trait.Name}' requires '{required.Type.Name}'",
                    DiagnosticSeverity.Error,
                    shape.Location));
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

        // Emits must reference a union decl
        if (func.Emits is not null)
        {
            CheckTypeRef(func.Emits);
            var resolved = _symbols.ResolveType(func.Emits.Name);
            if (resolved is not null && resolved.Declaration is not UnionDecl)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TypeMismatch,
                    $"Function '{func.Name}' emits type '{func.Emits.Name}' which is not a union declaration",
                    DiagnosticSeverity.Error,
                    func.Emits.Location));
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
        }
    }

    private void ValidateFieldAssignmentsAgainstShape(string typeName, IReadOnlyList<FieldAssignment> assignments, SourceLocation location)
    {
        var resolved = _symbols.ResolveType(typeName);
        if (resolved?.Declaration is ShapeDecl shape)
        {
            var fieldNames = new HashSet<string>(shape.Fields.Select(f => f.Name));
            foreach (var assignment in assignments)
            {
                var rootField = assignment.Path[0];
                if (!fieldNames.Contains(rootField))
                {
                    _diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.InvalidFieldAccess,
                        $"Field '{rootField}' does not exist on shape '{typeName}'",
                        DiagnosticSeverity.Error,
                        assignment.Location));
                }
            }
        }
    }
}
