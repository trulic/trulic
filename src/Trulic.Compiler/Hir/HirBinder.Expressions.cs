using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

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

    private static SyntaxView UnwrapExpressionParens(SyntaxView node)
    {
        while (true)
        {
            if (node is ParenthesizedExpressionSyntax { Expression: { } innerExpr })
                node = innerExpr;
            else if (node is ParenthesizedPatternSyntax { Pattern: { } innerPat })
                node = innerPat;
            else
                return node;
        }
    }

    private BoundExpr BindExpr(SyntaxView node)
    {
        node = UnwrapExpressionParens(node);
        var bound = _bySyntax.TryGetValue(node.Node, out var known) && known is BoundExpr expression
            ? expression
            : Register(BindCore(node));
        return Wrap(node, bound);
    }

    /// <summary>Makes the slot a value fills explicit: the conversion it takes, then the aliases it lands in.</summary>
    private BoundExpr Wrap(SyntaxView node, BoundExpr bound)
    {
        var syntax = node.Node;
        var wrapped = bound;
        if (_facts.Unwraps(node) && bound.Type is { } payload)
            wrapped = new BoundPresentRead(syntax, payload, bound, _analysis.BuiltInType("Option", [payload], node.Location));
        if (_facts.HasConversionEntry(node) && ConversionOf(_facts.ConversionAt(node)) is { } conversion)
            wrapped = new BoundConversion(syntax, _facts.SlotAt(node) ?? bound.Type, wrapped, conversion);
        var elementLandings = LandingSites.StoredContainerLandingsAt(node, _analysis, _facts);
        var landings = LandingSites.ConversionLandingsAt(node, _analysis, _facts);
        if (wrapped is not (BoundConversion or BoundLanding) && elementLandings.Count == 0 && landings.Count == 0
            && (_facts.SlotAt(node) ?? _facts.MisfitSlotAt(node)) is { } slot && wrapped.Type is { } own && !ModuleAnalysis.SameType(own, slot)
            && ConversionLattice.IsStoredContainer(own, _analysis) && ConversionLattice.IsStoredContainer(slot, _analysis))
            wrapped = new BoundConversion(syntax, slot, wrapped, new BoundConversionKind.Contents());
        if (elementLandings.Count > 0)
            wrapped = new BoundLanding(
                syntax, _facts.SlotAt(node) ?? _facts.MisfitSlotAt(node) ?? wrapped.Type, wrapped,
                [.. elementLandings.Select(landing => new BoundLandingAlias(landing.Declaring.Name, landing.Alias.Name ?? ""))],
                ContainerElements: true);
        if (landings.Count > 0 && wrapped is not (BoundConversion or BoundLanding))
            wrapped = ContentsBeforeAlias(node, wrapped);
        if (landings.Count > 0)
            wrapped = new BoundLanding(
                syntax, _facts.SlotAt(node) ?? _facts.MisfitSlotAt(node) ?? wrapped.Type, wrapped,
                [.. landings.Select(landing => new BoundLandingAlias(landing.Declaring.Name, landing.Alias.Name ?? ""))]);
        if (!ReferenceEquals(wrapped, bound) && !_slotted.ContainsKey(syntax))
            _slotted[syntax] = wrapped;
        return wrapped;
    }

    /// <summary><paramref name="operand"/> at the base of the checked alias it lands in, when the operand is a stored
    /// container whose element types are narrower than the base's, such as a <c>List&lt;Integer&gt;</c> that lands in
    /// an alias over <c>List&lt;Decimal&gt;</c>. The contents convert first, so the alias wraps, and its checks read,
    /// values of its own element type. The operand may be an alias over its own container. An operand of the slot's
    /// own type, as a literal the typing gives the alias's type is, does not convert.</summary>
    private BoundExpr ContentsBeforeAlias(SyntaxView node, BoundExpr operand) =>
        (_facts.SlotAt(node) ?? _facts.MisfitSlotAt(node)) is { } slot
        && _analysis.ResolveBaseType(slot) is { AliasHops: > 0, Base: var @base }
        && operand.Type is { } own && !ModuleAnalysis.SameType(own, slot)
        && _analysis.ResolveBaseType(own) is { Base: var ownBase } && !ModuleAnalysis.SameType(ownBase, @base)
        && ConversionLattice.IsStoredContainer(own, _analysis) && ConversionLattice.IsStoredContainer(@base, _analysis)
            ? new BoundConversion(node.Node, @base, operand, new BoundConversionKind.Contents())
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

    private BoundType? TypeOf(SyntaxView node) => _facts.TypeOf(node);

    private BoundSymbol? SymbolOf(SyntaxView node) => InContext(SymbolFrom(_facts.SymbolOf(node)), node);

    private BoundSymbol? PathHeadOf(QualifiedNameExpressionSyntax path) => InContext(SymbolFrom(_facts.PathHeadSymbolOf(path)), node: null);

    /// <summary><paramref name="symbol"/> as the declaration being bound reads it. A record's check reads the record's
    /// fields, and a body reads the capabilities its declaration uses; the typing gives both the parameters they lower
    /// to. A case of a check's rejection that the typing gives the built-in <c>ValidationError</c> belongs to the error
    /// its written qualifier names.</summary>
    private BoundSymbol? InContext(BoundSymbol? symbol, SyntaxView? node) => symbol switch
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
    internal static BoundType? WrittenErrorOwner(BoundVariantSymbol variant, SyntaxView node, ModuleAnalysis analysis)
    {
        if (variant.Owner.Identity is not BoundTypeIdentity.BuiltIn { Name: "ValidationError" })
            return null;
        var head = UnwrapExpressionParens(node) switch
        {
            CallExpressionSyntax { Target: { } target } => target,
            CasePayloadPatternSyntax { Target: { } target } => target,
            ConstructExpressionSyntax { Type: { } type } => type,
            RecordPatternSyntax { Type: { } type } => type,
            var other => other,
        };
        IReadOnlyList<string>? parts = head switch
        {
            QualifiedNameExpressionSyntax qualified => qualified.Parts,
            CasePatternSyntax casePattern => casePattern.Parts,
            TypeReferenceSyntax { Name: { } name } when name.IndexOf('.') >= 0 => name.Split('.'),
            _ => null,
        };
        if (parts is not { Count: >= 2 })
            return null;
        return WrittenErrorOwner(variant, parts[parts.Count - 2], analysis);
    }

    /// <summary>The type whose case <paramref name="record"/> builds, when the typing gives it <paramref name="typed"/>:
    /// the error that declares the case a check rejects with, and otherwise <paramref name="typed"/>.</summary>
    internal static BoundType? CaseOwner(BoundRecord record, BoundType? typed, ModuleAnalysis analysis) =>
        typed is not null
        && WrittenErrorOwner(
            new BoundVariantSymbol(typed, RejectionForms.LastSegment(record.Written.Head)), record.Syntax, analysis) is { } error
            ? error
            : typed;

    internal static BoundType? WrittenErrorOwner(BoundVariantSymbol variant, SyntaxNode node, ModuleAnalysis analysis) =>
        SyntaxView.Of(node) is { } view ? WrittenErrorOwner(variant, view, analysis) : null;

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
        Analysis.Binding.Symbol.LambdaParam lambda => new BoundLambdaParameterSymbol(lambda.Name, lambda.Lambda, lambda.Index),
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

    private BoundExpr BindCore(SyntaxView node)
    {
        node = UnwrapExpressionParens(node);
        var syntax = node.Node;
        var type = TypeOf(node);
        switch (node)
        {
            case LiteralExpressionSyntax literal:
                return new BoundLiteral(syntax, type, literal.LiteralKind, literal.RawValue ?? "");
            case LiteralPatternSyntax literalPat:
                return new BoundLiteral(syntax, type, literalPat.LiteralKind, literalPat.RawValue ?? "");
            case ItExpressionSyntax:
                return new BoundIt(syntax, type, SymbolOf(node));
            case NameExpressionSyntax id:
                return Reference(syntax, type, id.Name ?? "", SymbolOf(id), writtenWithSelf: false);
            case NamePatternSyntax idPat:
                return Reference(syntax, type, idPat.Name ?? "", SymbolOf(idPat), writtenWithSelf: false);
            case WildcardPatternSyntax:
                return Reference(syntax, type, "_", SymbolOf(node), writtenWithSelf: false);
            case CasePatternSyntax { Parts.Count: 1 } singleCase:
                return Reference(syntax, type, singleCase.Parts[0], SymbolOf(singleCase), writtenWithSelf: false);
            case CasePatternSyntax { Parts.Count: > 1 } multiCase:
            {
                var symbol = SymbolOf(multiCase);
                return new BoundPath(
                    syntax, OwnedType(type, symbol), [.. multiCase.Parts],
                    InContext(SymbolFrom(_facts.PathHeadSymbolOf(syntax)), node: null), symbol);
            }
            case QualifiedNameExpressionSyntax { Parts: ["self", var field] } self:
                return Reference(syntax, type, field, SymbolOf(self) ?? new BoundFieldSymbol(field), writtenWithSelf: true) switch
                {
                    BoundFieldReference reference => reference with { PathHead = PathHeadOf(self) },
                    var other => other,
                };
            case QualifiedNameExpressionSyntax path when SymbolOf(path) is BoundDeclarationSymbol constant
                && DeclaresConstant(constant):
                return new BoundConstReference(syntax, type, constant.Name, constant);
            case QualifiedNameExpressionSyntax path when _facts.PathConstantRootOf(path.Location) is { } constantRoot:
                return ConstantPath(path, constantRoot, path.Parts.Count, syntax, type);
            case QualifiedNameExpressionSyntax path:
            {
                var symbol = SymbolOf(path);
                return new BoundPath(syntax, OwnedType(type, symbol), [.. path.Parts], PathHeadOf(path), symbol);
            }
            case MemberAccessExpressionSyntax { Object: NameExpressionSyntax { Name: "self" } self } member:
            {
                var selfObject = Register(new BoundFieldReference(self.Node, TypeOf(self), "self", null, WrittenWithSelf: true));
                var memberName = member.MemberName ?? "";
                return Reference(syntax, type, memberName, SymbolOf(member) ?? new BoundFieldSymbol(memberName), writtenWithSelf: true)
                    with { SelfObject = selfObject };
            }
            case MemberAccessExpressionSyntax member:
                return new BoundMemberAccess(
                    syntax, type,
                    member.Object is null ? MissingExpr(member.Location) : BindExpr(member.Object),
                    member.MemberName ?? "", SymbolOf(member));
            case MemberAccessPatternSyntax memberPat:
                return new BoundMemberAccess(
                    syntax, type,
                    memberPat.Object is null ? MissingExpr(memberPat.Location) : BindExpr(memberPat.Object),
                    memberPat.MemberName ?? "", SymbolOf(memberPat));
            case BinaryExpressionSyntax binary:
                return new BoundBinary(
                    syntax, type,
                    binary.Left is null ? MissingExpr(binary.Location) : BindExpr(binary.Left),
                    binary.Operator ?? "",
                    binary.Right is null ? MissingExpr(binary.Location) : BindExpr(binary.Right));
            case BinaryPatternSyntax binaryPat:
                return new BoundBinary(
                    syntax, type,
                    binaryPat.Left is null ? MissingExpr(binaryPat.Location) : BindExpr(binaryPat.Left),
                    binaryPat.Operator ?? "",
                    binaryPat.Right is null ? MissingExpr(binaryPat.Location) : BindExpr(binaryPat.Right));
            case UnaryExpressionSyntax unary:
                return new BoundUnary(
                    syntax, type, unary.Operator ?? "",
                    unary.Operand is null ? MissingExpr(unary.Location) : BindExpr(unary.Operand));
            case UnaryPatternSyntax { FoldedSignedLiteral: { } folded }:
                return new BoundLiteral(syntax, type, folded.Kind, folded.RawValue);
            case UnaryPatternSyntax unaryPat:
                return new BoundUnary(
                    syntax, type, unaryPat.Operator ?? "",
                    unaryPat.Operand is null ? MissingExpr(unaryPat.Location) : BindExpr(unaryPat.Operand));
            case CallExpressionSyntax call:
                return BindCall(call, type);
            case IndexExpressionSyntax index:
                return new BoundIndex(
                    syntax, type,
                    index.Collection is null ? MissingExpr(index.Location) : BindExpr(index.Collection),
                    index.Index is null ? MissingExpr(index.Location) : BindExpr(index.Index));
            case FieldAssignmentSyntax field:
                return new BoundFieldInit(
                    syntax, type, [.. field.Path],
                    field.Key is null ? null : BindExpr(field.Key),
                    field.Value is null ? MissingExpr(field.Location) : BindExpr(field.Value));
            case FieldExpectationSyntax fieldExp when fieldExp.Value is { } feVal:
                return new BoundFieldInit(
                    syntax, type,
                    fieldExp.Path is { } fePath ? [.. fePath] : ImmutableArray<string>.Empty,
                    Key: null, BindExpr(feVal));
            case FieldComparisonExpectationSyntax cmp:
                return Unwrap(BindFieldExpectationPredicate(cmp, EnclosingFieldPathOf(cmp.Node)));
            case NestedFieldExpectationSyntax nested:
                return Unwrap(BindNestedFieldExpectation(nested, EnclosingFieldPathOf(nested.Node)));
            case IndexedFieldAssignmentSyntax indexed:
                return new BoundIndexedFieldUpdate(syntax, type,
                    [.. indexed.Segments.Select(segment => Register(new BoundPathSegment(
                        segment.Node, segment.FieldName ?? "", segment.Index is null ? null : BindExpr(segment.Index))))],
                    indexed.Value is null ? MissingExpr(indexed.Location) : BindExpr(indexed.Value));
            case WithExpressionSyntax with:
                return new BoundWith(
                    syntax, type,
                    with.Base is null ? MissingExpr(with.Location) : BindExpr(with.Base),
                    [.. with.Assignments.Select(BindExpr)]);
            case MatchExpressionSyntax match:
                return BindMatch(match, type);
            case TableExpressionSyntax table:
            {
                var inputs = table.InputVars.Select(BindExpr).ToImmutableArray();
                var rows = table.Rows.Select(row => Register(new BoundTableRow(
                    row.Node,
                    [.. row.Patterns.Select((pattern, column) => BindPattern(
                        pattern, column < inputs.Length ? Unwrap(inputs[column]).Type : null, null, topLevel: true))],
                    row.Result is null ? MissingExpr(row.Location) : BindExpr(row.Result)))).ToImmutableArray();
                return new BoundTable(syntax, type, inputs, rows);
            }
            case ConstructExpressionSyntax { Type.Name: "Map" } map when map.Assignments.All(assignment => assignment.IsMapEntry):
                return new BoundMap(syntax, type, BindWrittenType(map.Type!), BindFieldInits(map.Assignments));
            case ConstructExpressionSyntax construct:
            {
                var written = construct.Type is { } constructType
                    ? BindWrittenType(constructType)
                    : new BoundTypeRef(Synthesis.NoSyntax, null)
                    {
                        Synthesized = true,
                        SynthesizedAt = construct.Location,
                        SynthesizedEnd = new SourceLocation(construct.Location.Line, construct.Location.Column + 1),
                    };
                var payloadCase = construct.ExpectationItems.Count > 0 && construct.Type is { } caseType
                    ? _analysis.PayloadCaseType(caseType)
                    : null;
                return new BoundRecord(syntax, type, written, BindFieldInits(construct.Assignments), construct.Bare)
                {
                    Items = BindPayloadItems(construct.ExpectationItems, payloadCase),
                    PayloadCase = payloadCase,
                };
            }
            case SomeExpressionSyntax some:
                return new BoundSome(syntax, type, some.Value is null ? MissingExpr(some.Location) : BindExpr(some.Value));
            case SomePatternSyntax somePat:
                return new BoundSome(syntax, type, somePat.Value is null ? MissingExpr(somePat.Location) : BindExpr(somePat.Value));
            case NoneExpressionSyntax or NonePatternSyntax:
                return new BoundNone(syntax, type);
            case TernaryExpressionSyntax conditional:
                return new BoundConditional(
                    syntax, type,
                    conditional.Condition is null ? MissingExpr(conditional.Location) : BindExpr(conditional.Condition),
                    conditional.ThenBranch is null ? MissingExpr(conditional.Location) : BindExpr(conditional.ThenBranch),
                    conditional.ElseBranch is null ? MissingExpr(conditional.Location) : BindExpr(conditional.ElseBranch));
            case ListExpressionSyntax list:
                return new BoundList(syntax, type, [.. list.Elements.Select(BindExpr)]);
            case ListPatternSyntax listPat:
                return new BoundList(syntax, type, [.. listPat.Elements.Select(BindExpr)]);
            case VerifyFactSequenceSyntax seq:
                return new BoundList(syntax, type, [.. seq.Elements.Select(BindExpr)]);
            case LambdaExpressionSyntax lambda:
                return new BoundLambda(
                    syntax, type,
                    [.. lambda.Parameters.Select((name, i) => new BoundLambdaParameter(
                        name, _facts.TryGetLambdaParameter(lambda, i, out var parameter) ? parameter : null))],
                    lambda.Body is null ? MissingExpr(lambda.Location) : BindExpr(lambda.Body));
            case RoundedExpressionSyntax rounded:
                return new BoundRounded(
                    syntax, type,
                    rounded.Operand is null ? MissingExpr(rounded.Location) : BindExpr(rounded.Operand),
                    rounded.RoundingMode ?? "", rounded.DecimalPlaces,
                    rounded.Increment is null ? null : BindExpr(rounded.Increment));
            case BlockSyntax block:
                return BindBlockCore(block, type);
            case ExpressionStatementSyntax { Expression: var value }:
            {
                // An arm body is written as an expression statement; in a value position it is that value.
                var bound = value is null ? MissingExpr(node.Location) : BindExpr(value);
                return new BoundBlock(syntax, type ?? Unwrap(bound).Type, [], bound);
            }
            case LetStatementSyntax or ReturnStatementSyntax or RejectStatementSyntax or EmitStatementSyntax or IfStatementSyntax:
                return new BoundBlock(syntax, type, [BindStatement(node)], null);
            default:
                return new BoundErrorExpr(syntax, type, [.. SyntaxWalk.Children(node).Select(BindExpr)]);
        }
    }

    private static List<string> EnclosingFieldPathOf(SyntaxNode node)
    {
        var segments = new List<IReadOnlyList<string>>();
        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent.Kind == SyntaxKind.FieldExpectation
                && SyntaxView.Of(parent) is FieldExpectationSyntax { Path: { Count: > 0 } path })
            {
                segments.Add(path);
            }
            else if (parent.Kind is not (SyntaxKind.BinaryPattern or SyntaxKind.NestedFieldExpectation
                or SyntaxKind.ParenthesizedExpression or SyntaxKind.ParenthesizedPattern))
            {
                break;
            }
        }
        var full = new List<string>();
        for (var i = segments.Count - 1; i >= 0; i--)
            full.AddRange(segments[i]);
        return full;
    }

    private BoundExpr SynthesizeFieldPath(IReadOnlyList<string> path, SourceLocation location)
    {
        if (path.Count == 0)
            return MissingExpr(location);
        BoundType? fieldType = _predicateSubject;
        for (var i = 0; i < path.Count && fieldType is not null; i++)
        {
            fieldType = _analysis.MemberTypeOf(fieldType, path[i])
                ?? HirReader.AliasValue(fieldType, path[i], _analysis)
                ?? (i == 0 ? ScalarMemberPatterns.MemberTypeOf(fieldType, path[i], location, _analysis) : null);
        }
        if (path.Count == 1)
        {
            return new BoundFieldReference(Synthesis.NoSyntax, fieldType, path[0], new BoundFieldSymbol(path[0]), WrittenWithSelf: false)
            {
                Synthesized = true,
                SynthesizedAt = location,
            };
        }
        return new BoundPath(Synthesis.NoSyntax, fieldType, [.. path], new BoundFieldSymbol(path[0]), Symbol: null)
        {
            Synthesized = true,
            SynthesizedAt = location,
        };
    }

    private BoundExpr ApplyScalarOperandRead(string op, BoundExpr operand, BoundType? otherType)
    {
        if (op is "==" or "!=" or "&&" or "||")
            return operand;
        var ordering = op is "<" or "<=" or ">" or ">=";
        if (operand.Type is not { } type
            || _analysis.ResolveBaseType(type) is not
                { AliasHops: > 0, Base: { Identity: BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 } scalar })
            return operand;
        if (ordering && otherType is not null && ModuleAnalysis.SameType(type, otherType))
            return operand;
        return ConversionLattice.Between(type, scalar, _analysis) is { } read
            && ConversionOf(read) is { } kind
            ? new BoundConversion(Synthesis.NoSyntax, scalar, operand, kind)
            {
                Synthesized = true,
                SynthesizedAt = operand.Location,
            }
            : operand;
    }

    private BoundExpr BindFieldExpectationPredicate(SyntaxView expr, IReadOnlyList<string> path)
    {
        var unwrapped = UnwrapExpressionParens(expr);
        switch (unwrapped)
        {
            case FieldComparisonExpectationSyntax cmp:
            {
                var op = cmp.Operator ?? "==";
                var left = SynthesizeFieldPath(path, cmp.Location);
                var right = cmp.Right is null ? MissingExpr(cmp.Location) : BindExpr(cmp.Right);
                left = ApplyScalarOperandRead(op, left, cmp.Right is null ? null : _facts.TypeOf(cmp.Right));
                var binary = Register(new BoundBinary(
                    cmp.Node, TypeOf(cmp) ?? _analysis.BuiltInType("Boolean", cmp.Location),
                    left, op, right));
                return Wrap(cmp, binary);
            }
            case BinaryPatternSyntax bin:
            {
                var left = bin.Left is null ? MissingExpr(bin.Location) : BindFieldExpectationPredicate(bin.Left, path);
                var right = bin.Right is null
                    ? MissingExpr(bin.Location)
                    : bin.Right is FieldComparisonExpectationSyntax or BinaryPatternSyntax
                        ? BindFieldExpectationPredicate(bin.Right, path)
                        : BindExpr(bin.Right);
                var binary = Register(new BoundBinary(
                    bin.Node, TypeOf(bin) ?? _analysis.BuiltInType("Boolean", bin.Location),
                    left, bin.Operator ?? "&&", right));
                return Wrap(bin, binary);
            }
            default:
                return BindExpr(expr);
        }
    }

    private BoundExpr BindNestedFieldExpectation(NestedFieldExpectationSyntax nested, IReadOnlyList<string> parentPath)
    {
        var entries = new List<BoundExpr>(nested.Items.Count);
        foreach (var entry in nested.Items)
        {
            IReadOnlyList<string> fullPath = entry.Path is { Count: > 0 } sub
                ? [.. parentPath, .. sub]
                : parentPath;
            if (entry.Nested is { } subNested)
            {
                entries.Add(BindNestedFieldExpectation(subNested, fullPath));
            }
            else if (entry.BoundPath is not null && entry.Predicate is { } compPred)
            {
                entries.Add(BindFieldExpectationPredicate(compPred, fullPath));
            }
            else if (entry.Value is { } val)
            {
                var left = SynthesizeFieldPath(fullPath, entry.Location);
                var right = BindExpr(val);
                var eq = Register(new BoundBinary(
                    entry.Node, TypeOf(entry) ?? _analysis.BuiltInType("Boolean", entry.Location),
                    left, "==", right));
                entries.Add(Wrap(entry, eq));
            }
            else if (entry.Predicate is { } bare)
            {
                entries.Add(BindExpr(bare));
            }
        }
        if (entries.Count == 0)
            return Register(new BoundErrorExpr(nested.Node, null, []));
        if (entries.Count == 1)
            return entries[0];
        var boolType = TypeOf(nested) ?? _analysis.BuiltInType("Boolean", nested.Location);
        var conjunction = entries[0];
        for (var i = 1; i < entries.Count; i++)
        {
            var isLast = i == entries.Count - 1;
            conjunction = isLast
                ? Register(new BoundBinary(nested.Node, boolType, conjunction, "&&", entries[i]))
                : new BoundBinary(Synthesis.NoSyntax, boolType, conjunction, "&&", entries[i])
                {
                    Synthesized = true,
                    SynthesizedAt = nested.Location,
                    SynthesizedEnd = nested.End,
                };
        }
        return Wrap(nested, conjunction);
    }

    /// <summary>The type of a rejection case the typing gives the built-in <c>ValidationError</c>, once its symbol names
    /// the error that declares it.</summary>
    private static BoundType? OwnedType(BoundType? type, BoundSymbol? symbol) =>
        type?.Identity is BoundTypeIdentity.BuiltIn { Name: "ValidationError" }
        && symbol is BoundVariantSymbol { Owner.Identity: not BoundTypeIdentity.BuiltIn } owned
            ? owned.Owner
            : type;

    private BoundReference Reference(SyntaxNode node, BoundType? type, string name, BoundSymbol? symbol, bool writtenWithSelf) => symbol switch
    {
        BoundParameterSymbol => new BoundParameterReference(node, type, name, symbol),
        BoundLocalSymbol => new BoundLocalReference(node, type, name, symbol),
        BoundLambdaParameterSymbol or BoundPatternBinderSymbol or BoundForallBinderSymbol => new BoundBinderReference(node, type, name, symbol),
        BoundFieldSymbol => new BoundFieldReference(node, type, name, symbol, writtenWithSelf),
        BoundCapabilitySymbol => new BoundCapabilityReference(node, type, name, symbol),
        BoundDeclarationSymbol declaration => DeclaresFunction(declaration)
            ? new BoundFunctionReference(node, type, name, symbol)
            : DeclaresConstant(declaration)
                ? new BoundConstReference(node, type, name, symbol)
                : new BoundTypeNameReference(node, type, name, symbol),
        BoundVariantSymbol variant => _analysis.ResolvedDeclarationOf(variant.Owner)?.Declaration is EnumDeclarationSyntax
            ? new BoundEnumMemberReference(node, type, name, symbol)
            : new BoundVariantReference(node, type, name, symbol),
        BoundExampleSymbol => new BoundExampleReference(node, type, name, symbol),
        BoundMemberSymbol => new BoundMemberReference(node, type, name, symbol),
        BoundTransitionSymbol => new BoundTransitionReference(node, type, name, symbol),
        BoundIntrinsicSymbol => new BoundIntrinsicReference(node, type, name, symbol),
        _ => new BoundUnresolvedReference(node, type, name),
    };

    private bool DeclaresConstant(BoundDeclarationSymbol declaration) =>
        (_analysis.ModuleNamed(declaration.Module) ?? (declaration.Module == _module.Name ? _module : null)) is { SyntaxTree: { } tree }
        && ModuleSyntax.Of(tree) is { } syntax
        && syntax.Declarations.Any(candidate => candidate is ConstDeclarationSyntax constant && constant.Name == declaration.Name);

    private bool DeclaresFunction(BoundDeclarationSymbol declaration) =>
        (_analysis.ModuleNamed(declaration.Module) ?? (declaration.Module == _module.Name ? _module : null)) is { SyntaxTree: { } tree }
        && ModuleSyntax.Of(tree) is { } syntax
        && syntax.Declarations.Any(candidate => candidate is FunctionDeclarationSyntax function && function.Name == declaration.Name);

    private BoundCall BindCall(CallExpressionSyntax call, BoundType? type)
    {
        var receiverType = _facts.ReceiverOf(call);
        BoundSymbol? onCase = null;
        if (receiverType is null && CaseReceiverCall(call) is { } caseCall)
            (receiverType, onCase) = caseCall;
        var callee = receiverType is not null && call.Target is QualifiedNameExpressionSyntax dotted
            && DottedReceiver(dotted, receiverType) is { } head
            ? Register(new BoundMemberAccess(
                dotted.Node, TypeOf(dotted), head, dotted.Parts[dotted.Parts.Count - 1], MemberSymbolOf(dotted)))
            : call.Target is null ? MissingExpr(call.Location) : BindExpr(call.Target);
        var inputs = _facts.CallInputs(call);
        ImmutableArray<BoundExpr> arguments;
        if (inputs.IsEmpty)
            arguments = call.Arguments.Select(BindExpr).ToImmutableArray();
        else
        {
            var ordered = new BoundExpr[inputs.Length];
            for (var i = 0; i < inputs.Length; i++)
                ordered[inputs[i].Slot] = BindExpr(call.ArgumentValue(i));
            arguments = [.. ordered];
        }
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
            if (!method.Synthesized)
                _bySyntax[method.Syntax] = named;
            callee = ReferenceEquals(callee, method) ? named : callee;
        }
        return new BoundCall(call.Node, OwnedType(type, target), callee, arguments, Imported(target), receiver, receiverType) { Inputs = inputs };
    }

    /// <summary>The symbol the last part of a dotted receiver call names. A built-in name spelled by the whole path, such
    /// as <c>Zone.Utc.Text.contains</c>, names no built-in: the receiver's type owns the member.</summary>
    private BoundSymbol? MemberSymbolOf(QualifiedNameExpressionSyntax dotted) =>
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
                && _analysis.Module.SyntaxTree is { } tree
                && ModuleSyntax.Of(tree) is { } syntax
                ? syntax.Imports.FirstOrDefault(import => ImportBindings.QualifiersOf(import).Contains(declaration.Module))?.ModulePath
                : null);
        return named is null || named == declaration.Module ? symbol : declaration with { Module = named };
    }

    /// <summary>The value the first parts of a dotted name with no value at its head name: a case or an enum member,
    /// such as <c>Color.Red</c> in <c>Color.Red.Text.Length</c>, or a built-in value, such as <c>Zone.Utc</c> in
    /// <c>Zone.Utc.Text.Length</c>. Each part after it reads a member. Null when no prefix names a value.</summary>
    internal static (int Parts, BoundSymbol Symbol, BoundType Type)? ValueRootOf(
        QualifiedNameExpressionSyntax path, BoundFacts facts, ModuleAnalysis analysis) =>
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
    private (BoundType Receiver, BoundSymbol Function)? CaseReceiverCall(CallExpressionSyntax call)
    {
        if (call.Target is not QualifiedNameExpressionSyntax { Parts.Count: > 2 } dotted
            || _facts.PathPrefixCaseOf(dotted.Location) is not { } named
            || named.Parts != dotted.Parts.Count - 1
            || _analysis.ResolveBaseType(named.Case.Owner)?.Base is not { } owner)
            return null;
        var name = dotted.Parts[dotted.Parts.Count - 1];
        var lookup = _analysis.BuiltOver.Count > 0 ? ModuleVisibility.BuildModuleLookup(_analysis.BuiltOver) : null;
        foreach (var (declaration, module) in ModuleVisibility.VisibleDeclarations(_analysis.Module, _analysis.BuiltOver, lookup))
        {
            if (declaration is FunctionDeclarationSyntax { Params.Count: > 0 } function && function.Name == name
                && function.Params[0].Type is { } firstType
                && _analysis.BindTypeIn(firstType, module.Name) is { } first
                && _analysis.ResolveBaseType(first)?.Base is { } taken
                && ModuleAnalysis.SameType(taken, owner))
                return (named.Case.Owner, new BoundDeclarationSymbol(module.Name, function.Name));
        }
        return null;
    }

    /// <summary>The receiver of a receiver call written as one dotted name, such as <c>Text.Len()</c> or
    /// <c>Text.Length.mod(2)</c> over a field: the value every part but the last names, as a node of its own spanning
    /// those parts. Null when the head is not a value.</summary>
    private BoundExpr? DottedReceiver(QualifiedNameExpressionSyntax dotted, BoundType receiverType)
    {
        var count = dotted.Parts.Count - 1;
        if (count < 1)
            return null;
        var head = PathHeadOf(dotted);
        var end = dotted.PartSpan(count - 1)?.End ?? new SourceLocation(
            dotted.Location.Line, dotted.Location.Column + string.Join(".", dotted.Parts.Take(count)).Length);
        var start = dotted.PartSpan(0)?.Start ?? dotted.Location;
        var type = _facts.PathPrefixTypeOf(dotted.Location, count) ?? receiverType;
        if (_facts.PathConstantRootOf(dotted.Location) is { } constantRoot && constantRoot.Parts <= count)
            return ConstantPath(dotted, constantRoot, count, Synthesis.NoSyntax, type);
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

    /// <summary>The first <paramref name="count"/> parts of <paramref name="path"/>, whose leading parts read a module
    /// constant: a read of the constant, then a member read for each part after it. Every node but the outermost spans
    /// its parts only; the outermost is <paramref name="syntax"/>, or spans its parts too when that is no node.</summary>
    private BoundExpr ConstantPath(
        QualifiedNameExpressionSyntax path, (int Parts, Symbol.Declaration Constant, BoundType? Type) root, int count,
        SyntaxNode syntax, BoundType? type)
    {
        var start = path.PartSpan(0)?.Start ?? path.Location;
        SourceLocation EndOf(int parts) => path.PartSpan(parts - 1)?.End ?? new SourceLocation(
            path.Location.Line, path.Location.Column + string.Join(".", path.Parts.Take(parts)).Length);
        BoundExpr Spanning(BoundExpr node, int parts, bool outermost) =>
            outermost && !ReferenceEquals(syntax, Synthesis.NoSyntax)
                ? node
                : node with { Synthesized = true, SynthesizedAt = start, SynthesizedEnd = EndOf(parts) };
        var symbol = new BoundDeclarationSymbol(root.Constant.Module, root.Constant.Name);
        BoundExpr current = Spanning(
            new BoundConstReference(
                root.Parts == count ? syntax : Synthesis.NoSyntax,
                root.Parts == count ? type : root.Type, root.Constant.Name, symbol),
            root.Parts, root.Parts == count);
        for (var parts = root.Parts + 1; parts <= count; parts++)
        {
            var outermost = parts == count;
            var memberType = outermost ? type : _facts.PathPrefixTypeOf(path.Location, parts)
                ?? (current.Type is { } owner ? _analysis.MemberTypeOf(owner, path.Parts[parts - 1]) : null);
            current = Spanning(
                new BoundMemberAccess(outermost ? syntax : Synthesis.NoSyntax, memberType, current, path.Parts[parts - 1],
                    outermost && ReferenceEquals(syntax, path.Node) ? SymbolOf(path) : null),
                parts, outermost);
        }
        return current;
    }

    private BoundMatch BindMatch(MatchExpressionSyntax match, BoundType? type)
    {
        var subject = match.Subject is null ? MissingExpr(match.Location) : BindExpr(match.Subject);
        var decision = MatchArmSubsumption.DecisionOf(match, _analysis);
        var handling = decision.Handled;
        var subjectType = Unwrap(subject).Type;
        var arms = match.Arms.Select(arm => Register(new BoundMatchArm(
            arm.Node,
            arm.Pattern is null
                ? new BoundWildcardPattern(Synthesis.NoSyntax, null, subjectType) { Synthesized = true, SynthesizedAt = arm.Location }
                : BindPattern(arm.Pattern, subjectType, handling, topLevel: true),
            arm.Guard is null ? null : BindExpr(arm.Guard),
            arm.Body is null ? MissingExpr(arm.Location) : BindExpr(arm.Body)))).ToImmutableArray();
        return new BoundMatch(match.Node, type, subject, arms, decision);
    }

    private BoundBlock BindBlock(BlockSyntax block) => (BoundBlock)Unwrap(BindExpr(block));

    private BoundBlock BindBlockCore(BlockSyntax block, BoundType? type) => new(
        block.Node, type,
        [.. block.Statements.Select(BindStatement)],
        null);

    private BoundStmt BindStatement(SyntaxView statement) => Register<BoundStmt>(statement switch
    {
        LetStatementSyntax let => new BoundLet(
            let.Node, let.Name ?? "", let.TypeAnnotation is null ? null : BindDeclaredType(let.TypeAnnotation),
            let.Value is null ? MissingExpr(let.Location) : BindExpr(let.Value), TypeOf(let)),
        ReturnStatementSyntax @return => new BoundReturn(
            @return.Node, @return.Value is null ? MissingExpr(@return.Location) : BindExpr(@return.Value)),
        RejectStatementSyntax reject => new BoundReject(
            reject.Node, reject.Error is null ? MissingExpr(reject.Location) : BindExpr(reject.Error)),
        EmitStatementSyntax emit => new BoundEmit(
            emit.Node, emit.Event is null ? MissingExpr(emit.Location) : BindExpr(emit.Event)),
        IfStatementSyntax @if => new BoundIf(
            @if.Node,
            @if.Condition is null ? MissingExpr(@if.Location) : BindExpr(@if.Condition),
            @if.ThenBlock is null ? EmptyBlock(@if.Location) : BindBlock(@if.ThenBlock),
            @if.ElseBlock is { } elseBlock
                ? BindBlock(elseBlock)
                : @if.ElseIf is { } elseIf
                    ? new BoundBlock(Synthesis.NoSyntax, null, [BindStatement(elseIf)], null)
                    {
                        Synthesized = true,
                        SynthesizedAt = elseIf.Location,
                        SynthesizedEnd = elseIf.End,
                    }
                    : null),
        ExpressionStatementSyntax expression => new BoundExpressionStatement(
            expression.Node, expression.Expression is null ? MissingExpr(expression.Location) : BindExpr(expression.Expression)),
        _ => new BoundExpressionStatement(statement.Node, BindExpr(statement)),
    });
}
