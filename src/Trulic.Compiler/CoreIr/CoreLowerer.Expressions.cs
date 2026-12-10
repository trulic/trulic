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
            case BoundPresentRead read:
            {
                var option = LowerExpr(read.Operand);
                return new CoreOptionValue(origin, type, option with { Type = read.OptionType });
            }
            case BoundLiteral literal:
                return new CoreLiteral(origin, type, literal.Kind, literal.Value);
            case BoundIt it:
                return new CoreIt(origin, type ?? (it.Applied is null ? _scope.Subject : null), it.Applied);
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
                    ? LowerSymbol(origin, type, reference.Name, symbol, reference.Syntax)
                    : new CoreUnresolved(origin, type, $"`{reference.Name}` resolves to nothing", []);
        }
    }

    /// <summary>The local a name reads: by the declaration the binder resolves it to, else by the innermost frame that
    /// binds the name.</summary>
    private CoreLocal? ResolveLocal(BoundReference reference) => LocalOf(reference.Symbol, reference.Name);

    private CoreExpr LowerSymbol(CoreOrigin origin, BoundType? type, string name, BoundSymbol symbol, AstNode? written = null) => symbol switch
    {
        BoundVariantSymbol variant when IsEnumOwner(variant.Owner) =>
            new CoreSymbolRef(origin, type, CoreSymbolKind.EnumMember, name, symbol),
        BoundVariantSymbol variant when AliasOwnerOf(variant, written) is { } alias =>
            new CoreCaseConstruct(origin, type ?? variant.Owner, alias, variant.Name, []),
        BoundVariantSymbol variant => new CoreCaseConstruct(origin, type ?? variant.Owner, variant.Owner, variant.Name, []),
        BoundDeclarationSymbol declaration => new CoreSymbolRef(
            origin, type, VisibleFunction(declaration.Module, declaration.Name) ? CoreSymbolKind.Function : CoreSymbolKind.TypeName,
            name, symbol),
        BoundExampleSymbol => new CoreSymbolRef(origin, type, CoreSymbolKind.Example, name, symbol),
        BoundMemberSymbol => new CoreSymbolRef(origin, type, CoreSymbolKind.Member, name, symbol),
        BoundTransitionSymbol => new CoreSymbolRef(origin, type, CoreSymbolKind.Transition, name, symbol),
        BoundIntrinsicSymbol => new CoreSymbolRef(origin, type, CoreSymbolKind.Intrinsic, name, symbol),
        _ => new CoreUnresolved(origin, type, $"`{name}` names a {symbol.GetType().Name} in a value position", []),
    };

    /// <summary>The owner the written name of a rejection kind qualifies it by, when the typing pass types the kind as a
    /// case of the built-in <c>ValidationError</c>: the error that declares it, such as <c>Bad.Worse</c> a check
    /// rejects with, or the alias whose checks reject with it, such as <c>Code.Low</c>.</summary>
    private BoundType? AliasOwnerOf(BoundVariantSymbol variant, AstNode? written)
    {
        var parts = written switch
        {
            QualifiedIdentifierExpr qualified => qualified.Parts,
            _ => null,
        };
        if (parts is not { Count: >= 2 }
            || variant.Owner.Identity is not BoundTypeIdentity.BuiltIn { Name: "ValidationError" })
            return null;
        var owner = parts[parts.Count - 2];
        var domain = _analysis.RejectionDomains.DomainOf(owner) is { } declared && declared.Declares(variant.Name)
            ? declared
            : _analysis.RejectionDomains.AliasRejectionsOf(owner) is { } alias && alias.Declares(variant.Name) ? alias : null;
        return domain is null
            ? null
            : _analysis.BindTypeIn(TypeRef.Simple(domain.Name), domain.DeclaringModule ?? _analysis.Module.Name);
    }

    private CoreExpr LowerPath(BoundPath path)
    {
        var origin = CoreOrigin.Of(path);
        if (IsValueSymbol(path.Head))
        {
            var written = path.Syntax as QualifiedIdentifierExpr;
            BoundType? PrefixType(int parts, CoreExpr? owner) =>
                (written is null ? null : _module.PathPrefixTypeOf(written, parts))
                ?? (owner?.Type is { } ownerType ? _module.MemberTypeOf(ownerType, path.Parts[parts - 1]) : null);
            var head = path.Head switch
            {
                BoundFieldSymbol when path.Parts[0] == "self" && _scope.Self is { } self => self(origin),
                BoundFieldSymbol field when _scope.Self is { } self => FieldOf(origin, self(origin), field.Name, null),
                BoundCapabilitySymbol capability => new CoreCapabilityRef(origin, PrefixType(1, null), capability.Name),
                _ => LocalOf(path.Head, path.Parts[0]) is { } local
                    ? new CoreLocalRef(origin, local.Type ?? PrefixType(1, null), local)
                    // A record's check reads its fields as parameters of the check.
                    : path.Head is BoundParameterSymbol && _scope.Self is { } owner
                        ? FieldOf(origin, owner(origin), path.Parts[0], null)
                        : new CoreUnresolved(origin, null, $"`{path.Parts[0]}` names no local in scope", []),
            };
            var guarded = GuardedSegments(path);
            var current = Present(head, PrefixType(1, null), guarded.Contains(1));
            for (var i = 1; i < path.Parts.Length; i++)
            {
                var last = i == path.Parts.Length - 1;
                var declared = current.Type is { } owner ? _module.MemberTypeOf(owner, path.Parts[i]) : null;
                current = MemberRead(origin, last ? path.Type : declared ?? PrefixType(i + 1, current), current, path.Parts[i]);
                if (!last)
                    current = Present(current, PrefixType(i + 1, null), guarded.Contains(i + 1));
            }
            return current;
        }
        // A member of a case, such as `Code.Low.Message`, reads the case its prefix names.
        if (path.Symbol is BoundMemberSymbol && path.Syntax is QualifiedIdentifierExpr dotted && path.Parts.Length >= 3)
        {
            var member = path.Parts[path.Parts.Length - 1];
            if (_analysis.Typed.PathPrefixCaseOf(dotted.Location) is { } prefix && prefix.Parts == path.Parts.Length - 1)
            {
                var named = new QualifiedIdentifierExpr([.. dotted.Parts.Take(prefix.Parts)], dotted.Location);
                var @case = LowerSymbol(origin, null, prefix.Case.Name, new BoundVariantSymbol(prefix.Case.Owner, prefix.Case.Name), named);
                return new CoreMember(origin, path.Type, @case, member);
            }
            // A field of an example, such as `Subject.Sample.Items` or `D.Subject.Sample.Items` through an import's
            // alias, reads the example its root names, then each field after the root.
            if (path.Symbol is BoundMemberSymbol { ExampleOwner: { } exampleOwner })
            {
                var root = _analysis.ExampleRoot(path.Parts)?.Length ?? 2;
                var example = path.Parts[root - 1];
                CoreExpr current = new CoreSymbolRef(
                    origin, exampleOwner, CoreSymbolKind.Example, example, new BoundExampleSymbol(exampleOwner, example));
                for (var i = root; i < path.Parts.Length; i++)
                {
                    var last = i == path.Parts.Length - 1;
                    var declared = current.Type is { } holder ? _module.MemberTypeOf(holder, path.Parts[i]) : null;
                    current = MemberRead(origin, last ? path.Type ?? declared : declared, current, path.Parts[i]);
                }
                return current;
            }
            var kind = path.Parts[path.Parts.Length - 2];
            if (_analysis.RejectionDomains.AliasRejectionsOf(path.Parts[path.Parts.Length - 3]) is { } domain && domain.Declares(kind)
                && _analysis.BindTypeIn(TypeRef.Simple(domain.Name), domain.DeclaringModule ?? _analysis.Module.Name) is { } alias)
                return new CoreMember(origin, path.Type, new CoreCaseConstruct(origin, null, alias, domain.CaseName(kind), []), member);
        }
        return path.Symbol is { } symbol
            ? LowerSymbol(origin, path.Type, path.Parts[path.Parts.Length - 1], symbol, path.Syntax)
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
        return MemberRead(origin, member.Type, LowerExpr(member.Object), member.Member);
    }

    /// <summary>The value <paramref name="option"/> holds when a presence test narrows it to <paramref name="narrowed"/>,
    /// the type the typed IR gives that part of a dotted name; any other value as it is.</summary>
    private static CoreExpr Present(CoreExpr option, BoundType? narrowed, bool guarded) =>
        option.Type is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] }
        && (guarded || narrowed is not null && ModuleAnalysis.SameType(payload, narrowed))
            ? new CoreOptionValue(option.Origin, payload, option)
            : option;

    private Dictionary<SourceLocation, GuardedPaths.Expansion>? _guarded;

    /// <summary>The number of leading parts of each prefix of <paramref name="path"/> that names an option a presence
    /// test proves holds a value, such as <c>N</c> in <c>N != None &amp;&amp; N.Length &gt; 0</c>.</summary>
    private HashSet<int> GuardedSegments(BoundPath path) => GuardedSegments(path.Location, path.Parts.Length);

    private HashSet<int> GuardedSegments(SourceLocation location, int parts)
    {
        _guarded ??= GuardedPaths.Typed(
            _analysis.Module, _analysis,
            GuardedPaths.FindCandidates(_analysis.Module, _analysis.BuiltOver.Count > 0 ? _analysis.BuiltOver : [_analysis.Module]));
        return _guarded.TryGetValue(location, out var expansion) && expansion.PartCount == parts
            ? [.. expansion.At.Select((at, inserted) => at - inserted)]
            : [];
    }

    /// <summary>The arguments of a receiver call written as one dotted name, its receiver read through the value it
    /// holds when a presence test proves the receiver, an option, holds one.</summary>
    private ImmutableArray<CoreExpr> PresentReceiver(BoundCall call, ImmutableArray<CoreExpr> arguments) =>
        call.Receiver is not null && arguments.Length > 0
        && call.Syntax is CallExpr { Target: QualifiedIdentifierExpr dotted }
        && arguments[0] is { Type: { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] } } receiver
        && receiver is not CoreOptionValue
        && GuardedSegments(dotted.Location, dotted.Parts.Count).Contains(dotted.Parts.Count - 1)
            ? arguments.SetItem(0, new CoreOptionValue(receiver.Origin, payload, receiver))
            : arguments;

    /// <summary>A field of the value <paramref name="owner"/> names, typed as the field.</summary>
    private CoreMember FieldOf(CoreOrigin origin, CoreExpr owner, string field, BoundType? type) =>
        new(origin, type ?? (owner.Type is { } ownerType ? _module.MemberTypeOf(ownerType, field) : null), owner, field);

    /// <summary>The read of <paramref name="member"/> on <paramref name="receiver"/>: a field of a declared type, read
    /// through the aliases the receiver's type adds; the <c>Value</c> of an alias; or a built-in operation of the base
    /// type, such as <c>Length</c> of a text or <c>Year</c> of a date.</summary>
    private CoreExpr MemberRead(CoreOrigin origin, BoundType? type, CoreExpr receiver, string member)
    {
        if (BuiltInRead(origin, type, receiver, member) is { } builtIn)
            return builtIn;
        return receiver.Type is { } owner && _analysis.DeclaresMember(owner, member) && _analysis.ResolveBaseType(owner) is { } resolved
            ? new CoreMember(origin, type, ToBase(receiver, resolved), member)
            : new CoreMember(origin, type, receiver, member);
    }

    /// <summary>The read of <paramref name="member"/> as a built-in operation of the base type of
    /// <paramref name="receiver"/>, or null when the member is a field or the <c>Value</c> of an alias.</summary>
    private CoreIntrinsicCall? BuiltInRead(CoreOrigin origin, BoundType? type, CoreExpr receiver, string member)
    {
        if (receiver.Type is not { } owner || _analysis.ResolveBaseType(owner) is not { } resolved
            || resolved.Base.Identity is not BoundTypeIdentity.BuiltIn
            || (resolved.AliasHops > 0 && member == "Value")
            || _analysis.DeclaresMember(owner, member))
            return null;
        return new CoreIntrinsicCall(
            origin, type ?? ScalarMemberPatterns.MemberTypeOf(resolved.Base, member, origin.Location, _analysis), member, resolved.Base,
            [IntrinsicReceiver(receiver, resolved, member, 0)], CoreCallForm.Property);
    }

    /// <summary><paramref name="value"/> past the alias layers of its type, down to <paramref name="resolved"/>'s base.</summary>
    private static CoreExpr ToBase(CoreExpr value, ResolvedBoundType resolved) =>
        resolved.AliasHops > 0
            ? new CoreConversion(value.Origin, resolved.Base, value, new BoundConversionKind.ToBase(resolved.AliasHops))
            : value;

    private CoreExpr LowerBinary(BoundBinary binary)
    {
        var origin = CoreOrigin.Of(binary);
        var left = LowerExpr(binary.Left);
        var right = LowerExpr(binary.Right);
        if (OperatorOf(binary.Operator) is not { } op)
            return new CoreUnresolved(origin, binary.Type, $"binary operator `{binary.Operator}`", [left, right]);
        if (op is CoreBinaryOperator.Equal or CoreBinaryOperator.NotEqual or CoreBinaryOperator.Less
            or CoreBinaryOperator.LessOrEqual or CoreBinaryOperator.Greater or CoreBinaryOperator.GreaterOrEqual)
            (left, right) = (Compared(left, right), Compared(right, left));
        var mode = op switch
        {
            CoreBinaryOperator.And or CoreBinaryOperator.Or => CoreNumericMode.None,
            CoreBinaryOperator.Add or CoreBinaryOperator.Subtract or CoreBinaryOperator.Multiply or CoreBinaryOperator.Divide =>
                ModeOf(binary.Type, null, ModeOf(left.Type, right.Type)),
            _ => ModeOf(left.Type, right.Type),
        };
        return new CoreBinary(origin, binary.Type, op, left, right, mode);
    }

    /// <summary>A number literal compared with a wider number, typed as that number; any other operand as it is.</summary>
    private static CoreExpr Compared(CoreExpr operand, CoreExpr other) => operand switch
    {
        CoreLiteral literal when WidenedTo(literal.Type, other.Type) is { } wider => literal with { Type = wider },
        CoreUnary { Operator: CoreUnaryOperator.Negate, Operand: CoreLiteral literal } negated
            when WidenedTo(literal.Type, other.Type) is { } wider =>
            negated with { Type = wider, Operand = literal with { Type = wider }, Mode = ModeOfNumber(wider) },
        _ => operand,
    };

    private static BoundType? WidenedTo(BoundType? own, BoundType? other) =>
        own?.Identity is BoundTypeIdentity.BuiltIn { Name: var from } && other?.Identity is BoundTypeIdentity.BuiltIn { Name: var to }
        && ModeOfNumber(own) is var narrow and not CoreNumericMode.None && ModeOfNumber(other) > narrow
        && from != to
            ? other
            : null;

    private static CoreNumericMode ModeOfNumber(BoundType type) => type.Identity switch
    {
        BoundTypeIdentity.BuiltIn { Name: "Integer" } => CoreNumericMode.Integer,
        BoundTypeIdentity.BuiltIn { Name: "Decimal" } => CoreNumericMode.Decimal,
        BoundTypeIdentity.BuiltIn { Name: "Rational" } => CoreNumericMode.Rational,
        _ => CoreNumericMode.None,
    };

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
                var owner = AliasOwnerOf(variant, HirBinder.Unwrap(call.Callee).Syntax) ?? variant.Owner;
                var fields = VariantFields(owner, variant.Name);
                return new CoreCaseConstruct(origin, type, owner, variant.Name, [.. call.AllArguments.Select((argument, i) =>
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
                return new CoreCall(origin, type, declaration, declaration.Name, PresentReceiver(call, [.. call.AllArguments.Select(LowerExpr)]), form)
                {
                    Callee = CalleeOf(declaration),
                };
            case BoundIntrinsicSymbol intrinsic:
                return Intrinsic(call, intrinsic.Name, call.ReceiverType, PresentReceiver(call, [.. call.AllArguments.Select(LowerExpr)]), form);
            case BoundMemberSymbol member:
                return Intrinsic(call, member.Name, member.Owner ?? call.ReceiverType, PresentReceiver(call, [.. call.AllArguments.Select(LowerExpr)]), form);
            case BoundTransitionSymbol transition:
                return new CoreTransitionCall(origin, type, transition.Owner, transition.Name, [.. call.AllArguments.Select(LowerExpr)]);
            case BoundParameterSymbol or BoundLocalSymbol or BoundLambdaParameterSymbol or BoundPatternBinderSymbol or BoundForallBinderSymbol:
                return new CoreIndirectCall(origin, type, LowerExpr(call.Callee), [.. call.Arguments.Select(LowerExpr)]);
            case null when HirBinder.Unwrap(call.Callee) is BoundMemberAccess { Symbol: null } method:
            {
                // A built-in method of the receiver's type, such as `text.startsWith("x")`.
                var receiver = LowerExpr(method.Object);
                return Intrinsic(
                    call, method.Member, call.ReceiverType ?? receiver.Type, [receiver, .. call.Arguments.Select(LowerExpr)],
                    CoreCallForm.Receiver);
            }
            default:
                return new CoreUnresolved(origin, type, "a call whose target resolves to nothing", [.. call.AllArguments.Select(LowerExpr)]);
        }
    }

    /// <summary>A call of a built-in operation. A receiver leaves the alias layers its type adds, and the operation says
    /// what it can reject with.</summary>
    private CoreIntrinsicCall Intrinsic(
        BoundCall call, string name, BoundType? owner, ImmutableArray<CoreExpr> arguments, CoreCallForm form)
    {
        if (form == CoreCallForm.Receiver && arguments.Length > 0
            && arguments[0].Type is { } receiverType && _analysis.ResolveBaseType(receiverType) is { } resolved)
        {
            arguments = arguments.SetItem(0, IntrinsicReceiver(arguments[0], resolved, name, call.Arguments.Length));
            owner = resolved.Base;
        }
        return new CoreIntrinsicCall(CoreOrigin.Of(call), call.Type, name, owner, arguments, form)
        {
            Rejection = form == CoreCallForm.Receiver ? TemporalRejection(call, owner, name) : null,
        };
    }

    /// <summary>The receiver of the built-in operation <paramref name="name"/> past the alias layers of its type, and,
    /// for an operation over the elements of a list of aliases, past the alias layers of each element.</summary>
    private CoreExpr IntrinsicReceiver(CoreExpr receiver, ResolvedBoundType resolved, string name, int arity)
    {
        var unwrapped = ToBase(receiver, resolved);
        if (IntrinsicCallSignatures.Named(name).FirstOrDefault(signature => signature.Arity == arity) is not { } signature
            || IntrinsicCallSignatures.ResolveReceiver(signature, resolved.Declared, _analysis) is not
                { ElementAliasHops: > 0, Element: { } element }
            || _analysis.ResolveBaseType(element) is not { } elementBase)
            return unwrapped;
        var contents = _analysis.BuiltInType("List", [elementBase.Base], receiver.Origin.Location);
        return new CoreConversion(receiver.Origin, contents, unwrapped, new BoundConversionKind.Contents());
    }

    /// <summary>What a temporal operation of <paramref name="owner"/> can reject with at <paramref name="call"/>: nothing
    /// when its argument rules every kind out, else the kinds, taken by a <c>match</c> over the call or by the caller.</summary>
    private CoreIntrinsicRejection? TemporalRejection(BoundCall call, BoundType? owner, string name)
    {
        if (owner?.Identity is not BoundTypeIdentity.BuiltIn { Name: var receiver }
            || TemporalMembers.Of(receiver, name) is not { Rejects: { } error } member
            || member.Arity != call.Arguments.Length
            || call.Syntax is not CallExpr written)
            return null;
        var failure = TemporalRejectionSites.RulesOut(member, written, _analysis.Typed) ? CoreCheckFailure.None
            : ReferenceEquals(_scope.HandlingSubject, call.Syntax) ? CoreCheckFailure.Handled
            : _scope.Channels is not null && _scope.LambdaDepth == 0 ? CoreCheckFailure.RejectsToCaller
            : CoreCheckFailure.Throws;
        return new CoreIntrinsicRejection(error, failure);
    }

    /// <summary>What the function <paramref name="target"/> names takes and answers.</summary>
    private CoreCallee? CalleeOf(BoundDeclarationSymbol target)
    {
        if (ModuleOf(target.Module) is not { } module
            || module.Declarations.OfType<FunctionDecl>().FirstOrDefault(function => function.Name == target.Name) is not { } function)
            return null;
        var channels = RejectionChannels.Of(function, DomainsOf(module));
        var rejects = channels.Groups
            .Select(group => _analysis.BindTypeIn(TypeRef.Simple(group.Name), group.DeclaringModule ?? module.Name))
            .OfType<BoundType>()
            .ToImmutableArray();
        return new CoreCallee(
            function.Kind, [.. function.Capabilities], rejects, [.. channels.Kinds.Select(kind => kind.Spelling)],
            EmitsOf(module).ContainsKey(function.Name));
    }

    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _emits = new(StringComparer.Ordinal);

    private readonly Dictionary<string, VariantDomainIndex> _domains = new(StringComparer.Ordinal);

    /// <summary>The unions and errors visible in <paramref name="module"/>, which its rejection channels resolve in.</summary>
    private VariantDomainIndex DomainsOf(ModuleDecl module)
    {
        if (module.Name == _analysis.Module.Name)
            return _analysis.RejectionDomains;
        if (!_domains.TryGetValue(module.Name, out var domains))
            _domains[module.Name] = domains = VariantDomains.BuildIndex(module, _analysis.BuiltOver.Count > 0 ? _analysis.BuiltOver : [module]);
        return domains;
    }

    /// <summary>The functions of <paramref name="module"/> that emit events.</summary>
    private IReadOnlyDictionary<string, string> EmitsOf(ModuleDecl module)
    {
        if (!_emits.TryGetValue(module.Name, out var emits))
            _emits[module.Name] = emits = IntentInferrer.InferEmits(module, _analysis.BuiltOver.Count > 0 ? _analysis.BuiltOver : [module]);
        return emits;
    }

    /// <summary>The alias <paramref name="declaration"/> names. A visible function of its module that shares the name
    /// owns the spelling, so the name then names no alias.</summary>
    private TypeAliasDecl? AliasNamed(BoundDeclarationSymbol declaration) =>
        VisibleFunction(declaration.Module, declaration.Name)
            ? null
            : TypeAliasIn(declaration.Module, declaration.Name) is { } alias
              && (declaration.Module == _analysis.Module.Name || alias.Visibility.IsImportable())
                ? alias
                : null;

    private TypeAliasDecl? TypeAliasIn(string module, string name) =>
        (_analysis.ModuleNamed(module) ?? (module == _analysis.Module.Name ? _analysis.Module : null))?.Declarations
            .OfType<TypeAliasDecl>()
            .FirstOrDefault(alias => alias.Name == name);

    private bool VisibleFunction(string module, string name) =>
        (_analysis.ModuleNamed(module) ?? (module == _analysis.Module.Name ? _analysis.Module : null))?.Declarations
            .Any(declaration => declaration is FunctionDecl function
                && function.Name == name
                && (module == _analysis.Module.Name || function.Visibility.IsImportable())) == true;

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
        if (record.Written.Syntax is TypeRef writtenType && WrittenCase(writtenType, type) is { } written)
            return new CoreCaseConstruct(origin, type, written.Owner, written.Case, [.. record.Fields.Select(field => LowerFieldValue(field, null))]);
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

    /// <summary>The union and the case a construction written as <c>Union.Case { … }</c> names, or null when the
    /// written name names no case.</summary>
    /// <remarks>A name the analysis types as no declaration of its own, such as a bare case name a transition targets
    /// or a case of an owner its import qualifies, names a case of <paramref name="slot"/>, the union the value
    /// fills.</remarks>
    private (BoundType Owner, string Case)? WrittenCase(TypeRef written, BoundType? slot)
    {
        var dot = written.Name.LastIndexOf('.');
        var caseName = dot < 0 ? written.Name : written.Name.Substring(dot + 1);
        BoundType? union = null;
        if (dot > 0)
        {
            var owner = written.Name.Substring(0, dot);
            if (owner.EndsWith(".Variants", StringComparison.Ordinal))
                owner = owner.Substring(0, owner.Length - ".Variants".Length);
            union = _analysis.BindType(new TypeRef(owner, written.TypeArgs, written.Location));
        }
        if (union is null && slot is not null && _analysis.BindType(written) is null)
            union = slot;
        if (union is null
            || _analysis.ResolveBaseType(union)?.Base is not { } resolved
            || _analysis.VariantDomainOf(resolved, _analysis.VariantInjectionScope()) is not { } domain
            || !domain.Declares(caseName))
            return null;
        return (resolved, domain.CaseName(caseName));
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
        var result = block.Result is null ? null : LowerExpr(block.Result);
        return new CoreBlock(CoreOrigin.Of(block), block.Type ?? result?.Type, statements, result);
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
