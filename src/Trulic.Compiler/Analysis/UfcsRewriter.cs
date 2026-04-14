using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Analysis;

internal static class UfcsRewriter
{
    private static readonly TypeRef UnknownLambdaParameterType = TypeRef.Simple("UnknownLambdaParam");

    public static ModuleDecl RewriteModule(ModuleDecl module)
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
        if (decl is not FunctionDecl func || func.Body is null)
            return decl;

        var scope = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        foreach (var param in func.Params)
            scope[param.Name] = param.Type;

        return func with
        {
            Body = RewriteBlock(func.Body, scope, functionsByName, shapesByName),
        };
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
                    ThenBlock = RewriteBlock(ifs.ThenBlock, new Dictionary<string, TypeRef>(scope, StringComparer.Ordinal), functionsByName, shapesByName),
                    ElseBlock = ifs.ElseBlock is null
                        ? null
                        : RewriteBlock(ifs.ElseBlock, new Dictionary<string, TypeRef>(scope, StringComparer.Ordinal), functionsByName, shapesByName),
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
                var nestedScope = new Dictionary<string, TypeRef>(scope, StringComparer.Ordinal);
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

        if (ExpressionEmitter.IsReservedMemberCallName(memberAccess.MemberName))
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

    private static bool TypeMatches(TypeRef left, TypeRef right)
    {
        if (!string.Equals(left.Name, right.Name, StringComparison.Ordinal) ||
            left.TypeArgs.Count != right.TypeArgs.Count)
        {
            return false;
        }

        for (var i = 0; i < left.TypeArgs.Count; i++)
        {
            if (!TypeMatches(left.TypeArgs[i], right.TypeArgs[i]))
                return false;
        }

        return true;
    }
}
