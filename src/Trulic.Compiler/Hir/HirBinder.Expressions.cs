using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Hir;

internal sealed partial class HirBinder
{
    /// <summary>The node under any <see cref="BoundLanding"/> and <see cref="BoundConversion"/> wrapped around it.</summary>
    internal static BoundExpr Unwrap(BoundExpr expression) => expression switch
    {
        BoundLanding landing => Unwrap(landing.Operand),
        BoundConversion conversion => Unwrap(conversion.Operand),
        BoundPresentRead read => Unwrap(read.Operand),
        _ => expression,
    };

    private BoundExpr BindExpr(AstNode node)
    {
        var bound = _bySyntax.TryGetValue(node, out var known) && known is BoundExpr expression
            ? expression
            : Register(BindCore(node));
        return Wrap(node, bound);
    }

    /// <summary>Makes the slot a value fills explicit: the conversion it takes, then the aliases it lands in.</summary>
    private BoundExpr Wrap(AstNode node, BoundExpr bound)
    {
        var wrapped = bound;
        if (_facts.Unwraps(node) && bound.Type is { } payload)
            wrapped = new BoundPresentRead(node, payload, bound, _analysis.BuiltInType("Option", [payload], node.Location));
        if (_facts.HasConversionEntry(node) && ConversionOf(_facts.ConversionAt(node)) is { } conversion)
            wrapped = new BoundConversion(node, _facts.SlotAt(node) ?? bound.Type, wrapped, conversion);
        var elementLandings = LandingSites.StoredContainerLandingsAt(node, _analysis);
        var landings = LandingSites.ConversionLandingsAt(node, _analysis);
        if (wrapped is not (BoundConversion or BoundLanding) && elementLandings.Count == 0 && landings.Count == 0
            && (_facts.SlotAt(node) ?? _facts.MisfitSlotAt(node)) is { } slot && wrapped.Type is { } own && !ModuleAnalysis.SameType(own, slot)
            && ConversionLattice.IsStoredContainer(own, _analysis) && ConversionLattice.IsStoredContainer(slot, _analysis))
            wrapped = new BoundConversion(node, slot, wrapped, new BoundConversionKind.Contents());
        if (elementLandings.Count > 0)
            wrapped = new BoundLanding(
                node, _facts.SlotAt(node) ?? _facts.MisfitSlotAt(node) ?? wrapped.Type, wrapped,
                [.. elementLandings.Select(landing => new BoundLandingAlias(landing.Declaring.Name, landing.Alias.Name))],
                ContainerElements: true);
        if (landings.Count > 0 && wrapped is not (BoundConversion or BoundLanding))
            wrapped = ContentsBeforeAlias(node, wrapped);
        if (landings.Count > 0)
            wrapped = new BoundLanding(
                node, _facts.SlotAt(node) ?? _facts.MisfitSlotAt(node) ?? wrapped.Type, wrapped,
                [.. landings.Select(landing => new BoundLandingAlias(landing.Declaring.Name, landing.Alias.Name))]);
        if (!ReferenceEquals(wrapped, bound) && !_slotted.ContainsKey(node))
            _slotted[node] = wrapped;
        return wrapped;
    }

    /// <summary><paramref name="operand"/> at the base of the checked alias it lands in, when the operand is a stored
    /// container whose element types are narrower than the base's, such as a <c>List&lt;Integer&gt;</c> that lands in
    /// an alias over <c>List&lt;Decimal&gt;</c>. The contents convert first, so the alias wraps, and its checks read,
    /// values of its own element type. The operand may be an alias over its own container. An operand of the slot's
    /// own type, as a literal the typing gives the alias's type is, does not convert.</summary>
    private BoundExpr ContentsBeforeAlias(AstNode node, BoundExpr operand) =>
        (_facts.SlotAt(node) ?? _facts.MisfitSlotAt(node)) is { } slot
        && _analysis.ResolveBaseType(slot) is { AliasHops: > 0, Base: var @base }
        && operand.Type is { } own && !ModuleAnalysis.SameType(own, slot)
        && _analysis.ResolveBaseType(own) is { Base: var ownBase } && !ModuleAnalysis.SameType(ownBase, @base)
        && ConversionLattice.IsStoredContainer(own, _analysis) && ConversionLattice.IsStoredContainer(@base, _analysis)
            ? new BoundConversion(node, @base, operand, new BoundConversionKind.Contents())
            : operand;

    private static BoundConversionKind? ConversionOf(Conversion conversion) => conversion switch
    {
        Analysis.Binding.Conversion.Widen widen => new BoundConversionKind.Widen(widen.From, widen.To),
        Analysis.Binding.Conversion.ToBase toBase => new BoundConversionKind.ToBase(toBase.Hops),
        Analysis.Binding.Conversion.ToAlias toAlias => new BoundConversionKind.ToAlias(toAlias.Hops),
        Analysis.Binding.Conversion.ToTrait toTrait => new BoundConversionKind.ToTrait(toTrait.Trait),
        Analysis.Binding.Conversion.ToCase toCase => new BoundConversionKind.ToCase(toCase.Union, toCase.Case),
        Analysis.Binding.Conversion.Path path when ConversionOf(path.First) is { } first && ConversionOf(path.Then) is { } then =>
            new BoundConversionKind.Path(first, then),
        Analysis.Binding.Conversion.Path path => ConversionOf(path.First) ?? ConversionOf(path.Then),
        _ => null,
    };

    private BoundType? TypeOf(AstNode node) => _facts.TypeOf(node);

    private BoundSymbol? SymbolOf(AstNode node) => InContext(SymbolFrom(_facts.SymbolOf(node)), node);

    private BoundSymbol? PathHeadOf(QualifiedIdentifierExpr path) => InContext(SymbolFrom(_facts.PathHeadSymbolOf(path)), node: null);

    /// <summary><paramref name="symbol"/> as the declaration being bound reads it. A record's check reads the record's
    /// fields, and a body reads the capabilities its declaration uses; the typing gives both the parameters they lower
    /// to. A case of a check's rejection that the typing gives the built-in <c>ValidationError</c> belongs to the error
    /// its written qualifier names.</summary>
    private BoundSymbol? InContext(BoundSymbol? symbol, AstNode? node) => symbol switch
    {
        BoundParameterSymbol { Name: var name } when _recordFields?.Contains(name) == true => new BoundFieldSymbol(name),
        BoundParameterSymbol { Name: var name } when _capabilities?.Contains(name) == true => new BoundCapabilitySymbol(name),
        BoundVariantSymbol variant when node is not null && WrittenErrorOwner(variant, node, _analysis) is { } owner =>
            variant with { Owner = owner },
        _ => symbol,
    };

    /// <summary>The error that declares the case <paramref name="variant"/> names at <paramref name="node"/>, when the
    /// typing gives the case to the built-in <c>ValidationError</c> and the name is qualified, such as
    /// <c>RadiusError.NotPositive</c> or the alias <c>Code.Low</c> whose checks reject with it.</summary>
    internal static BoundType? WrittenErrorOwner(BoundVariantSymbol variant, AstNode node, ModuleAnalysis analysis)
    {
        if (variant.Owner.Identity is not BoundTypeIdentity.BuiltIn { Name: "ValidationError" })
            return null;
        var head = node switch
        {
            CallExpr call => call.Target,
            ConstructExpr construct => construct.Type,
            _ => node,
        };
        var parts = head switch
        {
            QualifiedIdentifierExpr qualified => qualified.Parts,
            TypeRef type when type.Name.Contains('.') => type.Name.Split('.'),
            _ => null,
        };
        if (parts is not { Count: >= 2 })
            return null;
        return WrittenErrorOwner(variant, parts[parts.Count - 2], analysis);
    }

    internal static BoundType? WrittenErrorOwner(BoundVariantSymbol variant, string owner, ModuleAnalysis analysis)
    {
        if (variant.Owner.Identity is not BoundTypeIdentity.BuiltIn { Name: "ValidationError" })
            return null;
        var domain = analysis.RejectionDomains.DomainOf(owner) is { } declared && declared.Declares(variant.Name)
            ? declared
            : analysis.RejectionDomains.AliasRejectionsOf(owner) is { } alias && alias.Declares(variant.Name) ? alias : null;
        return domain is null
            ? null
            : analysis.BindTypeNamedIn(domain.Name, domain.DeclaringModule ?? analysis.Module.Name);
    }

    private static BoundSymbol? SymbolFrom(Symbol? symbol) => symbol switch
    {
        Analysis.Binding.Symbol.Parameter parameter => new BoundParameterSymbol(parameter.Name),
        Analysis.Binding.Symbol.Let let => new BoundLocalSymbol(let.Name, let.Statement),
        Analysis.Binding.Symbol.LambdaParam lambda => new BoundLambdaParameterSymbol(lambda.Name, lambda.Lambda),
        Analysis.Binding.Symbol.ArmBinder binder => new BoundPatternBinderSymbol(binder.Name, binder.Binder),
        Analysis.Binding.Symbol.ForallBinder binder => new BoundForallBinderSymbol(binder.Name, binder.Binding),
        Analysis.Binding.Symbol.Field field => new BoundFieldSymbol(field.Name),
        Analysis.Binding.Symbol.Capability capability => new BoundCapabilitySymbol(capability.Name),
        Analysis.Binding.Symbol.Declaration declaration => new BoundDeclarationSymbol(declaration.Module, declaration.Name),
        Analysis.Binding.Symbol.Variant variant => new BoundVariantSymbol(variant.Owner, variant.Name),
        Analysis.Binding.Symbol.Example example => new BoundExampleSymbol(example.Owner, example.Name),
        Analysis.Binding.Symbol.Member member => new BoundMemberSymbol(member.Owner, member.Name, member.ExampleOwner),
        Analysis.Binding.Symbol.Transition transition => new BoundTransitionSymbol(transition.Owner, transition.Name),
        Analysis.Binding.Symbol.BuiltIn builtIn => new BoundIntrinsicSymbol(builtIn.Name),
        _ => null,
    };

    private BoundExpr BindCore(AstNode node)
    {
        var type = TypeOf(node);
        switch (node)
        {
            case LiteralExpr literal:
                return new BoundLiteral(node, type, literal.Kind, literal.RawValue);
            case ItExpr:
                return new BoundIt(node, type, SymbolOf(node));
            case IdentifierExpr id:
                return Reference(node, type, id.Name, SymbolOf(node), writtenWithSelf: false);
            case QualifiedIdentifierExpr { Parts: ["self", var field] } self:
                return Reference(node, type, field, SymbolOf(node) ?? new BoundFieldSymbol(field), writtenWithSelf: true) switch
                {
                    BoundFieldReference reference => reference with { PathHead = PathHeadOf(self) },
                    var other => other,
                };
            case QualifiedIdentifierExpr path:
            {
                var symbol = SymbolOf(node);
                return new BoundPath(node, OwnedType(type, symbol), [.. path.Parts], PathHeadOf(path), symbol);
            }
            case MemberAccessExpr { Object: IdentifierExpr { Name: "self" } self } member:
            {
                var selfObject = Register(new BoundFieldReference(self, TypeOf(self), "self", null, WrittenWithSelf: true));
                return Reference(node, type, member.MemberName, SymbolOf(node) ?? new BoundFieldSymbol(member.MemberName), writtenWithSelf: true)
                    with { SelfObject = selfObject };
            }
            case MemberAccessExpr member:
                return new BoundMemberAccess(node, type, BindExpr(member.Object), member.MemberName, SymbolOf(node));
            case BinaryExpr binary:
                return new BoundBinary(node, type, BindExpr(binary.Left), binary.Operator, BindExpr(binary.Right));
            case UnaryExpr unary:
                return new BoundUnary(node, type, unary.Operator, BindExpr(unary.Operand));
            case CallExpr call:
                return BindCall(call, type);
            case IndexExpr index:
                return new BoundIndex(node, type, BindExpr(index.Collection), BindExpr(index.Index));
            case FieldAssignment field:
                return new BoundFieldInit(node, type, [.. field.Path], field.Key is null ? null : BindExpr(field.Key), BindExpr(field.Value));
            case IndexedFieldAssignment indexed:
                return new BoundIndexedFieldUpdate(node, type,
                    [.. indexed.Segments.Select(segment => Register(new BoundPathSegment(
                        segment, segment.FieldName, segment.Index is null ? null : BindExpr(segment.Index))))],
                    BindExpr(indexed.Value));
            case WithExpr with:
                return new BoundWith(node, type, BindExpr(with.Base), [.. with.Assignments.Select(BindExpr)]);
            case MatchExpr match:
                return BindMatch(match, type);
            case TableExpr table:
            {
                var inputs = table.InputVars.Select(BindExpr).ToImmutableArray();
                var rows = table.Rows.Select(row => Register(new BoundTableRow(
                    row,
                    [.. row.Patterns.Select((pattern, column) => BindPattern(
                        pattern, column < inputs.Length ? Unwrap(inputs[column]).Type : null, null))],
                    BindExpr(row.Result)))).ToImmutableArray();
                return new BoundTable(node, type, inputs, rows);
            }
            case ConstructExpr { Type.Name: "Map" } map when map.Assignments.All(assignment => assignment.IsMapEntry):
                return new BoundMap(node, type, BindWrittenType(map.Type), BindFieldInits(map.Assignments));
            case ConstructExpr construct:
                return new BoundRecord(node, type, BindWrittenType(construct.Type), BindFieldInits(construct.Assignments), construct.Bare);
            case SomeExpr some:
                return new BoundSome(node, type, BindExpr(some.Value));
            case NoneExpr:
                return new BoundNone(node, type);
            case IfExpr conditional:
                return new BoundConditional(node, type, BindExpr(conditional.Condition), BindExpr(conditional.ThenBranch), BindExpr(conditional.ElseBranch));
            case ListExpr list:
                return new BoundList(node, type, [.. list.Elements.Select(BindExpr)]);
            case LambdaExpr lambda:
                return new BoundLambda(node, type, lambda.Parameter,
                    _facts.TryGetLambdaParameter(lambda, out var parameter) ? parameter : null, BindExpr(lambda.Body));
            case RoundedExpr rounded:
                return new BoundRounded(node, type, BindExpr(rounded.Operand), rounded.RoundingMode, rounded.DecimalPlaces,
                    rounded.Increment is null ? null : BindExpr(rounded.Increment));
            case Block block:
                return BindBlockCore(block, type);
            case ExprStatement { Expression: var value }:
            {
                // An arm body is written as an expression statement; in a value position it is that value.
                var bound = BindExpr(value);
                return new BoundBlock(node, type ?? Unwrap(bound).Type, [], bound);
            }
            case LetStatement or ReturnStatement or RejectStatement or EmitStatement or IfStatement:
                return new BoundBlock(node, type, [BindStatement(node)], null);
            default:
                return new BoundErrorExpr(node, type, [.. AstWalk.Children(node).Select(BindExpr)]);
        }
    }

    /// <summary>The type of a rejection case the typing gives the built-in <c>ValidationError</c>, once its symbol names
    /// the error that declares it.</summary>
    private static BoundType? OwnedType(BoundType? type, BoundSymbol? symbol) =>
        type?.Identity is BoundTypeIdentity.BuiltIn { Name: "ValidationError" }
        && symbol is BoundVariantSymbol { Owner.Identity: not BoundTypeIdentity.BuiltIn } owned
            ? owned.Owner
            : type;

    private BoundReference Reference(AstNode node, BoundType? type, string name, BoundSymbol? symbol, bool writtenWithSelf) => symbol switch
    {
        BoundParameterSymbol => new BoundParameterReference(node, type, name, symbol),
        BoundLocalSymbol => new BoundLocalReference(node, type, name, symbol),
        BoundLambdaParameterSymbol or BoundPatternBinderSymbol or BoundForallBinderSymbol => new BoundBinderReference(node, type, name, symbol),
        BoundFieldSymbol => new BoundFieldReference(node, type, name, symbol, writtenWithSelf),
        BoundCapabilitySymbol => new BoundCapabilityReference(node, type, name, symbol),
        BoundDeclarationSymbol declaration => DeclaresFunction(declaration)
            ? new BoundFunctionReference(node, type, name, symbol)
            : new BoundTypeNameReference(node, type, name, symbol),
        BoundVariantSymbol variant => _analysis.ResolvedDeclarationOf(variant.Owner)?.Declaration is EnumDecl
            ? new BoundEnumMemberReference(node, type, name, symbol)
            : new BoundVariantReference(node, type, name, symbol),
        BoundExampleSymbol => new BoundExampleReference(node, type, name, symbol),
        BoundMemberSymbol => new BoundMemberReference(node, type, name, symbol),
        BoundTransitionSymbol => new BoundTransitionReference(node, type, name, symbol),
        BoundIntrinsicSymbol => new BoundIntrinsicReference(node, type, name, symbol),
        _ => new BoundUnresolvedReference(node, type, name),
    };

    private bool DeclaresFunction(BoundDeclarationSymbol declaration) =>
        (_analysis.ModuleNamed(declaration.Module) ?? (declaration.Module == _module.Name ? _module : null))?.Declarations
            .Any(candidate => candidate is FunctionDecl function && function.Name == declaration.Name) == true;

    private BoundCall BindCall(CallExpr call, BoundType? type)
    {
        var receiverType = _facts.ReceiverOf(call);
        BoundSymbol? onCase = null;
        if (receiverType is null && CaseReceiverCall(call) is { } caseCall)
            (receiverType, onCase) = caseCall;
        var callee = receiverType is not null && call.Target is QualifiedIdentifierExpr dotted
            && DottedReceiver(dotted, receiverType) is { } head
            ? Register(new BoundMemberAccess(dotted, TypeOf(dotted), head, dotted.Parts[dotted.Parts.Count - 1], MemberSymbolOf(dotted)))
            : BindExpr(call.Target);
        var arguments = call.Arguments.Select(BindExpr).ToImmutableArray();
        var receiver = receiverType is not null && Unwrap(callee) is BoundMemberAccess member ? member.Object : null;
        var target = onCase ?? SymbolOf(call) ?? SymbolFrom(_facts.ReceiverFunctionOf(call)) ?? BoundModule.SymbolOf(Unwrap(callee));
        if (target is BoundVariantSymbol variant && WrittenErrorOwner(variant, call, _analysis) is { } errorOwner)
            target = variant with { Owner = errorOwner };
        // A built-in operation of the receiver's type, such as `code.startsWith("a")`: the call names no declaration,
        // and the typing types it or the name is a built-in operation's.
        if (target is null
            && Unwrap(callee) is BoundMemberAccess { Symbol: null } method
            && (type is not null || IntrinsicMemberCalls.IsReserved(method.Member)))
        {
            receiver = method.Object;
            target = new BoundIntrinsicSymbol(method.Member);
            var named = method with { Symbol = target };
            _bySyntax[method.Syntax] = named;
            callee = ReferenceEquals(callee, method) ? named : callee;
        }
        return new BoundCall(call, OwnedType(type, target), callee, arguments, Imported(target), receiver, receiverType);
    }

    /// <summary>The symbol the last part of a dotted receiver call names. A built-in name spelled by the whole path, such
    /// as <c>Zone.Utc.Text.contains</c>, names no built-in: the receiver's type owns the member.</summary>
    private BoundSymbol? MemberSymbolOf(QualifiedIdentifierExpr dotted) =>
        SymbolOf(dotted) is var symbol && symbol is BoundIntrinsicSymbol ? null : symbol;

    /// <summary><paramref name="symbol"/>, a declaration named through the qualifier an import gives its module, such as
    /// <c>R.Item</c>, as a declaration of the module the import names. The calling module's own imports decide what the
    /// qualifier names, whatever other module shares its spelling; an import of a module the analysis was not given
    /// names it where no module of that spelling is known.</summary>
    private BoundSymbol? Imported(BoundSymbol? symbol)
    {
        if (symbol is not BoundDeclarationSymbol declaration || declaration.Module == _analysis.Module.Name)
            return symbol;
        var named = _analysis.ImportBindings.ModuleOf(declaration.Module)
            ?? (_analysis.ModuleNamed(declaration.Module) is null
                ? _analysis.Module.Imports.FirstOrDefault(import => ImportBindings.QualifiersOf(import).Contains(declaration.Module))?.ModulePath
                : null);
        return named is null || named == declaration.Module ? symbol : declaration with { Module = named };
    }

    /// <summary>The value the first parts of a dotted name with no value at its head name: a case or an enum member,
    /// such as <c>Color.Red</c> in <c>Color.Red.Text.Length</c>, or a built-in value, such as <c>Zone.Utc</c> in
    /// <c>Zone.Utc.Text.Length</c>. Each part after it reads a member. Null when no prefix names a value.</summary>
    internal static (int Parts, BoundSymbol Symbol, BoundType Type)? ValueRootOf(
        QualifiedIdentifierExpr path, BoundFacts facts, ModuleAnalysis analysis) =>
        ValueRootOf(path.Parts, path.Location, facts, analysis);

    internal static (int Parts, BoundSymbol Symbol, BoundType Type)? ValueRootOf(
        IReadOnlyList<string> parts, SourceLocation location, BoundFacts facts, ModuleAnalysis analysis)
    {
        if (facts.PathPrefixCaseOf(location) is { } named)
        {
            var @case = new BoundVariantSymbol(named.Case.Owner, named.Case.Name);
            if (named.Parts >= 2 && WrittenErrorOwner(@case, parts[named.Parts - 2], analysis) is { } owner)
                @case = @case with { Owner = owner };
            return (named.Parts, @case, @case.Owner);
        }
        if (analysis.ExampleRoot(parts) is { } example
            && example.Length < parts.Count
            && analysis.BindType(example.Type) is { } exampleOwner)
        {
            return (example.Length, new BoundExampleSymbol(exampleOwner, parts[example.Length - 1]), exampleOwner);
        }
        return parts.Count >= 3
            && HirReader.BuiltInValueOf(parts[0], parts[1], location, analysis) is { } value
                ? (2, new BoundIntrinsicSymbol(parts[0] + "." + parts[1]), value)
                : null;
    }

    /// <summary>A call of a visible function on a case or an enum member written as one dotted name, such as
    /// <c>Color.Red.Describe()</c>: the owner the receiver has, and the function whose first parameter takes it.</summary>
    private (BoundType Receiver, BoundSymbol Function)? CaseReceiverCall(CallExpr call)
    {
        if (call.Target is not QualifiedIdentifierExpr { Parts.Count: > 2 } dotted
            || _facts.PathPrefixCaseOf(dotted.Location) is not { } named
            || named.Parts != dotted.Parts.Count - 1
            || _analysis.ResolveBaseType(named.Case.Owner)?.Base is not { } owner)
            return null;
        var name = dotted.Parts[dotted.Parts.Count - 1];
        var lookup = _analysis.BuiltOver.Count > 0 ? ModuleVisibility.BuildModuleLookup(_analysis.BuiltOver) : null;
        foreach (var (declaration, module) in ModuleVisibility.VisibleDeclarations(_analysis.Module, _analysis.BuiltOver, lookup))
        {
            if (declaration is FunctionDecl { Params.Count: > 0 } function && function.Name == name
                && _analysis.BindTypeIn(function.Params[0].Type, module.Name) is { } first
                && _analysis.ResolveBaseType(first)?.Base is { } taken
                && ModuleAnalysis.SameType(taken, owner))
                return (named.Case.Owner, new BoundDeclarationSymbol(module.Name, function.Name));
        }
        return null;
    }

    /// <summary>The receiver of a receiver call written as one dotted name, such as <c>Text.Len()</c> or
    /// <c>Text.Length.mod(2)</c> over a field: the value every part but the last names, as a node of its own spanning
    /// those parts. Null when the head is not a value.</summary>
    private BoundExpr? DottedReceiver(QualifiedIdentifierExpr dotted, BoundType receiverType)
    {
        var count = dotted.Parts.Count - 1;
        if (count < 1)
            return null;
        var head = PathHeadOf(dotted);
        var end = dotted.PartSpan(count - 1)?.End ?? new SourceLocation(
            dotted.Location.Line, dotted.Location.Column + string.Join(".", dotted.Parts.Take(count)).Length);
        var start = dotted.PartSpan(0)?.Start ?? dotted.Location;
        var type = _facts.PathPrefixTypeOf(dotted.Location, count) ?? receiverType;
        if (head is not (BoundParameterSymbol or BoundLocalSymbol or BoundLambdaParameterSymbol or BoundPatternBinderSymbol
            or BoundForallBinderSymbol or BoundFieldSymbol or BoundCapabilitySymbol))
        {
            // A case, an enum member or a built-in value that the first parts name, or a member read off one, such as
            // `Color.Red.Describe()` or `Zone.Utc.Text.contains("U")`.
            if (count < 2 || ValueRootOf(dotted, _facts, _analysis) is not { } root || root.Parts > count)
                return null;
            return new BoundPath(
                Synthesis.NoSyntax, type, [.. dotted.Parts.Take(count)], head, root.Parts == count ? root.Symbol : null)
            {
                Synthesized = true,
                SynthesizedAt = start,
                SynthesizedEnd = end,
            };
        }
        if (count == 1)
        {
            BoundExpr single = Reference(Synthesis.NoSyntax, type, dotted.Parts[0], head, writtenWithSelf: false) with
            {
                Synthesized = true,
                SynthesizedAt = start,
                SynthesizedEnd = end,
            };
            return single;
        }
        return new BoundPath(Synthesis.NoSyntax, type, [.. dotted.Parts.Take(count)], head, Symbol: null)
        {
            Synthesized = true,
            SynthesizedAt = start,
            SynthesizedEnd = end,
        };
    }

    private BoundMatch BindMatch(MatchExpr match, BoundType? type)
    {
        var subject = BindExpr(match.Subject);
        var decision = MatchArmSubsumption.DecisionOf(match, _analysis);
        var handling = decision.Handled;
        var subjectType = Unwrap(subject).Type;
        var arms = match.Arms.Select(arm => Register(new BoundMatchArm(
            arm,
            BindPattern(arm.Pattern, subjectType, handling),
            arm.Guard is null ? null : BindExpr(arm.Guard),
            BindExpr(arm.Body)))).ToImmutableArray();
        return new BoundMatch(match, type, subject, arms, decision);
    }

    private BoundBlock BindBlock(Block block) => (BoundBlock)Unwrap(BindExpr(block));

    private BoundBlock BindBlockCore(Block block, BoundType? type) => new(
        block, type,
        [.. block.Statements.Select(BindStatement)],
        block.TrailingExpr is null ? null : BindExpr(block.TrailingExpr));

    private BoundStmt BindStatement(AstNode statement) => Register<BoundStmt>(statement switch
    {
        LetStatement let => new BoundLet(
            let, let.Name, let.TypeAnnotation is null ? null : BindDeclaredType(let.TypeAnnotation),
            BindExpr(let.Value), TypeOf(let)),
        ReturnStatement @return => new BoundReturn(@return, BindExpr(@return.Value)),
        RejectStatement reject => new BoundReject(reject, BindExpr(reject.Error)),
        EmitStatement emit => new BoundEmit(emit, BindExpr(emit.Event)),
        IfStatement @if => new BoundIf(
            @if, BindExpr(@if.Condition), BindBlock(@if.ThenBlock), @if.ElseBlock is null ? null : BindBlock(@if.ElseBlock)),
        ExprStatement expression => new BoundExpressionStatement(expression, BindExpr(expression.Expression)),
        _ => new BoundExpressionStatement(statement, BindExpr(statement)),
    });
}
