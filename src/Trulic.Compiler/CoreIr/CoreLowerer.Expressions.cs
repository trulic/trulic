using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.CoreIr;

internal sealed partial class CoreLowerer
{
    private CoreExpr LowerExpr(BoundExpr expression)
    {
        var origin = CoreOrigin.Of(expression);
        var type = expression.Type;
        switch (expression)
        {
            case BoundConversion conversion:
                return new CoreConversion(origin, type, LowerExpr(conversion.Operand), conversion.Conversion);
            case BoundLanding landing:
            {
                var aliases = landing.Aliases.Select(LandingAlias).ToImmutableArray();
                return new CoreLanding(
                    origin, type, LowerExpr(landing.Operand), aliases, FailureOf(aliases), landing.ContainerElements);
            }
            case BoundLiteral literal:
                return new CoreLiteral(origin, type, literal.Kind, literal.Value);
            case BoundIt it:
                return new CoreIt(origin, type, it.Applied);
            case BoundReference reference:
                return LowerReference(reference);
            case BoundPath path:
                return LowerPath(path);
            case BoundMemberAccess member:
                return LowerMemberAccess(member);
            case BoundBinary binary:
                return LowerBinary(binary);
            case BoundUnary unary:
            {
                var operand = LowerExpr(unary.Operand);
                return unary.Operator switch
                {
                    "-" => new CoreUnary(origin, type, CoreUnaryOperator.Negate, operand, ModeOf(type, operand.Type)),
                    "!" or "not" => new CoreUnary(origin, type, CoreUnaryOperator.Not, operand, CoreNumericMode.None),
                    _ => new CoreUnresolved(origin, type, $"unary operator `{unary.Operator}`", [operand]),
                };
            }
            case BoundCall call:
                return LowerCall(call);
            case BoundIndex index:
                return new CoreIndex(origin, type, LowerExpr(index.Collection), LowerExpr(index.Index));
            case BoundWith with:
                return LowerWith(with);
            case BoundMatch match:
                return LowerMatch(match);
            case BoundTable table:
                return LowerTable(table);
            case BoundRecord record:
                return LowerRecord(record);
            case BoundMap map:
                return new CoreMapLiteral(origin, type, [.. map.Entries.Select(entry =>
                    new CoreMapEntry(CoreOrigin.Of(entry), entry.Key is null ? Unresolved(entry, "map entry without a key") : LowerExpr(entry.Key), LowerExpr(entry.Value)))]);
            case BoundSome some:
                return new CoreSome(origin, type, LowerExpr(some.Value));
            case BoundNone:
                return new CoreNone(origin, type);
            case BoundConditional conditional:
                return new CoreConditional(
                    origin, type, LowerExpr(conditional.Condition), LowerExpr(conditional.Then), LowerExpr(conditional.Else));
            case BoundList list:
                return new CoreListLiteral(origin, type, [.. list.Elements.Select(LowerExpr)]);
            case BoundLambda lambda:
                return LowerLambda(lambda);
            case BoundRounded rounded:
                return new CoreRounding(
                    origin, type, LowerExpr(rounded.Operand), RoundingModeOf(rounded.Mode), rounded.DecimalPlaces,
                    rounded.Increment is null ? null : LowerExpr(rounded.Increment));
            case BoundBlock block:
                return LowerBlock(block);
            case BoundFieldInit init:
                return LowerExpr(init.Value);
            case BoundErrorExpr error:
                return new CoreUnresolved(origin, type, "syntax in a value position that is not a value", [.. error.Children.Select(LowerExpr)]);
            default:
                return Unresolved(expression, $"no core form for {expression.GetType().Name}");
        }
    }

    private static CoreUnresolved Unresolved(BoundNode node, string reason) =>
        new(CoreOrigin.Of(node), BoundModule.TypeOf(node), reason, []);

    private CoreExpr LowerReference(BoundReference reference)
    {
        var origin = CoreOrigin.Of(reference);
        var type = reference.Type;
        switch (reference)
        {
            case BoundParameterReference or BoundLocalReference or BoundBinderReference:
                return ResolveLocal(reference) is { } local
                    ? new CoreLocalRef(origin, type ?? local.Type, local)
                    : _scope.Capabilities.Contains(reference.Name)
                        ? new CoreCapabilityRef(origin, type, reference.Name)
                    // A record's check reads its fields as parameters of the check.
                    : reference is BoundParameterReference && _scope.Self is { } owner
                        ? new CoreMember(origin, type, owner(origin), reference.Name)
                        : new CoreUnresolved(origin, type, $"`{reference.Name}` names no local in scope", []);
            case BoundFieldReference field:
                return _scope.Self is { } self
                    ? new CoreMember(origin, type, self(origin), field.Name)
                    : ResolveLocal(field) is { } named
                        ? new CoreLocalRef(origin, type ?? named.Type, named)
                        : new CoreUnresolved(origin, type, $"field `{field.Name}` read outside a declaration", []);
            case BoundCapabilityReference capability:
                return new CoreCapabilityRef(origin, type, capability.Name);
            case BoundUnresolvedReference unresolved:
                return ResolveLocal(unresolved) is { } fallback
                    ? new CoreLocalRef(origin, type ?? fallback.Type, fallback)
                    : new CoreUnresolved(origin, type, $"`{unresolved.Name}` resolves to nothing", []);
            default:
                return reference.Symbol is { } symbol
                    ? LowerSymbol(origin, type, reference.Name, symbol)
                    : new CoreUnresolved(origin, type, $"`{reference.Name}` resolves to nothing", []);
        }
    }

    /// <summary>The local a name reads: by the declaration the binder resolves it to, else by the innermost frame that
    /// binds the name.</summary>
    private CoreLocal? ResolveLocal(BoundReference reference) => LocalOf(reference.Symbol, reference.Name);

    private CoreExpr LowerSymbol(CoreOrigin origin, BoundType? type, string name, BoundSymbol symbol) => symbol switch
    {
        BoundVariantSymbol variant when IsEnumOwner(variant.Owner) =>
            new CoreSymbolRef(origin, type, CoreSymbolKind.EnumMember, name, symbol),
        BoundVariantSymbol variant => new CoreCaseConstruct(origin, type ?? variant.Owner, variant.Owner, variant.Name, []),
        BoundDeclarationSymbol declaration => new CoreSymbolRef(
            origin, type, DeclaresFunction(declaration.Module, declaration.Name) ? CoreSymbolKind.Function : CoreSymbolKind.TypeName,
            name, symbol),
        BoundExampleSymbol => new CoreSymbolRef(origin, type, CoreSymbolKind.Example, name, symbol),
        BoundMemberSymbol => new CoreSymbolRef(origin, type, CoreSymbolKind.Member, name, symbol),
        BoundTransitionSymbol => new CoreSymbolRef(origin, type, CoreSymbolKind.Transition, name, symbol),
        BoundIntrinsicSymbol => new CoreSymbolRef(origin, type, CoreSymbolKind.Intrinsic, name, symbol),
        _ => new CoreUnresolved(origin, type, $"`{name}` names a {symbol.GetType().Name} in a value position", []),
    };

    private CoreExpr LowerPath(BoundPath path)
    {
        var origin = CoreOrigin.Of(path);
        if (IsValueSymbol(path.Head))
        {
            var head = path.Head switch
            {
                BoundFieldSymbol when path.Parts[0] == "self" && _scope.Self is { } self => self(origin),
                BoundFieldSymbol field when _scope.Self is { } self => (CoreExpr)new CoreMember(origin, null, self(origin), field.Name),
                BoundCapabilitySymbol capability => new CoreCapabilityRef(origin, null, capability.Name),
                _ => LocalOf(path.Head, path.Parts[0]) is { } local
                    ? new CoreLocalRef(origin, local.Type, local)
                    // A record's check reads its fields as parameters of the check.
                    : path.Head is BoundParameterSymbol && _scope.Self is { } owner
                        ? new CoreMember(origin, null, owner(origin), path.Parts[0])
                        : new CoreUnresolved(origin, null, $"`{path.Parts[0]}` names no local in scope", []),
            };
            var current = head;
            for (var i = 1; i < path.Parts.Length; i++)
            {
                var memberType = i == path.Parts.Length - 1
                    ? path.Type
                    : current.Type is { } owner ? _module.MemberTypeOf(owner, path.Parts[i]) : null;
                current = new CoreMember(origin, memberType, current, path.Parts[i]);
            }
            return current;
        }
        return path.Symbol is { } symbol
            ? LowerSymbol(origin, path.Type, path.Parts[path.Parts.Length - 1], symbol)
            : new CoreUnresolved(origin, path.Type, $"`{string.Join(".", path.Parts)}` resolves to nothing", []);
    }

    private static bool IsValueSymbol(BoundSymbol? symbol) => symbol is BoundParameterSymbol or BoundLocalSymbol
        or BoundLambdaParameterSymbol or BoundPatternBinderSymbol or BoundForallBinderSymbol or BoundFieldSymbol
        or BoundCapabilitySymbol;

    private CoreLocal? LocalOf(BoundSymbol? symbol, string name) =>
        _scope.ByDeclaration(symbol switch
        {
            BoundLocalSymbol local => local.Declaration,
            BoundLambdaParameterSymbol lambda => lambda.Lambda,
            BoundPatternBinderSymbol binder => binder.Binder,
            BoundForallBinderSymbol forall => forall.Binding,
            _ => null,
        }) ?? _scope.ByName(name);

    private CoreExpr LowerMemberAccess(BoundMemberAccess member)
    {
        var origin = CoreOrigin.Of(member);
        var receiver = HirBinder.Unwrap(member.Object);
        if (member.Symbol is { } symbol && receiver is BoundTypeNameReference or BoundPath { Head: BoundDeclarationSymbol })
            return LowerSymbol(origin, member.Type, member.Member, symbol);
        return new CoreMember(origin, member.Type, LowerExpr(member.Object), member.Member);
    }

    private CoreExpr LowerBinary(BoundBinary binary)
    {
        var origin = CoreOrigin.Of(binary);
        var left = LowerExpr(binary.Left);
        var right = LowerExpr(binary.Right);
        if (OperatorOf(binary.Operator) is not { } op)
            return new CoreUnresolved(origin, binary.Type, $"binary operator `{binary.Operator}`", [left, right]);
        var mode = op switch
        {
            CoreBinaryOperator.And or CoreBinaryOperator.Or => CoreNumericMode.None,
            CoreBinaryOperator.Add or CoreBinaryOperator.Subtract or CoreBinaryOperator.Multiply or CoreBinaryOperator.Divide =>
                ModeOf(binary.Type, null, ModeOf(left.Type, right.Type)),
            _ => ModeOf(left.Type, right.Type),
        };
        return new CoreBinary(origin, binary.Type, op, left, right, mode);
    }

    internal static CoreBinaryOperator? OperatorOf(string written) => written switch
    {
        "+" => CoreBinaryOperator.Add,
        "-" => CoreBinaryOperator.Subtract,
        "*" => CoreBinaryOperator.Multiply,
        "/" => CoreBinaryOperator.Divide,
        "==" => CoreBinaryOperator.Equal,
        "!=" => CoreBinaryOperator.NotEqual,
        "<" => CoreBinaryOperator.Less,
        "<=" => CoreBinaryOperator.LessOrEqual,
        ">" => CoreBinaryOperator.Greater,
        ">=" => CoreBinaryOperator.GreaterOrEqual,
        "&&" or "and" => CoreBinaryOperator.And,
        "||" or "or" => CoreBinaryOperator.Or,
        _ => null,
    };

    /// <summary>The exact arithmetic of an operation: the widest number mode its types name, after aliases.</summary>
    private CoreNumericMode ModeOf(BoundType? first, BoundType? second, CoreNumericMode operands = CoreNumericMode.None)
    {
        var mode = operands;
        foreach (var type in new[] { first, second })
        {
            var named = type is null ? null : (_analysis.ResolveBaseType(type)?.Base ?? type).Identity as BoundTypeIdentity.BuiltIn;
            var candidate = named?.Name switch
            {
                "Integer" => CoreNumericMode.Integer,
                "Decimal" => CoreNumericMode.Decimal,
                "Rational" => CoreNumericMode.Rational,
                _ => CoreNumericMode.None,
            };
            if (candidate > mode)
                mode = candidate;
        }
        return mode;
    }

    private static CoreRoundingMode RoundingModeOf(string written) => written switch
    {
        "HalfDown" => CoreRoundingMode.HalfDown,
        "HalfEven" => CoreRoundingMode.HalfEven,
        "Floor" => CoreRoundingMode.Floor,
        "Ceiling" => CoreRoundingMode.Ceiling,
        "Truncate" => CoreRoundingMode.Truncate,
        "Away" => CoreRoundingMode.Away,
        _ => CoreRoundingMode.HalfUp,
    };

    private CoreExpr LowerCall(BoundCall call)
    {
        var origin = CoreOrigin.Of(call);
        var type = call.Type;
        var form = call.IsReceiverCall ? CoreCallForm.Receiver : CoreCallForm.Direct;
        switch (call.Target)
        {
            case BoundVariantSymbol variant:
            {
                var fields = VariantFields(variant.Owner, variant.Name);
                return new CoreCaseConstruct(origin, type, variant.Owner, variant.Name, [.. call.AllArguments.Select((argument, i) =>
                {
                    var value = LowerExpr(argument);
                    return new CoreFieldValue(CoreOrigin.Of(argument), fields is not null && i < fields.Count ? fields[i].Name : null, value.Type, value);
                })]);
            }
            case BoundDeclarationSymbol declaration when AliasNamed(declaration) is { } alias:
            {
                var aliasRef = LandingAlias(new BoundLandingAlias(declaration.Module, declaration.Name));
                var handled = ReferenceEquals(_scope.HandlingSubject, call.Syntax);
                var argument = call.AllArguments.Length == 1
                    ? LowerExpr(call.AllArguments[0])
                    : new CoreUnresolved(origin, null, $"alias `{alias.Name}` built from {call.AllArguments.Length} values", [.. call.AllArguments.Select(LowerExpr)]);
                return new CoreAliasCreate(origin, type, aliasRef, argument, handled ? CoreCheckFailure.Handled : FailureOf([aliasRef]));
            }
            case BoundDeclarationSymbol declaration:
                return new CoreCall(origin, type, declaration, declaration.Name, [.. call.AllArguments.Select(LowerExpr)], form);
            case BoundIntrinsicSymbol intrinsic:
                return new CoreIntrinsicCall(origin, type, intrinsic.Name, call.ReceiverType, [.. call.AllArguments.Select(LowerExpr)], form);
            case BoundMemberSymbol member:
                return new CoreIntrinsicCall(origin, type, member.Name, member.Owner ?? call.ReceiverType, [.. call.AllArguments.Select(LowerExpr)], form);
            case BoundTransitionSymbol transition:
                return new CoreTransitionCall(origin, type, transition.Owner, transition.Name, [.. call.AllArguments.Select(LowerExpr)]);
            case BoundParameterSymbol or BoundLocalSymbol or BoundLambdaParameterSymbol or BoundPatternBinderSymbol or BoundForallBinderSymbol:
                return new CoreIndirectCall(origin, type, LowerExpr(call.Callee), [.. call.Arguments.Select(LowerExpr)]);
            case null when HirBinder.Unwrap(call.Callee) is BoundMemberAccess { Symbol: null } method:
            {
                // A built-in method of the receiver's type, such as `text.startsWith("x")`.
                var receiver = LowerExpr(method.Object);
                return new CoreIntrinsicCall(
                    origin, type, method.Member, call.ReceiverType ?? receiver.Type, [receiver, .. call.Arguments.Select(LowerExpr)],
                    CoreCallForm.Receiver);
            }
            default:
                return new CoreUnresolved(origin, type, "a call whose target resolves to nothing", [.. call.AllArguments.Select(LowerExpr)]);
        }
    }

    /// <summary>The alias <paramref name="declaration"/> names. A function of its module that shares the name owns
    /// the spelling, so the name then names no alias.</summary>
    private TypeAliasDecl? AliasNamed(BoundDeclarationSymbol declaration) =>
        DeclaresFunction(declaration.Module, declaration.Name)
            ? null
            : DeclarationNamed(declaration.Module, declaration.Name) as TypeAliasDecl;

    private bool DeclaresFunction(string module, string name) =>
        (_analysis.ModuleNamed(module) ?? (module == _analysis.Module.Name ? _analysis.Module : null))?.Declarations
            .Any(declaration => declaration is FunctionDecl function && function.Name == name) == true;

    private AstNode? DeclarationNamed(string module, string name) =>
        (_analysis.ModuleNamed(module) ?? (module == _analysis.Module.Name ? _analysis.Module : null))?.Declarations
            .FirstOrDefault(declaration => DeclaredName(declaration) == name);

    private static string? DeclaredName(AstNode declaration) => declaration switch
    {
        TypeAliasDecl alias => alias.Name,
        ShapeDecl shape => shape.Name,
        EntityDecl entity => entity.Name,
        UnionDecl union => union.Name,
        ErrorDecl error => error.Name,
        EnumDecl @enum => @enum.Name,
        FunctionDecl function => function.Name,
        _ => null,
    };

    /// <summary>The declared fields of a case of a union or an error, or null when the case is not found.</summary>
    private IReadOnlyList<FieldDecl>? VariantFields(BoundType? owner, string @case) =>
        (owner is null ? null : _analysis.ResolvedDeclarationOf(owner)?.Declaration) switch
        {
            UnionDecl union => union.Variants.FirstOrDefault(variant => variant.Name == @case)?.Fields,
            ErrorDecl error => error.Variants.FirstOrDefault(variant => variant.Name == @case)?.Fields,
            _ => null,
        };

    private bool IsEnumOwner(BoundType? owner) =>
        owner is not null && _analysis.ResolvedDeclarationOf(owner)?.Declaration is EnumDecl;

    private CoreExpr LowerRecord(BoundRecord record)
    {
        var origin = CoreOrigin.Of(record);
        var type = record.Type;
        if (record.Written.Type?.Identity is BoundTypeIdentity.Case @case)
        {
            var owner = _analysis.BindTypeIn(TypeRef.Simple(@case.UnionName), @case.ModuleName) ?? type;
            return new CoreCaseConstruct(origin, type, owner, @case.CaseName, [.. record.Fields.Select(field => LowerFieldValue(field, null))]);
        }
        if (type?.Identity is BoundTypeIdentity.Case typed)
        {
            var owner = _analysis.BindTypeIn(TypeRef.Simple(typed.UnionName), typed.ModuleName);
            return new CoreCaseConstruct(origin, type, owner, typed.CaseName, [.. record.Fields.Select(field => LowerFieldValue(field, null))]);
        }
        return new CoreRecord(origin, type, [.. record.Fields.Select(field => LowerFieldValue(field, type))], record.Bare, RecheckOf(type));
    }

    private CoreFieldValue LowerFieldValue(BoundFieldInit field, BoundType? owner)
    {
        var value = LowerExpr(field.Value);
        var name = field.Path.Length == 0 ? null : string.Join(".", field.Path);
        var fieldType = owner is not null && field.Path.Length == 1 ? _module.MemberTypeOf(owner, field.Path[0]) : null;
        return new CoreFieldValue(CoreOrigin.Of(field), name, fieldType ?? value.Type, value);
    }

    private CoreLambda LowerLambda(BoundLambda lambda)
    {
        using var frame = _scope.Push();
        var parameter = Declare(lambda.Parameter, lambda.ParameterType, CoreLocalKind.LambdaParameter, lambda.Syntax);
        _scope.LambdaDepth++;
        try
        {
            return new CoreLambda(CoreOrigin.Of(lambda), lambda.Type, parameter, LowerExpr(lambda.Body));
        }
        finally
        {
            _scope.LambdaDepth--;
        }
    }

    private CoreBlock LowerBlock(BoundBlock block)
    {
        using var frame = _scope.Push();
        var statements = block.Statements.Select(LowerStatement).ToImmutableArray();
        return new CoreBlock(CoreOrigin.Of(block), block.Type, statements, block.Result is null ? null : LowerExpr(block.Result));
    }

    private CoreStmt LowerStatement(BoundStmt statement)
    {
        var origin = CoreOrigin.Of(statement);
        switch (statement)
        {
            case BoundLet let:
            {
                var value = LowerExpr(let.Value);
                var local = Declare(let.Name, let.Type ?? value.Type, CoreLocalKind.Let, let.Syntax);
                return new CoreLet(origin, local, value);
            }
            case BoundReturn @return:
                return new CoreReturn(origin, LowerExpr(@return.Value));
            case BoundReject reject:
                return new CoreReject(origin, LowerExpr(reject.Error));
            case BoundEmit emit:
                return new CoreEmit(origin, LowerExpr(emit.Event));
            case BoundIf @if:
                return new CoreIf(origin, LowerExpr(@if.Condition), LowerBlock(@if.Then), @if.Else is null ? null : LowerBlock(@if.Else));
            case BoundExpressionStatement expression:
                return new CoreExprStatement(origin, LowerExpr(expression.Expression));
            default:
                return new CoreExprStatement(origin, Unresolved(statement, $"no core form for {statement.GetType().Name}"));
        }
    }
}
