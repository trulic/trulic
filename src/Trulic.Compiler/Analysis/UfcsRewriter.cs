using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

internal static class UfcsRewriter
{
    private static readonly TypeRef UnknownLambdaParameterType = TypeRef.Simple("UnknownLambdaParam");

    /// <summary>
    /// Build a reusable module-name lookup with first-wins semantics so duplicate
    /// module names don't throw. Orchestrators that emit per-module should call
    /// this once and pass the result to <see cref="RewriteModule"/> via
    /// <c>moduleLookup</c> to avoid rebuilding on every call.
    /// </summary>
    public static IReadOnlyDictionary<string, ModuleDecl> BuildModuleLookup(IReadOnlyList<ModuleDecl> modules)
    {
        var lookup = new Dictionary<string, ModuleDecl>(modules.Count, StringComparer.Ordinal);
        foreach (var m in modules)
        {
            if (!lookup.ContainsKey(m.Name))
                lookup[m.Name] = m;
        }
        return lookup;
    }

    public static ModuleDecl RewriteModule(
        ModuleDecl module,
        SymbolTable? symbols = null,
        IReadOnlyList<ModuleDecl>? allModules = null,
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup = null)
    {
        // Include zero-arg pure functions: they can never be UFCS *targets*
        // (TryRewriteUfcsCall enforces Params.Count > 0), but TryResolveExprType
        // needs to know their return types so a `let x = ZeroArgFn()` binding
        // can resolve, allowing a downstream `x.OtherFn()` UFCS call to lower.
        var functionsByName = module.Declarations
            .OfType<FunctionDecl>()
            .Where(f => f.Kind == FunctionKind.Pure)
            .GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        // Supplement with imported pure functions from the symbol table so that
        // UFCS works on functions imported from other modules (semantic analysis path).
        if (symbols is not null)
        {
            foreach (var entry in symbols.AllFunctions)
            {
                if (entry.Declaration is FunctionDecl importedFunc &&
                    importedFunc.Kind == FunctionKind.Pure &&
                    !functionsByName.ContainsKey(entry.Name))
                {
                    functionsByName[entry.Name] = importedFunc;
                }
            }
        }
        else if (moduleLookup is not null || allModules is not null)
        {
            // Fallback for code-gen and test-emitter call sites that have module
            // declarations available but no symbol table.
            // Prefer a precomputed lookup (orchestrators should pass one to avoid
            // O(N²) when emitting per module). If only `allModules` is supplied,
            // build a first-wins map so duplicate module names don't throw —
            // duplicate-module diagnostics elsewhere handle the error case.
            var moduleByName = moduleLookup ?? BuildModuleLookup(allModules!);

            foreach (var import in module.Imports)
            {
                if (!moduleByName.TryGetValue(import.ModulePath, out var sourceModule))
                    continue;

                // Hoist the imported-name set out of the per-function filter so
                // it isn't re-evaluated for every pure function in the source.
                var importedNames = import.TypeList.Count > 0
                    ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                    : null;

                foreach (var func in sourceModule.Declarations.OfType<FunctionDecl>())
                {
                    if (func.Kind != FunctionKind.Pure)
                        continue;
                    if (importedNames is not null && !importedNames.Contains(func.Name))
                        continue;
                    if (!functionsByName.ContainsKey(func.Name))
                        functionsByName[func.Name] = func;
                }
            }
        }

        var shapesByName = module.Declarations
            .OfType<ShapeDecl>()
            .GroupBy(s => s.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var declarations = module.Declarations
            .Select(decl => RewriteDeclaration(decl, functionsByName, shapesByName))
            .ToList();

        return module with { Declarations = declarations };
    }

    private static AstNode RewriteDeclaration(
        AstNode decl,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName)
    {
        return decl switch
        {
            FunctionDecl func => RewriteFunctionDecl(func, functionsByName, shapesByName),
            ShapeDecl shape => RewriteShapeDecl(shape, functionsByName, shapesByName),
            ProjectionDecl projection => RewriteProjectionDecl(projection, functionsByName, shapesByName),
            TypeAliasDecl alias => RewriteTypeAliasDecl(alias, functionsByName, shapesByName),
            _ => decl,
        };
    }

    private static Dictionary<string, TypeRef> NewScope() =>
        new(StringComparer.Ordinal);

    private static Dictionary<string, TypeRef> CopyScope(IReadOnlyDictionary<string, TypeRef> scope)
    {
        var copy = new Dictionary<string, TypeRef>(scope.Count, StringComparer.Ordinal);
        foreach (var kv in scope)
            copy[kv.Key] = kv.Value;
        return copy;
    }

    private static Dictionary<string, TypeRef> ScopeFromParams(IEnumerable<ParamDecl> parameters)
    {
        var scope = NewScope();
        foreach (var param in parameters)
            scope[param.Name] = param.Type;
        return scope;
    }

    private static FunctionDecl RewriteFunctionDecl(
        FunctionDecl func,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName)
    {
        var paramScope = ScopeFromParams(func.Params);

        var body = func.Body is null
            ? null
            : RewriteBlock(func.Body, new Dictionary<string, TypeRef>(paramScope, StringComparer.Ordinal), functionsByName, shapesByName);

        var verifyBlocks = func.VerifyBlocks
            .Select(vb => RewriteVerifyBlock(vb, functionsByName, shapesByName))
            .ToList();

        return func with
        {
            Body = body,
            VerifyBlocks = verifyBlocks,
        };
    }

    private static VerifyBlock RewriteVerifyBlock(
        VerifyBlock block,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName)
    {
        var assertions = block.Assertions
            .Select(a => RewriteVerifyAssertion(a, functionsByName, shapesByName))
            .ToList();
        return block with { Assertions = assertions };
    }

    private static VerifyAssertion RewriteVerifyAssertion(
        VerifyAssertion assertion,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName)
    {
        // Verify assertion inputs and expectations have no named scope —
        // they're standalone expressions. UFCS lowering still applies when
        // the receiver type is statically resolvable (e.g. nested CallExpr,
        // ConstructExpr, qualified example reference).
        var emptyScope = NewScope();
        var inputs = assertion.Inputs
            .Select(i => RewriteExpr(i, emptyScope, functionsByName, shapesByName))
            .ToList();
        var expected = RewriteVerifyExpectation(assertion.Expected, functionsByName, shapesByName);
        return assertion with { Inputs = inputs, Expected = expected };
    }

    private static VerifyExpectation RewriteVerifyExpectation(
        VerifyExpectation expected,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName)
    {
        var emptyScope = NewScope();
        return expected with
        {
            EqualityValue = expected.EqualityValue is null
                ? null
                : RewriteExpr(expected.EqualityValue, emptyScope, functionsByName, shapesByName),
            PatternFields = expected.PatternFields?
                .Select(f => (FieldAssignment)RewriteExpr(f, emptyScope, functionsByName, shapesByName))
                .ToList(),
            RejectsValue = expected.RejectsValue is null
                ? null
                : RewriteExpr(expected.RejectsValue, emptyScope, functionsByName, shapesByName),
            EmitsValues = expected.EmitsValues?
                .Select(e => RewriteExpr(e, emptyScope, functionsByName, shapesByName))
                .ToList(),
        };
    }

    private static ShapeDecl RewriteShapeDecl(
        ShapeDecl shape,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName)
    {
        // Shape checks and transition arrow checks reference fields by bare
        // name (e.g. `check amount == Total ...`), so the field set forms
        // the implicit scope.
        var fieldScope = NewScope();
        foreach (var field in shape.Fields)
            fieldScope[field.Name] = field.Type;

        var checks = shape.Checks
            .Select(c => RewriteCheckClause(c, fieldScope, functionsByName, shapesByName))
            .ToList();

        var examples = shape.Examples
            .Select(e => RewriteExampleBlock(e, functionsByName, shapesByName))
            .ToList();

        var transitions = shape.Transitions is null
            ? null
            : RewriteTransitionsBlock(shape.Transitions, fieldScope, functionsByName, shapesByName);

        return shape with
        {
            Checks = checks,
            Examples = examples,
            Transitions = transitions,
        };
    }

    private static CheckClause RewriteCheckClause(
        CheckClause check,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName)
    {
        var localScope = CopyScope(scope);
        return check with
        {
            Condition = RewriteExpr(check.Condition, localScope, functionsByName, shapesByName),
            RejectsExpr = RewriteExpr(check.RejectsExpr, localScope, functionsByName, shapesByName),
        };
    }

    private static ExampleBlock RewriteExampleBlock(
        ExampleBlock example,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName)
    {
        var emptyScope = NewScope();
        var assignments = example.Assignments
            .Select(a => (FieldAssignment)RewriteExpr(a, emptyScope, functionsByName, shapesByName))
            .ToList();
        return example with { Assignments = assignments };
    }

    private static TransitionsBlock RewriteTransitionsBlock(
        TransitionsBlock transitions,
        IReadOnlyDictionary<string, TypeRef> shapeFieldScope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName)
    {
        var entries = transitions.Entries
            .Select(e => RewriteTransitionEntry(e, shapeFieldScope, functionsByName, shapesByName))
            .ToList();
        return transitions with { Entries = entries };
    }

    private static TransitionEntry RewriteTransitionEntry(
        TransitionEntry entry,
        IReadOnlyDictionary<string, TypeRef> shapeFieldScope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName)
    {
        var scope = CopyScope(shapeFieldScope);
        foreach (var param in entry.Params)
            scope[param.Name] = param.Type;

        var arrows = entry.Arrows
            .Select(a => RewriteTransitionArrow(a, scope, functionsByName, shapesByName))
            .ToList();

        return entry with { Arrows = arrows };
    }

    private static TransitionArrow RewriteTransitionArrow(
        TransitionArrow arrow,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName)
    {
        var checks = arrow.Checks
            .Select(c => RewriteCheckClause(c, scope, functionsByName, shapesByName))
            .ToList();

        var withUpdates = arrow.WithUpdates
            .Select(w => (FieldAssignment)RewriteExpr(w, CopyScope(scope), functionsByName, shapesByName))
            .ToList();

        return arrow with { Checks = checks, WithUpdates = withUpdates };
    }

    private static ProjectionDecl RewriteProjectionDecl(
        ProjectionDecl projection,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName)
    {
        var initBlock = RewriteBlock(projection.InitBlock, NewScope(), functionsByName, shapesByName);
        var handlers = projection.Handlers
            .Select(h => RewriteWhenHandler(h, functionsByName, shapesByName))
            .ToList();
        return projection with { InitBlock = initBlock, Handlers = handlers };
    }

    private static WhenHandler RewriteWhenHandler(
        WhenHandler handler,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName)
    {
        // Best-effort: bind the handler's event payload to a TypeRef whose
        // name matches the event variant. UFCS calls on the binding only
        // lower if a pure function exists with that exact receiver type;
        // otherwise the call passes through unchanged (correct fallback).
        var scope = NewScope();
        scope[handler.BindingName] = TypeRef.Simple(handler.EventVariantName);
        return handler with
        {
            Body = RewriteBlock(handler.Body, scope, functionsByName, shapesByName),
        };
    }

    private static TypeAliasDecl RewriteTypeAliasDecl(
        TypeAliasDecl alias,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName)
    {
        var emptyScope = NewScope();
        var checks = alias.Checks
            .Select(c => RewriteCheckClause(c, emptyScope, functionsByName, shapesByName))
            .ToList();
        return alias with { Checks = checks };
    }

    private static Block RewriteBlock(
        Block block,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName)
    {
        var statements = new List<AstNode>(block.Statements.Count);
        foreach (var statement in block.Statements)
            statements.Add(RewriteStatement(statement, scope, functionsByName, shapesByName));

        var trailingExpr = block.TrailingExpr is null
            ? null
            : RewriteExpr(block.TrailingExpr, scope, functionsByName, shapesByName);

        return block with { Statements = statements, TrailingExpr = trailingExpr };
    }

    private static AstNode RewriteStatement(
        AstNode statement,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName)
    {
        switch (statement)
        {
            case LetStatement let:
            {
                var value = RewriteExpr(let.Value, scope, functionsByName, shapesByName);
                var rewritten = let with { Value = value };
                var inferredType = let.TypeAnnotation ?? TryResolveExprType(value, scope, functionsByName, shapesByName);
                if (inferredType is not null)
                    scope[let.Name] = inferredType;
                return rewritten;
            }
            case ReturnStatement ret:
                return ret with { Value = RewriteExpr(ret.Value, scope, functionsByName, shapesByName) };
            case RejectStatement reject:
                return reject with { Error = RewriteExpr(reject.Error, scope, functionsByName, shapesByName) };
            case EmitStatement emit:
                return emit with { Event = RewriteExpr(emit.Event, scope, functionsByName, shapesByName) };
            case ExprStatement expr:
                return expr with { Expression = RewriteExpr(expr.Expression, scope, functionsByName, shapesByName) };
            case IfStatement ifs:
                return ifs with
                {
                    Condition = RewriteExpr(ifs.Condition, scope, functionsByName, shapesByName),
                    ThenBlock = RewriteBlock(ifs.ThenBlock, CopyScope(scope), functionsByName, shapesByName),
                    ElseBlock = ifs.ElseBlock is null
                        ? null
                        : RewriteBlock(ifs.ElseBlock, CopyScope(scope), functionsByName, shapesByName),
                };
            default:
                return statement;
        }
    }

    private static AstNode RewriteExpr(
        AstNode expr,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName)
    {
        switch (expr)
        {
            case CallExpr call:
            {
                var target = RewriteExpr(call.Target, scope, functionsByName, shapesByName);
                var arguments = call.Arguments
                    .Select(arg => RewriteExpr(arg, scope, functionsByName, shapesByName))
                    .ToList();

                if (target is MemberAccessExpr memberAccess &&
                    TryRewriteUfcsCall(memberAccess, arguments, scope, functionsByName, shapesByName, out var rewrittenCall))
                {
                    return rewrittenCall;
                }

                return call with { Target = target, Arguments = arguments };
            }
            case MemberAccessExpr member:
                return member with { Object = RewriteExpr(member.Object, scope, functionsByName, shapesByName) };
            case IndexExpr index:
                return index with
                {
                    Collection = RewriteExpr(index.Collection, scope, functionsByName, shapesByName),
                    Index = RewriteExpr(index.Index, scope, functionsByName, shapesByName),
                };
            case BinaryExpr binary:
                return binary with
                {
                    Left = RewriteExpr(binary.Left, scope, functionsByName, shapesByName),
                    Right = RewriteExpr(binary.Right, scope, functionsByName, shapesByName),
                };
            case UnaryExpr unary:
                return unary with { Operand = RewriteExpr(unary.Operand, scope, functionsByName, shapesByName) };
            case WithExpr withExpr:
                return withExpr with
                {
                    Base = RewriteExpr(withExpr.Base, scope, functionsByName, shapesByName),
                    Assignments = withExpr.Assignments
                        .Select(a => RewriteExpr(a, scope, functionsByName, shapesByName))
                        .ToList(),
                };
            case FieldAssignment field:
                return field with { Value = RewriteExpr(field.Value, scope, functionsByName, shapesByName) };
            case IndexedFieldAssignment indexed:
                return indexed with
                {
                    Segments = indexed.Segments
                        .Select(segment => segment.Index is null
                            ? segment
                            : segment with { Index = RewriteExpr(segment.Index, scope, functionsByName, shapesByName) })
                        .ToList(),
                    Value = RewriteExpr(indexed.Value, scope, functionsByName, shapesByName),
                };
            case SomeExpr some:
                return some with { Value = RewriteExpr(some.Value, scope, functionsByName, shapesByName) };
            case IfExpr ifExpr:
                return ifExpr with
                {
                    Condition = RewriteExpr(ifExpr.Condition, scope, functionsByName, shapesByName),
                    ThenBranch = RewriteExpr(ifExpr.ThenBranch, scope, functionsByName, shapesByName),
                    ElseBranch = RewriteExpr(ifExpr.ElseBranch, scope, functionsByName, shapesByName),
                };
            case MatchExpr match:
                return match with
                {
                    Subject = RewriteExpr(match.Subject, scope, functionsByName, shapesByName),
                    Arms = match.Arms
                        .Select(arm => arm with
                        {
                            Guard = arm.Guard is null ? null : RewriteExpr(arm.Guard, scope, functionsByName, shapesByName),
                            Body = RewriteExpr(arm.Body, scope, functionsByName, shapesByName),
                        })
                        .ToList(),
                };
            case TableExpr table:
                return table with
                {
                    Rows = table.Rows
                        .Select(row => row with
                        {
                            Patterns = row.Patterns.Select(p => RewriteExpr(p, scope, functionsByName, shapesByName)).ToList(),
                            Result = RewriteExpr(row.Result, scope, functionsByName, shapesByName),
                        })
                        .ToList(),
                };
            case ListExpr list:
                return list with { Elements = list.Elements.Select(e => RewriteExpr(e, scope, functionsByName, shapesByName)).ToList() };
            case ConstructExpr construct:
                return construct with
                {
                    Assignments = construct.Assignments
                        .Select(a => (FieldAssignment)RewriteExpr(a, scope, functionsByName, shapesByName))
                        .ToList(),
                };
            case LambdaExpr lambda:
            {
                var nestedScope = CopyScope(scope);
                nestedScope[lambda.Parameter] = UnknownLambdaParameterType;
                return lambda with { Body = RewriteExpr(lambda.Body, nestedScope, functionsByName, shapesByName) };
            }
            case RoundedDivisionExpr rounded:
                return rounded with
                {
                    Left = RewriteExpr(rounded.Left, scope, functionsByName, shapesByName),
                    Right = RewriteExpr(rounded.Right, scope, functionsByName, shapesByName),
                };
            default:
                return expr;
        }
    }

    private static bool TryRewriteUfcsCall(
        MemberAccessExpr memberAccess,
        List<AstNode> arguments,
        Dictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName,
        out AstNode rewritten)
    {
        rewritten = memberAccess;

        if (IntrinsicMemberCalls.IsReserved(memberAccess.MemberName))
            return false;

        if (!functionsByName.TryGetValue(memberAccess.MemberName, out var function) ||
            function.Params.Count == 0)
        {
            return false;
        }

        var receiverType = TryResolveExprType(memberAccess.Object, scope, functionsByName, shapesByName);
        if (receiverType is null || !TypeMatches(receiverType, function.Params[0].Type))
            return false;

        var rewrittenArguments = new List<AstNode>(arguments.Count + 1) { memberAccess.Object };
        rewrittenArguments.AddRange(arguments);
        rewritten = new CallExpr(new IdentifierExpr(function.Name, memberAccess.Location), rewrittenArguments, memberAccess.Location);
        return true;
    }

    private static TypeRef? TryResolveExprType(
        AstNode expr,
        IReadOnlyDictionary<string, TypeRef> scope,
        IReadOnlyDictionary<string, FunctionDecl> functionsByName,
        IReadOnlyDictionary<string, ShapeDecl> shapesByName)
    {
        switch (expr)
        {
            case IdentifierExpr id:
                return scope.TryGetValue(id.Name, out var type) ? type : null;
            case ConstructExpr construct:
                return construct.Type;
            case WithExpr withExpr:
                return TryResolveExprType(withExpr.Base, scope, functionsByName, shapesByName);
            case MemberAccessExpr member:
            {
                var objectType = TryResolveExprType(member.Object, scope, functionsByName, shapesByName);
                if (objectType is null || !shapesByName.TryGetValue(objectType.Name, out var shape))
                    return null;

                return shape.Fields.FirstOrDefault(f => f.Name == member.MemberName)?.Type;
            }
            case CallExpr call when call.Target is IdentifierExpr id && functionsByName.TryGetValue(id.Name, out var function):
                return function.ReturnType;
            case CallExpr call when call.Target is QualifiedIdentifierExpr qid:
            {
                // Qualified function call (e.g. Shared.Clamp(...)) parses to
                // CallExpr(QualifiedIdentifierExpr). Resolve via the joined
                // alias-qualified name first, then fall back to the bare name
                // for the common case where only the unqualified key is in
                // functionsByName.
                var qualifiedName = string.Join(".", qid.Parts);
                if (functionsByName.TryGetValue(qualifiedName, out var qFunction))
                    return qFunction.ReturnType;
                if (functionsByName.TryGetValue(qid.Parts[^1], out var lastPartFunction))
                    return lastPartFunction.ReturnType;
                return null;
            }
            case IfExpr ifExpr:
            {
                var thenType = TryResolveExprType(ifExpr.ThenBranch, scope, functionsByName, shapesByName);
                var elseType = TryResolveExprType(ifExpr.ElseBranch, scope, functionsByName, shapesByName);
                return thenType is not null && elseType is not null && TypeMatches(thenType, elseType)
                    ? thenType
                    : null;
            }
            default:
                return null;
        }
    }

    private static bool TypeMatches(TypeRef left, TypeRef right) =>
        TypeRef.StructurallyEquals(left, right);
}
