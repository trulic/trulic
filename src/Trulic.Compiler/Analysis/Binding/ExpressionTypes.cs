using System.Collections.Generic;
using Trulic.Compiler.Ast;
using ArithmeticPolicy = Trulic.Compiler.Analysis.ScalarArithmeticPolicy;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// Expression-level declared-type resolution over a binding scope (name →
/// declared type) and a <see cref="ModuleAnalysis"/>: the single owner of
/// "what type does this expression denote here" for the binder walkers and the
/// verification tier. <see cref="Synthesize"/> retains built-in or
/// declaration identity and nested type arguments. The <see cref="TypeRef"/>
/// adapter preserves legacy callers, while semantic consumers use the bound
/// answer so relocation and alias continuation cannot rebind a same-named type.
/// </summary>
internal static class ExpressionTypes
{
    /// <summary>
    /// The type two results of a branch join at when they differ only by
    /// aliases over a declaration (#1216): an alias and the shape, entity,
    /// union, enum or error it names, at any depth of
    /// <c>Option</c> and <c>List</c>, join at that declaration with every
    /// alias read through (<see cref="DeclarationJoin"/>). The emitter lands
    /// each result there (ExpressionEmitter.UntargetedJoinOf). Aliases over
    /// a built-in keep their own identity, so they join at nothing, and so
    /// does any other pair.
    /// </summary>
    internal static BoundType? BranchJoin(BoundType first, BoundType other, ModuleAnalysis analysis) =>
        ConversionLattice.Siblings(first, other, analysis) is null
        && DeclarationJoin(first, analysis) is { } joined
        && DeclarationJoin(other, analysis) is { } otherJoined
        && ModuleAnalysis.SameType(joined, otherJoined)
            ? joined
            : null;

    /// <summary>
    /// The one type every result of a branch that no slot types lands at
    /// (#1216), judged over the whole set: their shared type; else the
    /// declaration they reach through aliases (<see cref="BranchJoin"/>);
    /// else a result's trait that every other result is a value of, so
    /// <c>bill</c>, <c>card</c> and a <c>t: Totalled</c> join at
    /// <c>Totalled</c> wherever they stand among the results. The binder,
    /// the emitter (ExpressionEmitter.UntargetedJoinOf) and the slot owner
    /// read this one answer. Null when there is none.
    /// </summary>
    internal static BoundType? CommonType(IReadOnlyList<BoundType> results, ModuleAnalysis analysis)
    {
        if (results.Count == 0 || ConversionLattice.SiblingsAmong(results, analysis) is not null)
            return null;
        if (results.All(result => ModuleAnalysis.SameType(result, results[0])))
            return results[0];
        if (DeclarationJoin(results[0], analysis) is { } joined
            && results.All(result => DeclarationJoin(result, analysis) is { } other && ModuleAnalysis.SameType(other, joined)))
        {
            return joined;
        }
        return results.FirstOrDefault(candidate =>
            TraitConformance.TraitOf(candidate, analysis) is not null
            && results.All(result => analysis.ValueFitsSlot(result, candidate)));
    }

    private static bool IfResultTypes(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders,
        List<BoundType> into)
    {
        var value = node is ExprStatement { Expression: var inner } ? inner : node;
        if (value is IfExpr conditional)
        {
            return IfResultTypes(conditional.ThenBranch, scope, types, boundTypes, analysis, binders, into)
                && IfResultTypes(conditional.ElseBranch, scope, types, boundTypes, analysis, binders, into);
        }
        if (Read(value, scope, types, boundTypes, analysis, binders) is not { } type)
            return false;
        into.Add(type);
        return true;
    }

    /// <summary>A type with every alias read through, inside each
    /// <c>Option</c> and <c>List</c> layer, when what it holds there is a
    /// declaration; null where it is a built-in, or where an alias does not
    /// resolve or names itself through a container.</summary>
    internal static BoundType? DeclarationJoin(BoundType type, ModuleAnalysis analysis) =>
        Unaliased(type, analysis, 0) is { } unaliased && Innermost(unaliased).Identity is BoundTypeIdentity.Declared
            ? unaliased
            : null;

    /// <summary>A type with every alias read through, inside each
    /// <c>Option</c>, <c>List</c> and <c>Map</c> layer, built-ins included;
    /// null where an alias does not resolve or names itself through a
    /// container.</summary>
    internal static BoundType? UnaliasedType(BoundType type, ModuleAnalysis analysis) =>
        Unaliased(type, analysis, 0);

    /// <summary>Whether a type is a <c>List</c>, an <c>Option</c>, a
    /// <c>Map</c> or a <c>Result</c> through its aliases: a container the
    /// emitter converts element by element, entry by entry, or arm by
    /// arm.</summary>
    internal static bool IsStoredContainer(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base is { } resolved
        && ConversionLattice.IsStoredContainer(resolved);

    private static BoundType Innermost(BoundType type) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" or "List" }, TypeArguments: [var argument] }
            ? Innermost(argument)
            : type;

    private static BoundType? Unaliased(BoundType type, ModuleAnalysis analysis, int depth)
    {
        if (depth > 16 || analysis.ResolveBaseType(type)?.Base is not { } baseType)
            return null;
        if (baseType is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" or "List" } container, TypeArguments: [var argument] })
        {
            return Unaliased(argument, analysis, depth + 1) is { } inner
                ? analysis.BuiltInType(container.Name, [inner], baseType.Type.Location)
                : null;
        }
        if (baseType is { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [var key, var value] })
        {
            return Unaliased(key, analysis, depth + 1) is { } innerKey && Unaliased(value, analysis, depth + 1) is { } innerValue
                ? analysis.BuiltInType("Map", [innerKey, innerValue], baseType.Type.Location)
                : null;
        }
        return baseType;
    }

    internal enum ListCompositionKind
    {
        Unknown,
        Homogeneous,
        BuiltInNumeric,
        Conflict,
    }

    internal readonly record struct ListComposition(
        ListCompositionKind Kind,
        BoundType? ElementType,
        IReadOnlyList<BoundType> ElementTypes);

    internal readonly record struct ExpressionSite(
        SourceLocation Location, SourceLocation? End, int ReceiverSegment = 0);

    /// <summary>The wildcard pattern <c>_</c> (matches every value).</summary>
    public static bool IsWildcard(AstNode pattern) =>
        pattern is IdentifierExpr { Name: "_" };

    [ThreadStatic] private static Func<AstNode, BoundType?>? _known;

    /// <summary>
    /// Answers the bound reading from the types the typing pass has already
    /// recorded, while the returned scope is open: the pass types a node's
    /// parts before the node, so the reading of a node reads its parts from
    /// the table rather than deriving them again (<see cref="Typer"/>).
    /// </summary>
    internal static IDisposable KnownTypes(Func<AstNode, BoundType?> known)
    {
        var outer = _known;
        _known = known;
        return new Restore(outer);
    }

    private sealed class Restore(Func<AstNode, BoundType?>? outer) : IDisposable
    {
        public void Dispose() => _known = outer;
    }

    /// <summary>Whether a <see cref="KnownTypes"/> scope is open on this
    /// thread: a table typed now is typed while another table answers, so it
    /// is not one to share (<see cref="TypedTables"/>).</summary>
    internal static bool KnownTypesOpen => _known is not null;

    /// <summary>
    /// The type a reader outside the typing pass asks for: the typed table's
    /// entry for the node (<see cref="TypedModule.TypeOf"/>, #1241). A node the
    /// table does not hold, one a rewrite or a rule builds to ask a question
    /// (a verify row's <c>it!</c>, a receiver split out of a dotted path), is
    /// read by the typing pass's own rules with the table answering for its
    /// parts. While the pass builds the table, its own walk answers.
    /// </summary>
    internal static BoundType? Read(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null)
    {
        if (analysis.IsTyping)
            return Synthesize(node, scope, types, boundTypes, analysis, binders);
        var typed = analysis.Typed;
        if (typed.TryGetType(node, out var type)) return type;
        using (KnownTypes(typed.TypeOf))
            return Synthesize(node, scope, types, boundTypes, analysis, binders);
    }

    internal static BoundType? Synthesize(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null)
    {
        if (_known?.Invoke(node) is { } known)
            return known;
        if (node is LiteralExpr literal)
            return DefaultLiteralTypeName(literal.Kind) is { } name
                ? analysis.BuiltInType(name, literal.Location)
                : null;

        if (node is IdentifierExpr boundId
            && boundTypes is not null
            && boundTypes.TryGetValue(boundId.Name, out var bound))
            return bound;

        if (node is IdentifierExpr id && types.TryGetValue(id.Name, out var typed))
            return analysis.BindType(typed);

        if (node is QualifiedIdentifierExpr { Parts.Count: >= 2 } examplePath
            && !scope.ContainsKey(examplePath.Parts[0])
            && binders?.Contains(examplePath.Parts[0]) != true
            && analysis.ExampleRoot(examplePath.Parts) is { } exampleRoot
            && analysis.BindType(exampleRoot.Type) is not null)
        {
            if (analysis.ExamplePathType(examplePath.Parts) is { } examplePathType)
                return analysis.Relocate(examplePathType, node.Location);
            return LastSegmentAsMember(examplePath) is { } chained
                ? Read(chained, scope, types, boundTypes, analysis, binders)
                : null;
        }

        if (node is ExprStatement wrapped)
            return Read(wrapped.Expression, scope, types, boundTypes, analysis, binders);

        if (node is MatchExpr or TableExpr)
        {
            var branchSites = BoundSites.BranchResults(node, scope, types, analysis);
            var expected = node is MatchExpr match ? match.Arms.Count : ((TableExpr)node).Rows.Count;
            if (branchSites.Count != expected) return null;
            var candidates = new List<BoundType>(branchSites.Count);
            foreach (var site in branchSites)
            {
                if (Read(
                        site.Node, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders) is not { } candidate)
                {
                    return null;
                }
                candidates.Add(candidate);
            }
            return CommonType(candidates, analysis) is { } common ? analysis.Relocate(common, node.Location) : null;
        }

        if (node is IfExpr conditional)
        {
            // A nested `if` is read through to its results, so the whole set
            // is joined (#1216): `t` beside an inner `card` / `bill` joins at
            // the trait, though the inner pair alone has no common type.
            var results = new List<BoundType>();
            return IfResultTypes(conditional, scope, types, boundTypes, analysis, binders, results)
                   && CommonType(results, analysis) is { } join
                ? analysis.Relocate(join, conditional.Location)
                : null;
        }

        if (node is WithExpr with)
        {
            var baseType = Read(
                with.Base, scope, types, boundTypes, analysis, binders);
            return baseType is null ? null : analysis.Relocate(baseType, with.Location);
        }

        if (node is BinaryExpr binary)
        {
            if (binary.Operator is "==" or "!=" or "<" or "<=" or ">" or ">="
                or "and" or "&&" or "or" or "||")
            {
                return analysis.BuiltInType("Boolean", binary.Location);
            }

            if (binary.Operator is "+" or "-" or "*")
            {
                var left = Read(
                    binary.Left, scope, types, boundTypes, analysis, binders);
                var right = Read(
                    binary.Right, scope, types, boundTypes, analysis, binders);
                return SumResult(binary.Operator, BuiltInBaseName(left, analysis), BuiltInBaseName(right, analysis))
                    is { } operationResult
                    ? analysis.BuiltInType(operationResult, binary.Location)
                    : null;
            }
        }

        // Grid operations and division preserve Rational through containers.
        if (node is RoundedExpr or BinaryExpr { Operator: "/" })
        {
            return ArithmeticResult(node, BuiltInBaseOfParts(node, scope, types, boundTypes, analysis, binders))
                is { } hostType
                ? analysis.BuiltInType(hostType, node.Location)
                : null;
        }

        if (node is UnaryExpr unary)
        {
            if (unary.Operator is "not" or "!")
                return analysis.BuiltInType("Boolean", unary.Location);
            if (unary.Operator == "-")
            {
                var operand = Read(
                    unary.Operand, scope, types, boundTypes, analysis, binders);
                var operandBase = BuiltInBaseName(operand, analysis);
                return operandBase is not null
                       && ConversionLattice.IsNumeric(operandBase)
                    ? analysis.BuiltInType(NegatedBase(operandBase)!, unary.Location)
                    : null;
            }
        }

        if (node is ListExpr { Elements.Count: > 0 } list)
        {
            var composition = ComposeList(
                list, scope, types, boundTypes, analysis, binders);
            if (composition.ElementType is { } element)
                return analysis.BuiltInType("List", [element], list.Location);
        }

        // A named payload construction through a module qualifier,
        // `L.Fig.Circle { R: n }`, is a value of the union its owner binds in
        // that module, as its positional spelling is.
        if (node is ConstructExpr construct)
            return analysis.ConstructType(construct.Type)
                   ?? (construct.Type.Name.Split('.') is { Length: >= 3 } constructParts
                       && !scope.ContainsKey(constructParts[0])
                       && binders?.Contains(constructParts[0]) != true
                           ? VariantValueBoundType(constructParts, analysis, node.Location, construct.HolderWrittenByTheRewrite)
                           : null);

        // `Some(e)` is an `Option` of the type of `e` (#1131). A constant
        // payload gives none: it takes its type from where it is read, as
        // `Some(4)` beside an `Option<Decimal>` does.
        if (node is SomeExpr some
            && !NumericNarrowingAnalyzer.IsConstant(some.Value)
            && Read(some.Value, scope, types, boundTypes, analysis, binders) is { } payload)
        {
            return analysis.BuiltInType("Option", [payload], some.Location);
        }

        // List.Repeat(value, count) is the typed empty-list seed used by folds.
        // Its element type is the value's owned type; the constructor analyzer
        // owns the arity and count-slot diagnostics.
        if (node is CallExpr repeat
            && ListBuilders.IsRepeat(repeat)
            && Read(
                repeat.Arguments[0], scope, types, boundTypes, analysis, binders) is { } repeated)
        {
            return analysis.BuiltInType("List", [repeated], repeat.Location);
        }

        if (node is IndexExpr index)
        {
            var collection = Read(index.Collection, scope, types, boundTypes, analysis, binders);
            var resolved = collection is null ? null : analysis.ResolveBaseType(collection);
            return resolved?.Base switch
            {
                { Identity: BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments.Count: 1 } listType =>
                    listType.TypeArguments[0],
                _ => null,
            };
        }

        if (node is MemberAccessExpr member)
        {
            var objectType = Read(member.Object, scope, types, boundTypes, analysis, binders);
            if (member.MemberName == "Length"
                && objectType is not null
                && analysis.ResolveBaseType(objectType)?.Base.Identity is
                    BoundTypeIdentity.BuiltIn { Name: "String" or "Bytes" or "List" or "Map" })
            {
                return analysis.BuiltInType("Integer", member.Location);
            }
            if (objectType is not null)
            {
                var ownedField = analysis.MemberTypeOf(objectType, member.MemberName)
                    ?? (member.MemberName == "Value" ? ValueOf(objectType, analysis) : null);
                if (ownedField is not null)
                    return analysis.Relocate(ownedField, member.Location);
            }
            else if (DeclaredName(member.Object, scope, analysis) is { } declaredObject)
            {
                var fieldType = ResolveMemberTypeRef(
                    TypeRef.Simple(declaredObject), member.MemberName, analysis);
                if (fieldType is not null)
                    return analysis.BindType(fieldType);
            }
        }

        if (node is CallExpr call && BytesMembers.AsMemberPath(call.Target, scope) is { } calledMember)
        {
            var receiver = Read(
                calledMember.Object, scope, types, boundTypes, analysis, binders);
            var signature = IntrinsicCallSignatures.Named(calledMember.MemberName)
                .FirstOrDefault(candidate => candidate.Arity == call.Arguments.Count);
            if (signature is not null)
            {
                var intrinsicResult = IntrinsicCallSignatures.ResultOf(signature,
                    receiver is null
                        ? null
                        : IntrinsicCallSignatures.ResolveReceiver(signature, receiver, analysis),
                    call.Location,
                    analysis);
                if (intrinsicResult is not null) return intrinsicResult;
            }

            if (TemporalResult(receiver, calledMember.MemberName, call.Arguments.Count, call.Location, analysis)
                is { } temporalResult)
                return temporalResult;

            if (receiver is not null
                && IntrinsicCallSignatures.KeyedResult(
                    receiver, calledMember.MemberName, call.Arguments.Count, call.Location, analysis)
                    is { } keyedResult)
                return keyedResult;

            if (BytesMembers.Of(calledMember.MemberName) is { } bytesMember
                && bytesMember.Arity == call.Arguments.Count
                && BytesMembers.ReceiverIsAByteString(calledMember.Object, scope, analysis)
                && BytesMembers.ResultTypeOf(calledMember.MemberName, call.Location, analysis) is { } bytesResult)
                return bytesResult;

            if (CollectionIntrinsicBoundResult(
                    call, calledMember, call.Arguments, called: true,
                    scope, types, boundTypes, analysis, binders) is { } collectionResult)
                return collectionResult;

            // The call form of a zero-argument member gives what its parenless
            // form gives (#1105): `r.Text()` is typed as `r.Text`. The call
            // form is TRULIC2175 (#1249), and typing it keeps that report the
            // only one.
            if (call.Arguments.Count == 0
                && IntrinsicMemberCalls.ZeroArgument(calledMember.MemberName)
                && Read(calledMember, scope, types, boundTypes, analysis, binders) is { } parenless)
                return analysis.Relocate(parenless, call.Location);
        }

        if (BytesMembers.AsMemberPath(node, scope) is { } propertyMember)
        {
            var signature = IntrinsicCallSignatures.Named(propertyMember.MemberName)
                .FirstOrDefault(candidate => candidate.Arity == 0 && candidate.AllowsProperty);
            if (signature is not null)
            {
                var receiver = Read(propertyMember.Object, scope, types, boundTypes, analysis, binders);
                var intrinsicResult = IntrinsicCallSignatures.ResultOf(signature,
                    receiver is null
                        ? null
                        : IntrinsicCallSignatures.ResolveReceiver(signature, receiver, analysis),
                    node.Location,
                    analysis);
                if (intrinsicResult is not null) return intrinsicResult;
            }

            // Asked only for a name a time type carries, so the receiver is
            // not typed a second time on every other path.
            if (TemporalMembers.ReceiversCarrying(propertyMember.MemberName).Count > 0
                && TemporalResult(
                    Read(propertyMember.Object, scope, types, boundTypes, analysis, binders),
                    propertyMember.MemberName, 0, node.Location, analysis) is { } temporalComponent)
                return temporalComponent;

            if (CollectionIntrinsicBoundResult(
                    node, propertyMember, Array.Empty<AstNode>(), called: false,
                    scope, types, boundTypes, analysis, binders) is { } collectionResult)
                return collectionResult;
        }

        if (node is CallExpr { Target: MemberAccessExpr ufcsTarget } ufcsCall
            && Read(ufcsTarget.Object, scope, types, boundTypes, analysis, binders) is { } ufcsReceiver
            && analysis.UfcsCallResultType(
                ufcsTarget, ufcsCall.Arguments.Count, ufcsReceiver, node.Location) is { } ufcsResult)
        {
            return ufcsResult;
        }

        if (node is CallExpr aliasCall
            && analysis.AliasCall(aliasCall.Target, binders) is { } aliasPlan)
            return analysis.Relocate(aliasPlan.ResultType, node.Location);

        if (node is CallExpr regularCall && analysis.CallReturnTypeRef(regularCall.Target) is { } result)
            return analysis.BindType(result) is { } callResult
                ? analysis.Relocate(callResult, node.Location)
                : null;

        if (node is CallExpr foreignCall && analysis.DeclaredCallReturnType(foreignCall.Target) is { } foreignResult)
            return analysis.Relocate(foreignResult, node.Location);

        if (node is QualifiedIdentifierExpr { Parts.Count: > 0 } qualified
            && binders?.Contains(qualified.Parts[0]) == true
            && !scope.ContainsKey(qualified.Parts[0]))
            return null;

        if (node is QualifiedIdentifierExpr { Parts.Count: >= 2 } valuePath
            && scope.ContainsKey(valuePath.Parts[0])
            && BoundValuePath(valuePath, types, boundTypes, analysis) is { } pathType)
            return analysis.Relocate(pathType, node.Location);

        if (node is QualifiedIdentifierExpr variantValue
            && !scope.ContainsKey(variantValue.Parts[0])
            && VariantValueBoundType(variantValue.Parts, analysis, node.Location) is { } variantType)
        {
            return variantType;
        }

        // A module-qualified payload construction, `L.Fig.Circle(n)`, is a
        // value of the union its owner binds in that module, which an import
        // list may leave out here; one through an alias, `LFig.Circle(n)`, of
        // the union the alias renames, whatever this module declares under
        // that union's name. A function call never has three segments ending
        // in a variant of a type the prefix binds, nor an alias for a head.
        if (node is CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: >= 2 } construction }
            && (construction.Parts.Count >= 3
                || analysis.BindType(TypeRef.Simple(construction.Parts[0], node.Location)) is { } head
                   && analysis.ResolveBaseType(head) is { AliasHops: > 0 })
            && !scope.ContainsKey(construction.Parts[0])
            && binders?.Contains(construction.Parts[0]) != true
            && VariantValueBoundType(construction.Parts, analysis, node.Location) is { } constructedType)
        {
            return constructedType;
        }

        if (DeclaredName(node, scope, analysis) is { } declared
            && analysis.BindType(TypeRef.Simple(declared, node.Location)) is { } named
            && !OpenContainer(named))
            return named;
        return node is QualifiedIdentifierExpr longer && LastSegmentAsMember(longer) is { } lastMember
            ? Read(lastMember, scope, types, boundTypes, analysis, binders)
            : null;
    }

    private static BoundType? BoundValuePath(
        QualifiedIdentifierExpr path,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        var head = path.Parts[0];
        var current = boundTypes is not null && boundTypes.TryGetValue(head, out var owned)
            ? owned
            : types.TryGetValue(head, out var declared) ? analysis.BindType(declared) : null;
        if (current is null) return null;
        for (var index = 1; index < path.Parts.Count; index++)
        {
            current = analysis.MemberTypeOf(current, path.Parts[index])
                ?? (path.Parts[index] == "Value" ? ValueOf(current, analysis) : null);
            if (current is null) return null;
        }
        return current;
    }

    /// <summary>
    /// What <c>x.Value</c> reads when <paramref name="receiver"/> declares no
    /// field of that name: an alias reads its base (<see cref="AliasValue"/>);
    /// an <c>Option</c> itself reads its payload, which a guard must prove is
    /// there (OptionPresence, #1360). A <c>Result</c> has no <c>Value</c>.
    /// </summary>
    private static BoundType? ValueOf(BoundType receiver, ModuleAnalysis analysis) =>
        AliasValue(receiver, "Value", analysis)
        ?? (analysis.ResolveBaseType(receiver) is
                { Base: { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var held] } }
            ? held
            : null);

    /// <summary>
    /// The result of a time member (<see cref="TemporalMembers"/>) on a
    /// receiver of bound type <paramref name="receiver"/>, so the bound
    /// reading types <c>d.plusClamping(span)</c> and <c>d.Year</c> without a
    /// declared name for <c>d</c>. A member that can reject, a member a
    /// declaration owns and a result the module rebinds give none.
    /// </summary>
    private static BoundType? TemporalResult(
        BoundType? receiver, string member, int arity, SourceLocation location, ModuleAnalysis analysis) =>
        receiver is not null
        && TemporalMembers.Of(BuiltInBaseName(receiver, analysis), member) is { Rejects: null } temporal
        && temporal.Arity == arity
        && analysis.MemberDeclaredTypeName(receiver.Type.Name, member) is null
        && !analysis.RebindsBuiltInName(temporal.Result)
            ? analysis.BuiltInType(temporal.Result, location)
            : null;

    /// <summary>
    /// A dotted name with an intrinsic after its head, read as a member access
    /// on the path before its last segment (#1036). Each segment after the
    /// head is a member access, and an intrinsic is no declared member, so the
    /// member index alone cannot type <c>Holder.Sample.Items.Head</c>. Read
    /// this way, the member-access reading above types each segment with the
    /// result of the one before it, as it does for <c>xs.Head</c>.
    /// </summary>
    private static MemberAccessExpr? LastSegmentAsMember(QualifiedIdentifierExpr path) =>
        path.Parts.Count >= 2 && path.Parts.Skip(1).Any(IntrinsicMemberCalls.IsReserved)
            ? new MemberAccessExpr(
                path.Parts.Count == 2
                    ? new IdentifierExpr(path.Parts[0], path.Location)
                    : path.Prefix(path.Parts.Count - 1),
                path.Parts[^1],
                path.Location) { End = path.End, MemberSpan = path.PartSpan(path.Parts.Count - 1) }
            : null;

    /// <summary>
    /// Whether the bound reading answers the type of <paramref name="node"/>
    /// for a consumer that also has a reading of its own. With
    /// <paramref name="analysis"/>, it also claims a call of an alias that does
    /// not reject: <c>A(v)</c> is a value of <c>A</c> (#1141).
    /// </summary>
    public static bool OwnsBoundResult(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis? analysis = null)
    {
        if (node is IfExpr or MatchExpr or TableExpr or WithExpr
            or BinaryExpr or UnaryExpr or ListExpr) return true;
        if (analysis is not null
            && node is CallExpr aliasCall
            && analysis.AliasCall(aliasCall.Target, new HashSet<string>(scope.Keys, StringComparer.Ordinal)) is { } plan
            && ModuleAnalysis.SameType(plan.ResultType, plan.AliasType))
        {
            return true;
        }
        var target = node is CallExpr call ? call.Target : node;
        var member = BytesMembers.AsMemberPath(target, scope);
        return member is not null
               && (IntrinsicCallSignatures.Named(member.MemberName).Count > 0
                   || IntrinsicCallSignatures.CollectionOperation(member.MemberName) is not null
                   || node is CallExpr && IntrinsicCallSignatures.HasKeyedResult(member.MemberName));
    }

    /// <summary>
    /// Whether <paramref name="type"/> is a built-in value that is no scalar:
    /// a generic container, or a map's entry (#1103). Arithmetic and the
    /// relational operators refuse one.
    /// </summary>
    internal static bool IsAggregateBuiltIn(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn builtIn
        && (SymbolTable.BuiltInGenericArities.ContainsKey(builtIn.Name) || builtIn.Name == MapEntry.TypeName);

    /// <summary>
    /// The name an arithmetic table reads for a value of
    /// <paramref name="type"/> when it is an aggregate: its whole base type,
    /// such as <c>List&lt;Integer&gt;</c>, spelled by
    /// <see cref="MapEntry.SpellAggregate"/> so that the built-in entry has a
    /// head no declaration can write. Null for any other type.
    /// </summary>
    internal static string? AggregateName(BoundType type, ModuleAnalysis analysis) =>
        IsAggregateBuiltIn(type, analysis) && analysis.ResolveBaseType(type) is { Base: var baseType }
            ? MapEntry.SpellAggregate(baseType)
            : null;

    /// <summary>
    /// Whether an arithmetic operand name is an aggregate: a built-in generic
    /// container (<c>List</c>, or a whole type such as
    /// <c>List&lt;Integer&gt;</c>), or a map's entry, which
    /// <see cref="AggregateName"/> heads <see cref="MapEntry.AggregateHead"/>.
    /// </summary>
    internal static bool IsAggregateName(string? name)
    {
        if (name is null) return false;
        var open = name.IndexOf('<');
        var head = open < 0 ? name : name.Substring(0, open);
        return SymbolTable.BuiltInGenericArities.ContainsKey(head)
            || open > 0 && head == MapEntry.AggregateHead;
    }

    /// <summary>
    /// The name a rule reads for <paramref name="operand"/> in a typed scope:
    /// its declared base, or the aggregate name of its bound type where the
    /// declared reading has none. A whole map entry is named only this way,
    /// because a name-keyed scope records no name for it
    /// (<see cref="ScopeName(BoundType)"/>).
    /// </summary>
    internal static string? BaseOrAggregateName(
        AstNode operand, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        BaseTypeOf(operand, scope, analysis)
        ?? (BoundTypeOf(operand, scope, analysis) is { } bound ? AggregateName(bound, analysis) : null);

    /// <summary>
    /// The name an arithmetic rule reads for <paramref name="operand"/> at
    /// <paramref name="site"/>: an aggregate's whole bound type, or else the
    /// operand's base name. The bound type is the one that names an entry,
    /// because a name-keyed scope records none (<see cref="ScopeName(BoundType)"/>).
    /// </summary>
    internal static string? ArithmeticOperand(AstNode operand, BoundSite site, ModuleAnalysis analysis) =>
        AggregateOperand(operand, site, analysis) ?? BaseTypeOf(operand, site.Scope, analysis);

    /// <summary>
    /// The operand pair an arithmetic rule reads at <paramref name="site"/>:
    /// <see cref="OperandBaseTypes"/>, with an aggregate named as
    /// <see cref="ArithmeticOperand"/> names it.
    /// </summary>
    internal static (string? Left, string? Right) ArithmeticOperands(
        BinaryExpr node, BoundSite site, ModuleAnalysis analysis)
    {
        var (left, right) = OperandBaseTypes(node, site.Scope, analysis);
        return (AggregateOperand(node.Left, site, analysis) ?? left,
            AggregateOperand(node.Right, site, analysis) ?? right);
    }

    /// <summary>
    /// The built-in base a value's BOUND type resolves to, which is the type
    /// the emitter reads for it (<see cref="ForEmission(ModuleDecl, ModuleAnalysis)"/>).
    /// A rule that must agree with the emitted C# reads this, not the
    /// name-keyed guess.
    /// </summary>
    internal static string? BoundBuiltInBase(AstNode node, BoundSite site, ModuleAnalysis analysis) =>
        BoundBuiltInBase(node, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);

    internal static string? BoundBuiltInBase(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders) =>
        Read(node, scope, types, boundTypes, analysis, binders) is { } bound
        && analysis.ResolveBaseType(bound)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var name } }
            ? name
            : null;

    private static string? AggregateOperand(AstNode operand, BoundSite site, ModuleAnalysis analysis) =>
        Read(operand, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders) is { } bound
            ? AggregateName(bound, analysis)
            : null;

    /// <summary>
    /// The name a name-keyed scope records for a value of
    /// <paramref name="type"/>. A built-in that no declaration can name, a
    /// map's entry (#1103), records the empty name: the value is bound there,
    /// and only its bound type types it. A module's own declaration of that
    /// name then cannot capture it.
    /// </summary>
    internal static string ScopeName(BoundType type) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: var name }
        && !SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true)
            ? string.Empty
            : type.Type.Name;

    /// <inheritdoc cref="ScopeName(BoundType)"/>
    internal static string ScopeName(TypeRef type, ModuleAnalysis analysis) =>
        analysis.BindType(type) is { } bound ? ScopeName(bound) : type.Name;

    /// <summary>A built-in container a bare name gives with no element: a
    /// name-keyed reading of <c>List&lt;Integer&gt;</c> is <c>List</c>, which
    /// is no type a value has.</summary>
    internal static bool OpenContainer(BoundType type) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Option" or "Map" or "Set" or "Result" }, TypeArguments.Count: 0 };

    internal static string? BuiltInBaseName(BoundType? type, ModuleAnalysis analysis) =>
        type is not null
        && analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn builtIn
            ? builtIn.Name
            : null;

    internal static ListComposition ComposeList(
        ListExpr list,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null,
        IReadOnlyDictionary<AstNode, BoundType?>? joinTypes = null)
    {
        if (list.Elements.Count == 0)
            return new ListComposition(
                ListCompositionKind.Unknown, null, Array.Empty<BoundType>());

        var elements = new List<BoundType>(list.Elements.Count);
        foreach (var item in list.Elements)
        {
            // A result the join gives no type (an open one beside results
            // that disagree) has none here either.
            var type = joinTypes is not null && joinTypes.TryGetValue(item, out var joined)
                ? joined
                : Read(item, scope, types, boundTypes, analysis, binders);
            if (type is null)
                return new ListComposition(
                    ListCompositionKind.Unknown, null, elements);
            elements.Add(type);
        }

        var first = elements[0];
        if (elements.Skip(1).All(candidate => ModuleAnalysis.SameType(first, candidate)))
        {
            return new ListComposition(
                ListCompositionKind.Homogeneous,
                analysis.Relocate(first, list.Location),
                elements);
        }

        if (elements.All(type => type.Identity is BoundTypeIdentity.BuiltIn { Name: "Integer" or "Decimal" or "Rational" }))
        {
            var result = elements.Any(type => type.Identity is BoundTypeIdentity.BuiltIn { Name: "Rational" }) ? "Rational" : elements.Any(type =>
                type.Identity is BoundTypeIdentity.BuiltIn { Name: "Decimal" })
                ? "Decimal"
                : "Integer";
            return new ListComposition(
                ListCompositionKind.BuiltInNumeric,
                analysis.BuiltInType(result, list.Location),
                elements);
        }

        return new ListComposition(ListCompositionKind.Conflict, null, elements);
    }

    internal static IReadOnlyDictionary<ExpressionSite, BoundType> NumericListElementTargets(
        ModuleDecl module,
        ModuleAnalysis analysis)
    {
        var results = new Dictionary<ExpressionSite, BoundType>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            foreach (var site in BoundSites.Collect(root, analysis, node => node is ListExpr))
            {
                var list = (ListExpr)site.Node;
                var composition = ComposeList(
                    list, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
                if (composition.Kind == ListCompositionKind.BuiltInNumeric
                    && composition.ElementType is { } element)
                {
                    results[new ExpressionSite(list.Location, list.End)] = element;
                }
            }
        }
        return results;
    }

    /// <summary>
    /// The declared type of each expression that code generation can place
    /// against a target type. The source location is stable across the C#
    /// rewrite, so the emitter can consume the binder's conversion plan
    /// without rebuilding expression scope or alias chains.
    /// </summary>
    internal static IReadOnlyDictionary<ExpressionSite, BoundType> ForEmission(
        ModuleDecl module,
        ModuleAnalysis analysis)
    {
        var results = new Dictionary<ExpressionSite, BoundType>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
            RecordEmissionTypes(root, analysis, results);
        return results;
    }

    /// <summary>
    /// The expression types for one emitter-created root. The emitter supplies
    /// the root's scope; this owner retains all type and receiver resolution.
    /// </summary>
    internal static IReadOnlyDictionary<ExpressionSite, BoundType> ForEmission(
        ExpressionRoot root,
        ModuleAnalysis analysis)
    {
        var results = new Dictionary<ExpressionSite, BoundType>();
        RecordEmissionTypes(root, analysis, results);
        return results;
    }

    private static void RecordEmissionTypes(
        ExpressionRoot root,
        ModuleAnalysis analysis,
        Dictionary<ExpressionSite, BoundType> results)
    {
        foreach (var site in BoundSites.Collect(root, analysis, IsExpression))
        {
            var type = Read(
                site.Node, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
            var key = new ExpressionSite(site.Node.Location, site.Node.End);
            if (type is not null && !results.ContainsKey(key))
                results.Add(key, type);
            if (site.Node is QualifiedIdentifierExpr path)
            {
                for (var index = 1; index < path.Parts.Count; index++)
                {
                    AstNode receiver = index == 1
                        ? new IdentifierExpr(path.Parts[0], path.Location)
                        : new QualifiedIdentifierExpr([.. path.Parts.Take(index)], path.Location);
                    RecordReceiver(receiver, index);
                }
            }
            else if (site.Node is MemberAccessExpr member)
            {
                RecordReceiver(member.Object, 1);
            }

            void RecordReceiver(AstNode receiver, int segment)
            {
                var receiverType = Read(
                    receiver, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);
                if (receiverType is not null)
                    results[new ExpressionSite(site.Node.Location, site.Node.End, segment)] = receiverType;
            }
        }
    }

    internal static IReadOnlyDictionary<ExpressionSite, BoundAliasCall> AliasCallsForEmission(
        ModuleDecl module,
        ModuleAnalysis analysis)
    {
        var results = new Dictionary<ExpressionSite, BoundAliasCall>();
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            foreach (var site in BoundSites.CollectEvaluated(root, analysis, node => node is CallExpr))
            {
                var call = (CallExpr)site.Node;
                if (analysis.AliasCall(call.Target, site.Binders) is { } plan)
                    results[new ExpressionSite(call.Location, call.End)] = plan;
            }
        }
        return results;
    }

    private static bool IsExpression(AstNode node) => node is
        LiteralExpr or IdentifierExpr or QualifiedIdentifierExpr or BinaryExpr
        or UnaryExpr or CallExpr or MemberAccessExpr or IndexExpr or WithExpr
        or MatchExpr or TableExpr or ConstructExpr or SomeExpr or NoneExpr
        or IfExpr or ListExpr or RoundedExpr or LambdaExpr or ExprStatement;

    private static BoundType? CollectionIntrinsicBoundResult(
        AstNode node,
        MemberAccessExpr member,
        IReadOnlyList<AstNode> arguments,
        bool called,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        var contract = IntrinsicCallSignatures.CollectionOperation(member.MemberName);
        if (contract is null
            || !IntrinsicCallSignatures.Accepts(contract, arguments.Count)
            || !called && !contract.AllowsProperty)
            return null;
        var receiver = Read(member.Object, scope, types, boundTypes, analysis, binders);
        var resolved = receiver is null
            ? null
            : IntrinsicCallSignatures.ResolveCollectionReceiver(contract, receiver, analysis);
        if (resolved is null) return null;
        return contract.ResultKind switch
        {
            CollectionResultKind.Receiver =>
                analysis.Relocate(resolved.Base, node.Location),
            CollectionResultKind.Walk =>
                IntrinsicCallSignatures.WalkResult(resolved, node.Location, analysis),
            CollectionResultKind.LambdaList
                when resolved.Element is { } element
                     && contract.ResultArgumentIndex >= 0
                     && contract.ResultArgumentIndex < arguments.Count
                     && arguments[contract.ResultArgumentIndex] is LambdaExpr lambda
                     && LambdaBoundResult(lambda, element, scope, types, boundTypes, analysis, binders) is { } result =>
                analysis.BuiltInType("List", [result], node.Location),
            CollectionResultKind.StringList =>
                analysis.BuiltInType("List",
                    [analysis.BuiltInType("String", node.Location)], node.Location),
            CollectionResultKind.MapKeys when resolved.MapKey is { } key =>
                analysis.BuiltInType("List", [key], node.Location),
            CollectionResultKind.MapValues when resolved.MapValue is { } value =>
                analysis.BuiltInType("List", [value], node.Location),
            CollectionResultKind.FoldSeed
                when contract.ResultArgumentIndex >= 0
                     && contract.ResultArgumentIndex < arguments.Count =>
                analysis.FoldSlotOf(node)
                ?? FoldAccumulator(
                    arguments, contract, resolved.Element, target: null,
                    scope, types, boundTypes, analysis, binders),
            CollectionResultKind.ReduceElement when resolved.Element is { } element =>
                analysis.Relocate(element, node.Location),
            CollectionResultKind.Boolean =>
                analysis.BuiltInType("Boolean", node.Location),
            CollectionResultKind.Integer =>
                analysis.BuiltInType("Integer", node.Location),
            // A nonnumeric selector stays untyped so the call rule can report TRULIC2120.
            CollectionResultKind.NumericSelector
                when resolved.Element is { } element
                     && contract.ResultArgumentIndex >= 0
                     && contract.ResultArgumentIndex < arguments.Count
                     && arguments[contract.ResultArgumentIndex] is LambdaExpr selector
                     && LambdaBoundResult(selector, element, scope, types, boundTypes, analysis, binders) is { } selected
                     && SumWidth(selected, analysis) is { } width =>
                analysis.BuiltInType(width, node.Location),
            CollectionResultKind.ElementOption when resolved.Element is { } element =>
                analysis.BuiltInType("Option", [element], node.Location),
            _ => null,
        };
    }

    /// <summary>A total uses the selector's resolved base and the addition
    /// policy in <see cref="SumResult"/>; an alias refinement does not survive addition.</summary>
    internal static string? SumWidth(BoundType selected, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(selected)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: var name }
        && ConversionLattice.IsNumeric(name)
            ? SumResult("+", name, name)
            : null;

    private static BoundType? LambdaBoundResult(
        LambdaExpr lambda,
        BoundType parameterType,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        var lambdaScope = scope.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        lambdaScope[lambda.Parameter] = ScopeName(parameterType);
        var lambdaTypes = types.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        lambdaTypes[lambda.Parameter] = parameterType.Type;
        var lambdaBoundTypes = boundTypes?.ToDictionary(
            pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
            ?? new Dictionary<string, BoundType>(StringComparer.Ordinal);
        lambdaBoundTypes[lambda.Parameter] = parameterType;
        var lambdaBinders = binders is null
            ? null
            : new HashSet<string>(binders, StringComparer.Ordinal) { lambda.Parameter };
        return Read(
            lambda.Body, lambdaScope, lambdaTypes, lambdaBoundTypes, analysis, lambdaBinders);
    }

    /// <summary>A nonliteral seed keeps its type; a whole literal can capture
    /// its explicit slot. Without a slot, <see cref="FoldCallbackResult"/> determines numeric widening.</summary>
    internal static BoundType? FoldAccumulator(
        IReadOnlyList<AstNode> arguments,
        CollectionOperationContract contract,
        BoundType? element,
        BoundType? target,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        if (contract.SeedArgumentIndex < 0 || contract.SeedArgumentIndex >= arguments.Count)
            return null;
        var seed = arguments[contract.SeedArgumentIndex];
        if (!IsIntegerLiteralSeed(seed))
            return Read(seed, scope, types, boundTypes, analysis, binders);
        if (target is not null)
            return target;
        var integer = analysis.BuiltInType("Integer", seed.Location);
        return FoldCallbackResult(arguments, contract, integer, element, scope, types, boundTypes, analysis, binders)
            is { Identity: BoundTypeIdentity.BuiltIn { Name: "Decimal" or "Rational" } } wider
            ? wider
            : integer;
    }

    /// <summary>The type a <c>fold</c>'s curried callback gives over
    /// <paramref name="accumulator"/> and <paramref name="element"/>, or null
    /// where it does not type.</summary>
    internal static BoundType? FoldCallbackResult(
        IReadOnlyList<AstNode> arguments,
        CollectionOperationContract contract,
        BoundType accumulator,
        BoundType? element,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        if (contract.CallbackArgumentIndex < 0 || contract.CallbackArgumentIndex >= arguments.Count
            || arguments[contract.CallbackArgumentIndex] is not LambdaExpr { Body: LambdaExpr inner } outer)
            return null;
        var outerScope = scope.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        outerScope[outer.Parameter] = ScopeName(accumulator);
        var outerTypes = types.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        outerTypes[outer.Parameter] = accumulator.Type;
        var outerBound = boundTypes?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
            ?? new Dictionary<string, BoundType>(StringComparer.Ordinal);
        outerBound[outer.Parameter] = accumulator;
        var outerBinders = binders is null
            ? null
            : new HashSet<string>(binders, StringComparer.Ordinal) { outer.Parameter };
        return element is null
            ? null
            : LambdaBoundResult(inner, element, outerScope, outerTypes, outerBound, analysis, outerBinders);
    }

    /// <summary>
    /// The accumulator of a <c>fold</c> whose seed is no integer literal, and
    /// the body of its curried callback with the scope it is read in: the
    /// accumulator and the element bound. The accumulator is
    /// <paramref name="target"/> when a slot gives the seed its type, as the
    /// emitter lowers a list seed at a list slot, else the seed's own type.
    /// Null where the call is no such fold or a part does not type.
    /// </summary>
    internal static (BoundType Accumulator, FoldCallbackBody Step)? FoldStep(
        CallExpr call,
        BoundType? target,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        if (BytesMembers.AsMemberPath(call.Target, scope) is not { } member
            || IntrinsicCallSignatures.CollectionOperation(member.MemberName) is not
                { ResultKind: CollectionResultKind.FoldSeed } contract
            || !IntrinsicCallSignatures.Accepts(contract, call.Arguments.Count)
            || contract.SeedArgumentIndex < 0 || contract.SeedArgumentIndex >= call.Arguments.Count
            || IsIntegerLiteralSeed(call.Arguments[contract.SeedArgumentIndex])
            || contract.CallbackArgumentIndex < 0 || contract.CallbackArgumentIndex >= call.Arguments.Count
            || call.Arguments[contract.CallbackArgumentIndex] is not LambdaExpr { Body: LambdaExpr inner } outer
            || (target ?? analysis.FoldSlotOf(call) ?? Read(
                    call.Arguments[contract.SeedArgumentIndex], scope, types, boundTypes, analysis, binders))
                is not { } accumulator
            || Read(member.Object, scope, types, boundTypes, analysis, binders) is not { } receiver
            || IntrinsicCallSignatures.ResolveCollectionReceiver(contract, receiver, analysis)?.Element is not { } element)
        {
            return null;
        }
        return (accumulator, FoldCallbackIn(outer, inner, accumulator, element, scope, types, boundTypes, binders));
    }

    private static FoldCallbackBody FoldCallbackIn(
        LambdaExpr outer,
        LambdaExpr inner,
        BoundType accumulator,
        BoundType element,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ISet<string>? binders)
    {
        var callbackScope = scope.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var callbackTypes = types.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var callbackBound = boundTypes?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
            ?? new Dictionary<string, BoundType>(StringComparer.Ordinal);
        foreach (var (name, type) in new[] { (outer.Parameter, accumulator), (inner.Parameter, element) })
        {
            callbackScope[name] = ScopeName(type);
            callbackTypes[name] = type.Type;
            callbackBound[name] = type;
        }
        var callbackBinders = binders is null
            ? null
            : new HashSet<string>(binders, StringComparer.Ordinal) { outer.Parameter, inner.Parameter };
        return new FoldCallbackBody(inner.Body, callbackScope, callbackTypes, callbackBound, callbackBinders);
    }

    /// <summary>An integer literal, seen through numeric negation: the seed
    /// shapes that take their type from a slot.</summary>
    internal static bool IsIntegerLiteralSeed(AstNode node) => node switch
    {
        LiteralExpr { Kind: LiteralKind.Integer } => true,
        UnaryExpr { Operator: "-", Operand: LiteralExpr { Kind: LiteralKind.Integer } } => true,
        _ => false,
    };

    /// <summary>The body of a <c>fold</c>'s curried callback and the scope it
    /// is read in: the accumulator and the element bound.</summary>
    internal sealed record FoldCallbackBody(
        AstNode Body,
        IReadOnlyDictionary<string, string> Scope,
        IReadOnlyDictionary<string, TypeRef> Types,
        IReadOnlyDictionary<string, BoundType> BoundTypes,
        ISet<string>? Binders);

    public static IReadOnlyList<TypeRef?> CollectionLambdaParameterTypes(
        CallExpr call,
        int argumentIndex,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        ModuleAnalysis analysis) =>
        CollectionLambdaParameterBoundTypes(call, argumentIndex, scope, types, null, analysis)
            .Select(type => type?.Type)
            .ToList();

    public static IReadOnlyList<BoundType?> CollectionLambdaParameterBoundTypes(
        CallExpr call,
        int argumentIndex,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        var member = ResolveMemberPath(call.Target, scope, types, analysis);
        if (member is null) return Array.Empty<BoundType?>();
        var contract = IntrinsicCallSignatures.CollectionOperation(member.MemberName);
        if (contract is null
            || !IntrinsicCallSignatures.Accepts(contract, call.Arguments.Count)
            || contract.CallbackArgumentIndex != argumentIndex)
            return Array.Empty<BoundType?>();
        var receiver = Read(member.Object, scope, types, boundTypes, analysis);
        var resolved = receiver is null
            ? null
            : IntrinsicCallSignatures.ResolveCollectionReceiver(contract, receiver, analysis);
        if (resolved?.Element is not { } element) return Array.Empty<BoundType?>();
        return contract.CallbackKind switch
        {
            CollectionCallbackKind.Element => [element],
            // A seed that types as nothing, such as `None`, leaves the
            // accumulator untyped and the element still typed (#1213).
            CollectionCallbackKind.Fold
                when contract.SeedArgumentIndex >= 0
                     && contract.SeedArgumentIndex < call.Arguments.Count =>
                [analysis.FoldSlotOf(call)
                 ?? FoldAccumulator(
                     call.Arguments, contract, element, target: null,
                     scope, types, boundTypes, analysis, binders: null), element],
            CollectionCallbackKind.Reduce => [element, element],
            _ => Array.Empty<BoundType?>(),
        };
    }

    internal static BoundType? CollectionLambdaResult(
        LambdaExpr lambda,
        BoundType parameterType,
        BoundSite site,
        ModuleAnalysis analysis) =>
        LambdaBoundResult(
            lambda, parameterType, site.Scope, site.Types, site.BoundTypes,
            analysis, site.Binders);

    public static MemberAccessExpr? ResolveMemberPath(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        ModuleAnalysis analysis)
    {
        if (node is MemberAccessExpr member) return member;
        if (node is not QualifiedIdentifierExpr { Parts.Count: >= 2 } path) return null;
        AstNode receiver = path.Parts.Count == 2
            ? new IdentifierExpr(path.Parts[0], path.Location)
            : path.Prefix(path.Parts.Count - 1);
        return Read(receiver, scope, types, null, analysis) is null
            ? null
            : new MemberAccessExpr(receiver, path.Parts[^1], path.Location)
            {
                End = path.End, MemberSpan = path.PartSpan(path.Parts.Count - 1),
            };
    }

    /// <summary>Whether a dotted name ending in <c>Text</c> reads a member a
    /// declaration gives its prefix — a field, or a case or an example of a
    /// type — rather than the rendering every value carries. The declared
    /// member wins (#1249).</summary>
    private static bool ReadsDeclaredText(
        QualifiedIdentifierExpr path, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (path.Parts.Count == 2 && !scope.ContainsKey(path.Parts[0]))
            return VariantValueUnion(path.Parts, analysis) is not null || analysis.ExampleRoot(path.Parts) is not null;
        AstNode prefix = path.Parts.Count == 2
            ? new IdentifierExpr(path.Parts[0], path.Location)
            : path with { Parts = [.. path.Parts.Take(path.Parts.Count - 1)] };
        return DeclaredName(prefix, scope, analysis) is { } owner && ResolveMember(owner, "Text", analysis) is not null;
    }

    /// <summary>Names an expression through its binding scope without contextual coercion.
    /// Numeric results use <see cref="SumResult"/> and <see cref="ArithmeticResult"/>; unresolved forms stay unknown.</summary>
    private static string? DeclaredName(
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        switch (node)
        {
            case IdentifierExpr id:
                // A binder the scope records with an EMPTY declared type is
                // bound and not typed here. An empty string is not a type name.
                // Reading it as one refused `.in(zone)` inside a forall row,
                // over a receiver whose type nothing had read.
                return scope.TryGetValue(id.Name, out var t) && t.Length > 0 ? t : null;
            // The `.Text` intrinsic yields String for EVERY receiver, so it is
            // typed before the member index is consulted — the index answers for
            // declared fields, and `.Text` is not one. Typing it is what lets an
            // explicit rendering compose with concatenation: `s.Label + s.At.Text`
            // must read as String + String, which is the whole point of the
            // replacement TRULIC2106 points at.
            case MemberAccessExpr { MemberName: "Text" } rendering
                when DeclaredName(rendering.Object, scope, analysis) is not { } renderedType
                     || ResolveMember(renderedType, "Text", analysis) is null:
                return Synthesised("String", analysis);
            // A zero-argument member of a byte string — `d.Reverse`,
            // `d.Length`. Ordered before the member reading below, which
            // answers from the declaration index and knows nothing of the
            // scalar's own members. Without it a chained `d.Reverse.take(1)`
            // cannot type its receiver, so the outer member takes the
            // collection lowering and hands back a list (CS0029).
            case MemberAccessExpr or QualifiedIdentifierExpr
                when BytesMembers.AsMemberPath(node, scope) is { } bytesMember
                     && BytesMembers.Of(bytesMember.MemberName) is { Arity: 0 }
                     && BytesMembers.ScalarResultOf(bytesMember.MemberName) is { } zeroResult
                     && BytesMembers.ReceiverIsAByteString(bytesMember.Object, scope, analysis):
                return Synthesised(zeroResult, analysis);
            case MemberAccessExpr m:
            {
                var objType = DeclaredName(m.Object, scope, analysis);
                return objType is null ? null : ResolveMember(objType, m.MemberName, analysis);
            }
            case QualifiedIdentifierExpr q when q.Parts.Count >= 1:
            {
                // A head that is a value roots a member path; a head that is
                // NOT in scope may instead name a visible union/error whose
                // variant the next segment spells — a nullary variant VALUE
                // (`Channel.RowFailure`), which denotes a value of the UNION.
                // NOTE: the scope is this resolver's binding authority, and a
                // caller whose scope under-reports binders (BoundSite.Scope
                // drops unowned lambda params and unresolvable arm bindings —
                // see the binder notes) inherits that gap here: a dropped binder named
                // like a union reads as "not a value" and resolves as the
                // union. Callers owning such scopes must decline upstream.
                if (q.Parts[q.Parts.Count - 1] == "Text" && !ReadsDeclaredText(q, scope, analysis))
                    return Synthesised("String", analysis);
                if (!scope.TryGetValue(q.Parts[0], out var cur))
                {
                    if (analysis.ExampleRoot(q.Parts) is { } exampleRoot)
                    {
                        // A spelled generic example reads its members through
                        // the instantiation, never the bare declaration's `T`.
                        if (exampleRoot.Type.TypeArgs.Count > 0)
                            return analysis.ExamplePathType(q.Parts) is { } spelled
                                ? NameHere(spelled, q, analysis)
                                : null;
                        var current = exampleRoot.Type.Name;
                        for (var i = exampleRoot.Length; i < q.Parts.Count; i++)
                        {
                            var next = ResolveMember(current, q.Parts[i], analysis);
                            if (next is null) return null;
                            current = next;
                        }
                        return current;
                    }
                    // A total compile-time constructor written as a VALUE
                    // parses as a bare qualified name, so the intrinsic CALL
                    // table never sees it. Asked of the emitter's own value
                    // table, so the type read here and the value it builds
                    // cannot disagree.
                    //
                    // LAST, because a declaration in the module set wins: a
                    // module that declares `union Uuid { Empty … }` means its
                    // own variant by `Uuid.Empty` (#908).
                    return BuiltInConstructed(q, analysis)
                        ?? VariantValueUnion(q.Parts, analysis)
                        ?? IntrinsicValueConstructed(q, analysis);
                }
                for (var i = 1; i < q.Parts.Count; i++)
                {
                    var next = ResolveMember(cur, q.Parts[i], analysis);
                    if (next is null) return null;
                    cur = next;
                }
                return cur;
            }
            // A compile-time CONSTRUCTOR call — `CalendarDuration.Months(n)`,
            // `Zone.FixedOffset(h, m)`, `Bytes.FromHex("00ff")`. Ordered before
            // the reading below because it is the narrower case, and asked of
            // the emitter's own lowering table so the type a consumer reads and
            // the value the emitter builds cannot disagree.
            case CallExpr { Target: QualifiedIdentifierExpr ctor } ctorCall
                when !scope.ContainsKey(ctor.Parts[0])
                     && IntrinsicConstructed(ctor, ctorCall.Arguments.Count, analysis)
                         is { } constructed:
                return constructed;
            case CallExpr { Target: QualifiedIdentifierExpr ct }
                when !scope.ContainsKey(ct.Parts[0]) && !IsMemberCallOnAPath(ct, scope, analysis):
            {
                // One syntactic shape, two readings: a payload variant
                // CONSTRUCTION (`Status.Ready(1)`) denotes a value of the
                // UNION, exactly as the nullary VALUE spelling does — same
                // positive determination, same declines — while a QUALIFIED
                // FUNCTION CALL (`Lib.StatusOf(n)`) denotes the callee's
                // declared return type (#603). Exactly one index may claim
                // the spelling; when both do (a visible union `Lib` declaring
                // `StatusOf` beside an import qualifier `Lib` carrying a
                // function `StatusOf`) the reference is ambiguous and the
                // resolver declines rather than pick a reading.
                var union = VariantValueUnion(ct.Parts, analysis);
                var callee = analysis.CallReturnTypeName(ct);
                return union is null ? callee : callee is null ? union : null;
            }
            case BinaryExpr { Operator: "+" or "-" or "*" } b:
            {
                var (leftBase, rightBase) = OperandBaseTypes(b, scope, analysis);
                return Synthesised(SumResult(b.Operator, leftBase, rightBase), analysis);
            }
            case RoundedExpr or BinaryExpr { Operator: "/" }:
                return Synthesised(ArithmeticResult(node, leaf => BaseTypeOf(leaf, scope, analysis)), analysis);
            case UnaryExpr { Operator: "-" } neg:
            {
                var operandBase = BaseTypeOf(neg.Operand, scope, analysis);
                // A negated instant or window is refused (TRULIC2107), and so
                // is a negated governed non-number (TRULIC2117), so the binder
                // must not type either: `-d` denotes nothing this language
                // defines, and answering `Duration` would let a consumer reason
                // over a value no rule produces.
                return IsTemporalBase(operandBase) || IsGovernedNonNumeric(operandBase)
                    ? null
                    : Synthesised(NegatedBase(operandBase), analysis);
            }
            // Relational, equality and logical operators yield Boolean whatever
            // their operands are, so the result type is known even when the
            // operands are not. Deliberately the BASE primitive and not a
            // refined alias: a comparison's result is a fresh Boolean, carrying
            // no refinement of either side.
            case BinaryExpr { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" or "&&" or "||" }:
            case UnaryExpr { Operator: "!" }:
                return Synthesised("Boolean", analysis);
            // A literal SPELLING denotes a value of the scalar it names —
            // `Instant("…")` is an `Instant` (ADR-0029). Ordered before the
            // callee lookup because it is the NARROWER case: a declaration of
            // that name wins, and `Classify` declines for one (#794).
            case CallExpr spelling when ScalarLiteralConstructors.Classify(spelling, analysis) is { } hit:
                return Synthesised(hit.TypeName, analysis);
            // `at.in(zone)` projects an instant onto a civil label, and it is
            // the one member call the time types define (ADR-0029). Ordered
            // before the callee lookup, which answers null for a member target.
            case CallExpr call
                when BytesMembers.AsMemberPath(call.Target, scope) is { } projection
                     && TemporalMembers.Of(
                         BaseTypeOf(projection.Object, scope, analysis),
                         projection.MemberName) is { } member
                     && member.Arity == call.Arguments.Count:
                return Synthesised(member.Result, analysis);
            // A member of a byte string written as a call — `d.take(2)`. Same
            // reason the projection above is ordered here: the callee lookup
            // answers null for a member target, so a chained `d.take(2).Reverse`
            // would lose its receiver's type and take the collection lowering.
            case CallExpr bytesMemberCall
                when BytesMembers.AsMemberPath(bytesMemberCall.Target, scope) is { } bytesCall
                     && BytesMembers.Of(bytesCall.MemberName) is { } bytesMember
                     && bytesMember.Arity == bytesMemberCall.Arguments.Count
                     && BytesMembers.ScalarResultOf(bytesCall.MemberName) is { } bytesResult
                     && BytesMembers.ReceiverIsAByteString(bytesCall.Object, scope, analysis):
                return Synthesised(bytesResult, analysis);
            // A call whose result the policy states by receiver kind
            // (`s.toLower(l)`, `s.contains(x)`), and the call form of a
            // zero-argument member, which gives what its parenless form gives
            // (#1105). Same reason as the byte-string case above: the callee
            // lookup answers null for a member target.
            case CallExpr keyedCall
                when BytesMembers.AsMemberPath(keyedCall.Target, scope) is { } keyedMember
                     && KeyedResultName(keyedCall, keyedMember, scope, analysis) is { } keyedResult:
                return keyedResult;
            case CallExpr call:
                // The callee's DECLARED return type. Null for anything that is
                // not a resolvable, non-generic, unambiguous function spelling —
                // an intrinsic, a computed callee. A QUALIFIED target reaching
                // here has its head bound as a VALUE in scope (the case above
                // took every other one), so the path is a member path — a UFCS
                // spelling — and the head re-binds the whole reference: the
                // qualified function index must NOT answer for it (the binder
                // rule: a dotted name is a member path exactly when its head is
                // a value).
                return call.Target is QualifiedIdentifierExpr
                    ? null
                    : analysis.CallReturnTypeName(call.Target);
            case ConstructExpr ctor:
                // A construction's declared type is the one the author WROTE —
                // `Doc { … }` denotes a `Doc`. Typed only when the name
                // positively resolves to a visible shape / entity whose model
                // is unambiguous, so a named-record VARIANT construction
                // (`Status.Draft { … }`, whose value type is the UNION, not the
                // written `Status.Draft`) and an ambiguity-poisoned name both
                // stay null and consumers refuse honestly. Without this, a
                // `with`-update over a constructed base (`Doc { … } with
                // { S: … }`) cannot type its base and every field of the
                // update goes unchecked.
                return analysis.AggregateEqualityFor(ctor.Type.Name) is not null
                       && !analysis.IsAmbiguousAggregate(ctor.Type.Name)
                    ? ctor.Type.Name
                    : null;
            case LiteralExpr lit:
                return Synthesised(DefaultLiteralTypeName(lit.Kind), analysis);
            default:
                return null;
        }
    }

    /// <summary>
    /// A built-in type name this resolver INVENTED rather than read off a
    /// declaration — a comparison's <c>Boolean</c>, a literal's <c>Integer</c>,
    /// arithmetic's widened base — or null when the module's scope rebinds that
    /// name to a declaration of its own.
    /// <para>
    /// Every consumer re-resolves the bare name this method returns, and a
    /// <c>union Boolean { Yes No }</c> rejected by TRULIC2003 remains bound for
    /// stable downstream analysis. A synthesised name carries no declaration to pin it, so in a rebinding
    /// scope the value would be judged against the union: measured, a computed
    /// Boolean closed by unguarded <c>true</c>/<c>false</c> drew a false,
    /// non-overridable TRULIC2097, and <c>match 1</c> drew TRULIC2077 naming a
    /// variant of the module's <c>union Integer</c>. Identity cannot be carried
    /// through a bare name, so where it cannot be preserved this declines —
    /// declining only un-types, while answering asserts a domain (the same
    /// rule the imported-return-type index applies).
    /// </para>
    /// </summary>
    private static string? Synthesised(string? builtIn, ModuleAnalysis analysis) =>
        builtIn is not null && analysis.RebindsBuiltInName(builtIn) ? null : builtIn;

    /// <summary>
    /// The built-in scalar a bare <c>&lt;BuiltIn&gt;.&lt;Member&gt;</c> VALUE
    /// spelling denotes — <c>Zone.Utc</c> — or null when the path names no such
    /// value. <see cref="BuiltInConstructors"/> owns that surface. A
    /// constructor written as a value declines: it is a program
    /// <see cref="BuiltInConstructorAnalyzer"/> refuses, and typing one would
    /// answer for a value the language never builds.
    /// </summary>
    private static string? BuiltInConstructed(
        QualifiedIdentifierExpr path, ModuleAnalysis analysis)
    {
        if (path.Parts.Count != 2) return null;
        if (BuiltInConstructors.Named(path.Parts[0], path.Parts[1]) is not { IsValue: true })
            return null;
        return NoCompetingCallee(path, path.Parts[0], analysis);
    }

    /// <summary>
    /// The built-in scalar a VALUE spelling denotes — <c>Bytes.Empty</c>,
    /// <c>Uuid.Empty</c> — read off the emitter's own table so the binder and
    /// the lowering cannot disagree. Null where a declaration in the module set
    /// claims the name, which is checked before this is reached.
    /// </summary>
    private static string? IntrinsicValueConstructed(
        QualifiedIdentifierExpr path, ModuleAnalysis analysis)
    {
        if (path.Parts.Count != 2) return null;
        return CodeGen.ExpressionEmitter.IntrinsicValueDenotes(path.Parts[0], path.Parts[1])
            is { } denoted
            ? NoCompetingCallee(path, denoted, analysis)
            : null;
    }

    /// <summary>
    /// The scalar a compile-time constructor CALL is a value of, read from
    /// <see cref="CodeGen.ExpressionEmitter.IntrinsicConstructorDenotes"/> —
    /// the one table that already answers "is this call an intrinsic", so the
    /// binder's reading and the emitter's lowering come from one place.
    /// </summary>
    private static string? IntrinsicConstructed(
        QualifiedIdentifierExpr path, int arity, ModuleAnalysis analysis)
    {
        if (path.Parts.Count != 2) return null;
        var denoted = CodeGen.ExpressionEmitter.IntrinsicConstructorDenotes(
            path.Parts[0], path.Parts[1], arity);
        return denoted is null ? null : NoCompetingCallee(path, denoted, analysis);
    }

    /// <summary>
    /// <paramref name="denoted"/>, unless a function claims the spelling. The
    /// claim is <see cref="BuiltInHeadedQualifiedNames.ClaimedByFunction"/>,
    /// the test the emitter's lowering reads, so a rejecting or generic import
    /// function is not typed as the built-in.
    /// </summary>
    private static string? NoCompetingCallee(
        QualifiedIdentifierExpr path, string denoted, ModuleAnalysis analysis) =>
        BuiltInHeadedQualifiedNames.ClaimedByFunction(path, analysis) ? null : Synthesised(denoted, analysis);

    /// <summary>
    /// The union/error type a two-segment variant VALUE
    /// (<c>Channel.RowFailure</c>) or variant CONSTRUCTION target
    /// (<c>Status.Ready(…)</c>) denotes, or null. Positive determination only:
    /// the head must name a visible union/error that declares the second
    /// segment as a variant (owner-keyed, poison-on-conflict — a
    /// <c>(union, variant)</c> key two same-named unions declare differently is
    /// removed), and the head must carry no competing claim: not a visible
    /// shape/entity (whose dotted members are example references), not an
    /// ambiguity-poisoned aggregate name, not an alias, not a function. The
    /// caller has already established the head is not a value in scope. Any
    /// other shape — extra segments, unknown names — declines to null exactly
    /// as before.
    /// </summary>
    private static string? VariantValueUnion(IReadOnlyList<string> parts, ModuleAnalysis analysis)
    {
        return VariantValueBoundType(parts, analysis, new SourceLocation(0, 0))?.Type.Name;
    }

    /// <summary>
    /// The union, enum or error a value denotes when it is a variant written
    /// by its qualified name — <c>Status.Draft</c>, <c>Status.Ready(1)</c>,
    /// <c>Status.Ready { … }</c> — read as <see cref="Synthesize"/>
    /// reads it, so a consumer that declines a variant declines exactly the
    /// values typed as one. Null for a path rooted at a value in
    /// <paramref name="scope"/>, and for a qualified call a function claims
    /// (<c>L.Pick()</c> under an import qualifier <c>L</c>, even where an
    /// enum declares <c>Pick</c>).
    /// </summary>
    internal static BoundType? VariantReferenceOf(
        AstNode value, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        var head = value switch
        {
            QualifiedIdentifierExpr { Parts.Count: >= 2 } path => path.Parts[0],
            CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: >= 2 } target } => target.Parts[0],
            ConstructExpr construct when construct.Type.Name.Contains('.') => construct.Type.Name.Split('.')[0],
            _ => null,
        };
        if (head is null
            || scope.ContainsKey(head)
            || MatchArmSubsumption.VariantName(value) is not { } variant
            || PatternUnionOwner(value, analysis) is not { } owner
            || value is CallExpr { Target: QualifiedIdentifierExpr callee } && analysis.CallReturnTypeName(callee) is not null)
        {
            return null;
        }
        // A module prefix (`Right.Box.Full`) binds the owner in its module.
        return VariantValueBoundType(
            PatternOwnerPrefix(value, analysis) is { } prefix ? [.. prefix.Split('.'), owner, variant] : [owner, variant],
            analysis, value.Location);
    }

    /// <summary>The union a case value names, read as written; where that
    /// names none and a <c>Variants</c> holder follows the owner, read as the
    /// same reference without it (<c>LStatus.Variants.Full</c> is
    /// <c>LStatus.Full</c>). Read as written first, so a type named
    /// <c>Variants</c> (<c>L.Variants.Full</c>) keeps its own reading. An enum
    /// holds no <c>Variants</c>, so <c>Color.Variants.Red</c> names none. A
    /// holder the rewrite wrote (<paramref name="holderWritten"/>) is the
    /// holder.</summary>
    private static BoundType? VariantValueBoundType(
        IReadOnlyList<string> parts,
        ModuleAnalysis analysis,
        SourceLocation location,
        bool holderWritten = false) =>
        (holderWritten ? null : WrittenVariantValueBoundType(parts, analysis, location))
        ?? (parts.Count >= 3 && parts[^2] == "Variants"
            && WrittenVariantValueBoundType([.. parts.Take(parts.Count - 2), parts[^1]], analysis, location) is { } held
            && (holderWritten || analysis.VariantDomainOf(held, analysis.VariantInjectionScope())?.IsEnum != true)
            ? held
            : null);

    private static BoundType? WrittenVariantValueBoundType(
        IReadOnlyList<string> parts,
        ModuleAnalysis analysis,
        SourceLocation location)
    {
        // A module-qualified owner, `L.Fig.Circle`: the owner is bound in the
        // module its prefix binds, which an import list may leave it out of
        // (a module qualifier reaches every type its module declares, #694).
        // A case built through an alias (`L.LStatus.Full`) is a value of the
        // union, as the unqualified spelling below is.
        if (parts.Count >= 3)
        {
            return analysis.ConstructType(
                       TypeRef.Simple(string.Join(".", parts.Take(parts.Count - 1)), location)) is { } qualified
                   && analysis.VariantDomainOf(qualified, analysis.VariantInjectionScope()) is { } qualifiedDomain
                   && qualifiedDomain.EffectiveVariants.Any(variant => variant.Name == parts[^1])
                   && analysis.ResolveBaseType(qualified) is { Base: var union }
                ? analysis.Relocate(union, location)
                : null;
        }
        if (parts.Count != 2) return null;
        var head = parts[0];
        if (analysis.AggregateEqualityFor(head) is not null
            || analysis.IsAmbiguousAggregate(head)
            || analysis.FunctionsByName.ContainsKey(head)
            || analysis.BindType(TypeRef.Simple(head, location)) is not { } declared
            || analysis.ResolveBaseType(declared) is not { Base: var terminal } resolved
            || resolved.AliasHops == 0
                && !analysis.VisibleUnionDeclaresVariant(head, parts[1])
            || analysis.VariantDomainOf(declared, analysis.VariantInjectionScope()) is not { } domain
            || !domain.EffectiveVariants.Any(variant => variant.Name == parts[1]))
        {
            return null;
        }
        return analysis.Relocate(terminal, location);
    }

    /// <summary>
    /// Whether a dotted call target is a member called on a path: a target of
    /// three or more parts whose path before the member has a type
    /// (<c>Holder.Sample.Value.plus(d)</c>). Such a call is neither a variant
    /// construction nor a qualified function call (#1106).
    /// </summary>
    private static bool IsMemberCallOnAPath(
        QualifiedIdentifierExpr target, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        target.Parts.Count >= 3
        && DeclaredName(
            new QualifiedIdentifierExpr([.. target.Parts.Take(target.Parts.Count - 1)], target.Location),
            scope, analysis) is not null;

    /// <summary>
    /// The declared type name of a call the policy types by receiver kind, or
    /// of the call form of a zero-argument member: a scalar name only, so an
    /// <c>Option</c> result declines here and the bound reading answers it.
    /// </summary>
    private static string? KeyedResultName(
        CallExpr call, MemberAccessExpr member, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (call.Arguments.Count == 0 && IntrinsicMemberCalls.ZeroArgument(member.MemberName))
            return DeclaredName(member, scope, analysis);
        if (BaseTypeOf(member.Object, scope, analysis) is not { } kind
            || analysis.BindType(TypeRef.Simple(kind, call.Location)) is not { } receiver)
            return null;
        return IntrinsicCallSignatures.KeyedResult(
                receiver, member.MemberName, call.Arguments.Count, call.Location, analysis)
            is { Identity: BoundTypeIdentity.BuiltIn { Name: var name }, TypeArguments.Count: 0 }
            ? Synthesised(name, analysis)
            : null;
    }

    /// <summary>
    /// The primitive base of <paramref name="node"/>'s declared type (alias
    /// chain resolved), or null when untypeable.
    /// <para>
    /// A node the declared reading cannot type is typed by its bound type
    /// where the scope carries one (<see cref="TypedScope"/>): a map entry's
    /// field (<c>kv.Value</c>), an intrinsic result, a conditional. A map's
    /// entry has no name in a name-keyed scope, so without this every rule
    /// that reads the base let a member on <c>kv.Value</c> through to the host
    /// (#1136).
    /// </para>
    /// </summary>
    public static string? BaseTypeOf(
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (Tabled(node, analysis, out var tabled))
            return tabled is not null && analysis.ResolveBaseType(tabled)?.Base is { } tabledBase
                ? NameHere(tabledBase, node, analysis)
                : null;
        // A typed scope owns the closed identity. Its member result can be a
        // substituted type argument, while the declaration-only reading sees
        // the open parameter (for example Box<T>.Value).
        if (BoundTypeOf(node, scope, analysis) is { } bound
            && analysis.ResolveBaseType(bound)?.Base is { } boundBase)
            return NameHere(boundBase, node, analysis);
        if (DeclaredName(node, scope, analysis) is { } declared)
            return analysis.BaseTypeName(declared);
        return null;
    }

    /// <summary>
    /// The declared union a bare arm over <paramref name="subject"/> reads its
    /// payload from, where the subject's type name <paramref name="owner"/>
    /// does not name it here: a local <c>Status</c> beside a subject of an
    /// imported one, whether or not this module imports that union's module.
    /// A subject the scope cannot type yet, such as <c>LBox.Full { V: s }</c>,
    /// is read as the variant reference it is. Null where the name answers.
    /// </summary>
    internal static BoundType? SubjectUnionTheNameMisses(
        AstNode subject, string? owner, IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types, ModuleAnalysis analysis, ISet<string>? binders)
    {
        if ((Read(subject, scope, types, null, analysis, binders) ?? VariantReferenceOf(subject, scope, analysis))
                is not { } bound
            || analysis.ResolveBaseType(bound)?.Base is not { Identity: BoundTypeIdentity.Declared } union
            || owner is not null && analysis.BindType(TypeRef.Simple(owner)) is { } named
                && analysis.ResolveBaseType(named)?.Base.Identity == union.Identity)
            return null;
        return union;
    }

    /// <summary>The payload of the case a bare pattern names, read from
    /// <paramref name="subjectUnion"/> (<see cref="SubjectUnionTheNameMisses"/>),
    /// or null where the pattern names its owner, no such union is given, or
    /// the union declares no such case.</summary>
    private static IReadOnlyList<FieldDecl>? SubjectUnionPayload(
        AstNode pattern, string? variant, BoundType? subjectUnion, ModuleAnalysis? analysis) =>
        subjectUnion is null || variant is null || analysis is null || PatternOwnerSpelling(pattern, analysis) is not null
            ? null
            : analysis.VariantDomainOf(subjectUnion, analysis.VariantInjectionScope())?.PayloadOf(variant);

    /// <summary>The declared type name of <paramref name="node"/>, or the
    /// name of its bound type where the declared reading has none and that
    /// name binds the same type here. A rule that reads a declared name asks
    /// here, so it judges a receiver with no declared type as a value
    /// (#1136). A node the table leaves untyped keeps its declared name: a
    /// parameter whose type this module set cannot bind is still that name to
    /// a caller holding the importing symbol table.</summary>
    internal static string? TypeNameOf(
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        Tabled(node, analysis, out var tabled)
            ? tabled is null ? DeclaredName(node, scope, analysis) : NameHere(tabled, node, analysis)
            : DeclaredName(node, scope, analysis)
              ?? (BoundTypeOf(node, scope, analysis) is { } bound ? NameHere(bound, node, analysis) : null);

    /// <summary>Whether the typed table holds the node, outside the typing
    /// pass, and its type there (null where it records <c>Error</c>). A node
    /// a rule builds to ask a question is not held.</summary>
    private static bool Tabled(AstNode node, ModuleAnalysis analysis, out BoundType? type)
    {
        type = null;
        return !analysis.IsTyping && analysis.Typed.TryGetType(node, out type);
    }

    /// <summary><paramref name="node"/>'s bound type, or null when the scope
    /// carries no bound types or the node has none. The bound reading takes
    /// the plain names, so it does not ask this again.</summary>
    internal static BoundType? BoundTypeOf(
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        scope is TypedScope typed
            ? Read(node, typed.Names, typed.Types, typed.BoundTypes, analysis, typed.Binders)
            : null;

    /// <summary>The name a name-keyed scope records for
    /// <paramref name="type"/>, or null when it has none or when the name
    /// binds another type here: an imported alias whose name a local
    /// declaration also takes declines rather than read as the local
    /// one.</summary>
    internal static string? NameHere(BoundType type, AstNode node, ModuleAnalysis analysis) =>
        NameHereAt(type, node.Location, analysis);

    private static string? NameHereAt(BoundType type, SourceLocation location, ModuleAnalysis analysis) =>
        ScopeName(type) is { Length: > 0 } name
        && analysis.BindType(TypeRef.Simple(name, location)) is { } here
        && here.Identity == type.Identity
            ? name
            : null;

    /// <summary><c>x.Value</c> on an alias reads its base, one owned hop.</summary>
    internal static BoundType? AliasValue(BoundType owner, string member, ModuleAnalysis analysis) =>
        member == "Value" && analysis.ResolveBaseType(owner) is { AliasHops: >= 1, AliasPath: var path }
            ? path[1]
            : null;

    /// <summary>
    /// The built-in <c>+ - *</c> over two operand bases denotes, as the host
    /// computes it: a temporal shift, or the scalar table's result. Null for a
    /// refused or untyped pair.
    /// </summary>
    private static string? SumResult(string op, string? leftBase, string? rightBase)
    {
        var temporal = ClassifyTemporalArithmetic(op, leftBase, rightBase);
        return temporal.IsTemporal
            ? temporal.Result
            : ClassifyScalarArithmetic(op, leftBase, rightBase).Result;
    }

    /// <summary>
    /// The bases <see cref="ClassifyTemporalArithmetic"/> ANSWERS for — not the
    /// bases it defines an operation over. An <c>Instant</c> and a
    /// <c>Duration</c> carry defined rows; the three civil names carry only
    /// ordering, and every other operator over one of them is refused (#793).
    /// <c>CalendarDuration</c> carries no row at all: a month is not a count of
    /// ticks, so it neither shifts a label with <c>+</c> nor orders against
    /// another span, and every operator over one is refused (#798).
    /// <para>
    /// A name is here so that the table is ASKED. Leaving the civil three out
    /// made the table decline them, and a declined pair is one no rule governs:
    /// <c>Time - Time</c> reached the host's <c>TimeOnly - TimeOnly</c> and
    /// succeeded into a <c>TimeSpan</c> §3.1 never named.
    /// </para>
    /// <para>
    /// Widening this predicate does NOT widen what the encoder reasons over.
    /// The added names produce a null <c>Result</c> for every operator but
    /// ordering, and the SMT tier reads <c>Result</c>.
    /// <c>TimelineNameSetTests.AnyNameTemporalArithmeticDefines_IsOnTheTimeline</c>
    /// holds that line from the other side.
    /// </para>
    /// <para>
    /// Two consumers read the <c>IsTemporal</c> half rather than
    /// <c>Result</c>, and neither moves. <see cref="DeclaredName"/>
    /// itself returns <c>Result</c> once the flag is set, so an added name
    /// DECLINES where the fallthrough below would answer
    /// <c>leftBase ?? rightBase</c> — strictly more declines, and a decline is
    /// the safe direction for every consumer.
    /// <c>MutationVariantGenerator.SwapKeepsTheType</c> reads it on the
    /// ARITHMETIC swap path alone (a relational swap never calls it), and there
    /// a null <c>Result</c> returns false — the same answer its numeric
    /// fallthrough already gave, since the three civil names are not in that
    /// generator's scalar-numeric set either.
    /// </para>
    /// </summary>
    public static bool IsTemporalBase(string? baseType) =>
        baseType is "Instant" or "Duration" or "Date" or "Time" or "LocalDateTime"
            or "CalendarDuration";

    /// <summary>
    /// The literal a comparison target-types against its OTHER operand, with
    /// the scalar it reads as. Null when neither operand is such a literal
    /// (#794, #789).
    /// <para>
    /// A numeric literal target-types here: <c>price == 0</c> over a
    /// <c>Decimal</c> reads <c>0</c> as a <c>Decimal</c>, and <c>x &gt;= 1</c>
    /// the same way. A string literal reads against a scalar it SPELLS
    /// (<see cref="ScalarLiteralConstructors.Names"/>), so
    /// <c>d &gt;= "180.00:00:00"</c> over a <c>Duration</c> states one window
    /// against another.
    /// </para>
    /// <para>
    /// POSITIVE determination on the other operand. Two literals name no type
    /// to read, so this never invents a target the emitter cannot lower. A
    /// whole-number constant spells any numeric base; a fractional one spells
    /// only <c>Decimal</c> — the same spelling rule slots use for numeric
    /// constants.
    /// </para>
    /// </summary>
    public static ScalarLiteralOperands.TargetTypedLiteral? TargetTypedLiteralOperand(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis)
    {
        if (node is null) return null;
        if (!ScalarLiteralOperands.IsTargetTypingOperator(node.Operator)) return null;

        if (AsStringLiteral(node.Left) is { } leftStr
            && AsStringLiteral(node.Right) is null)
        {
            return TargetTypedString(leftStr, node.Right, scope, analysis);
        }
        if (AsStringLiteral(node.Right) is { } rightStr
            && AsStringLiteral(node.Left) is null)
        {
            return TargetTypedString(rightStr, node.Left, scope, analysis);
        }

        if (AsNumericLiteral(node.Left) is { } leftNum
            && AsNumericLiteral(node.Right) is null)
        {
            return TargetTypedNumeric(leftNum, node.Right, scope, analysis);
        }
        if (AsNumericLiteral(node.Right) is { } rightNum
            && AsNumericLiteral(node.Left) is null)
        {
            return TargetTypedNumeric(rightNum, node.Left, scope, analysis);
        }

        return null;
    }

    /// <summary>
    /// The scope-keyed rule above plus the <c>Some(&lt;literal&gt;)</c>
    /// spelling (#970): the payload literal reads as the OTHER operand's
    /// <c>Option</c> element, so <c>o == Some(1.5)</c> over an
    /// <c>Option&lt;Integer&gt;</c> is judged as <c>count == 1.5</c> is. The
    /// element sits one type argument down, which a name-keyed scope does not
    /// carry, so this overload takes the site's bound types.
    /// </summary>
    public static ScalarLiteralOperands.TargetTypedLiteral? TargetTypedLiteralOperand(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null)
    {
        if (TargetTypedLiteralOperand(node, scope, analysis) is { } bare)
            return bare;
        return OptionPayloadLiteral(node, scope, types, boundTypes, analysis, binders)
            is { Spells: true } payload
            ? new ScalarLiteralOperands.TargetTypedLiteral(payload.Literal, payload.ElementBase)
            : null;
    }

    /// <summary>The bound types a site carries beside its name-keyed scope,
    /// which a <c>Some(&lt;literal&gt;)</c> payload is read against (#970).</summary>
    internal readonly record struct SiteTypes(
        IReadOnlyDictionary<string, TypeRef> Types,
        IReadOnlyDictionary<string, BoundType>? BoundTypes,
        ISet<string>? Binders)
    {
        public static SiteTypes Of(BoundSite site) => new(site.Types, site.BoundTypes, site.Binders);
    }

    /// <summary>A <c>Some(&lt;literal&gt;)</c> operand against an <c>Option</c>
    /// operand: the literal, its declared element (an alias stays an alias),
    /// the element's base, whether the literal spells that base, and which
    /// side hosts it.</summary>
    private readonly record struct OptionPayload(
        LiteralExpr Literal,
        AstNode Payload,
        int Depth,
        BoundType Compared,
        BoundType Element,
        string ElementBase,
        bool Spells,
        bool OnLeft);

    /// <summary>
    /// The <c>Some(&lt;literal&gt;)</c> operand of a comparison whose payload
    /// SPELLS the element or names its base outright (a text against a
    /// <c>String</c> element spells no slot; it IS one), with the element as
    /// declared (an alias stays an alias) and the base it resolves to. Null
    /// when the comparison has no such operand; a payload that does neither
    /// is the equality rule's refusal, not an alias crossing.
    /// </summary>
    internal static (BoundType Element, string ElementBase)? SpelledOptionPayloadElement(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        SiteTypes site,
        ModuleAnalysis analysis) =>
        OptionPayloadLiteral(node, scope, site.Types, site.BoundTypes, analysis, site.Binders)
            is { } payload
            && (payload.Spells
                || string.Equals(OwnBase(payload.Literal), payload.ElementBase, System.StringComparison.Ordinal))
            ? (payload.Element, payload.ElementBase)
            : null;

    /// <summary>
    /// The numeric payload of a <c>Some(&lt;constant&gt;)</c> comparison
    /// operand, with its sign and its <c>Some</c> layers, the compared
    /// operand's type, and the element it is read against with that
    /// element's host-mapped base (#1160): what a range rule reads, where
    /// <see cref="SpelledOptionPayloadElement"/> answers the alias rule. A
    /// text payload has no range and is declined.
    /// </summary>
    internal static (AstNode Payload, int Depth, string Compared, string Element, string ElementBase)?
        OptionPayloadConstant(
            BinaryExpr node,
            IReadOnlyDictionary<string, string> scope,
            SiteTypes site,
            ModuleAnalysis analysis) =>
        OptionPayloadLiteral(node, scope, site.Types, site.BoundTypes, analysis, site.Binders)
            is { } payload
        && payload.Literal.Kind != LiteralKind.String
            ? (payload.Payload, payload.Depth, payload.Compared.Type.Format(),
               payload.Element.Type.Name, payload.ElementBase)
            : null;

    private static OptionPayload? OptionPayloadLiteral(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        if (!ScalarLiteralOperands.IsTargetTypingOperator(node.Operator)) return null;
        if (SomePayload(node.Left) is { } left && SomePayload(node.Right) is null)
            return Against(left, node.Right, onLeft: true);
        if (SomePayload(node.Right) is { } right && SomePayload(node.Left) is null)
            return Against(right, node.Left, onLeft: false);
        return null;

        OptionPayload? Against((LiteralExpr Literal, AstNode Payload, int Depth) some, AstNode other, bool onLeft)
        {
            if (Read(other, scope, types, boundTypes, analysis, binders) is not { } bound)
                return null;
            // One `Option` layer per `Some`, so `Some(Some(0))` reads the
            // element of an `Option<Option<Integer>>`.
            var element = bound;
            for (var layer = 0; layer < some.Depth; layer++)
            {
                if (analysis.ResolveBaseType(element)?.Base is not
                    {
                        Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
                        TypeArguments.Count: 1,
                    } option)
                {
                    return null;
                }
                element = option.TypeArguments[0];
            }
            if (analysis.ResolveBaseType(element)?.Base.Type.Name is not { } elementBase)
                return null;
            return new OptionPayload(
                some.Literal, some.Payload, some.Depth, bound, element, elementBase,
                LiteralSpellsBase(some.Literal, elementBase), onLeft);
        }
    }

    /// <summary>
    /// The literal a <c>Some</c> holds, through any number of <c>Some</c>
    /// layers, with the signed payload node and the layer count. A
    /// hexadecimal payload is read here and not in <see cref="AsNumericLiteral"/>:
    /// a bare hexadecimal operand keeps its own spelling at emission.
    /// </summary>
    private static (LiteralExpr Literal, AstNode Payload, int Depth)? SomePayload(AstNode node)
    {
        if (node is not SomeExpr some) return null;
        if (some.Value is SomeExpr)
            return SomePayload(some.Value) is { } inner
                ? (inner.Literal, inner.Payload, inner.Depth + 1)
                : null;
        var literal = AsNumericLiteral(some.Value)
            ?? AsStringLiteral(some.Value)
            ?? (some.Value switch
            {
                LiteralExpr { Kind: LiteralKind.HexByte } hex => hex,
                UnaryExpr { Operator: "-", Operand: LiteralExpr { Kind: LiteralKind.HexByte } hex } => hex,
                _ => null,
            });
        return literal is null ? null : (literal, some.Value, 1);
    }

    /// <summary>The base a literal denotes on its own, where it spells no slot.</summary>
    private static string OwnBase(LiteralExpr literal) => DefaultLiteralTypeName(literal.Kind) ?? "";

    internal static string? DefaultLiteralTypeName(LiteralKind kind)
    {
        var name = TypeSpellingPolicy.TypeSpellingPolicyFunctions.DefaultLiteralType(kind.ToString());
        return name.Length == 0 ? null : name;
    }

    /// <summary>
    /// Whether a bare literal SPELLS <paramref name="slotBase"/> under the
    /// comparison target-typing rules — string scalars via
    /// <see cref="ScalarLiteralConstructors.Names"/>, numeric bases via
    /// <see cref="ConversionLattice.IsNumeric"/>. Used by equality-site consumers
    /// that are not a <see cref="BinaryExpr"/> (verify-row expectations).
    /// </summary>
    public static bool LiteralSpellsBase(LiteralExpr literal, string slotBase) =>
        literal.Kind switch
        {
            LiteralKind.String => ScalarLiteralConstructors.Names.Contains(slotBase),
            LiteralKind.Integer or LiteralKind.HexByte => ConversionLattice.IsNumeric(slotBase),
            LiteralKind.Decimal =>
                slotBase is "Decimal" or "Rational",
            _ => false,
        };

    private static LiteralExpr? AsStringLiteral(AstNode node) =>
        node is LiteralExpr { Kind: LiteralKind.String } lit ? lit : null;

    /// <summary>
    /// A numeric literal, including a single unary negation
    /// (<c>-7</c> / <c>-1.5</c>). Slots target-type the same way for both —
    /// <c>ANegatedNumericLiteral_TargetTypesOnAVerifyRow</c>.
    /// </summary>
    internal static LiteralExpr? AsNumericLiteral(AstNode node) => node switch
    {
        LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal } lit => lit,
        UnaryExpr { Operator: "-", Operand: LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal } lit } =>
            lit,
        _ => null,
    };

    /// <summary>
    /// Whether <paramref name="side"/> is the target-typed literal, or a unary
    /// negation wrapping it. <see cref="OperandBaseTypes"/> attributes the
    /// target type to that side — <c>ReferenceEquals(side, literal)</c> alone
    /// misses <c>-7</c>.
    /// </summary>
    private static bool SideHostsLiteral(AstNode side, LiteralExpr literal) =>
        ReferenceEquals(side, literal)
        || (side is UnaryExpr { Operator: "-", Operand: var inner }
            && ReferenceEquals(inner, literal));

    private static ScalarLiteralOperands.TargetTypedLiteral? TargetTypedString(
        LiteralExpr literal, AstNode other,
        IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        var baseType = BaseTypeOf(other, scope, analysis);
        return baseType is not null && ScalarLiteralConstructors.Names.Contains(baseType)
            ? new ScalarLiteralOperands.TargetTypedLiteral(literal, baseType)
            : null;
    }

    private static ScalarLiteralOperands.TargetTypedLiteral? TargetTypedNumeric(
        LiteralExpr literal, AstNode other,
        IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        var baseType = BaseTypeOf(other, scope, analysis);
        return baseType is not null && ConversionLattice.IsNumeric(baseType)
               && ConversionLattice.NumericJoin(OwnBase(literal), baseType) is { } common
            ? new ScalarLiteralOperands.TargetTypedLiteral(literal, common)
            : null;
    }

    /// <summary>
    /// The two operand base types a binary expression reasons over. A
    /// target-typed literal reads as the scalar it denotes. Every consumer of
    /// an operand pair asks HERE, so the analyzer's refusal and the binder's
    /// type cannot disagree.
    /// </summary>
    public static (string? Left, string? Right) OperandBaseTypes(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis)
    {
        if (node is null) return (null, null);
        var left = BaseTypeOf(node.Left, scope, analysis);
        var right = BaseTypeOf(node.Right, scope, analysis);
        if (TargetTypedLiteralOperand(node, scope, analysis) is not { } hit)
            return (left, right);
        return SideHostsLiteral(node.Left, hit.Literal)
            ? (hit.TypeName, right)
            : (left, hit.TypeName);
    }

    /// <summary>
    /// <see cref="OperandBaseTypes(BinaryExpr, IReadOnlyDictionary{string, string}, ModuleAnalysis)"/>
    /// read through a <c>Some(&lt;literal&gt;)</c> operand (#970): the pair is
    /// the <c>Option</c> element against the payload, so the equality rule
    /// answers both spellings. A payload that spells the element reads as it;
    /// one that does not keeps its own base, exactly as a bare literal does.
    /// </summary>
    public static (string? Left, string? Right) OperandBaseTypes(
        BinaryExpr node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null)
    {
        var pair = OperandBaseTypes(node, scope, analysis);
        if (TargetTypedLiteralOperand(node, scope, analysis) is not null
            || OptionPayloadLiteral(node, scope, types, boundTypes, analysis, binders)
                is not { } payload)
        {
            return pair;
        }
        var literalBase = payload.Spells ? payload.ElementBase : OwnBase(payload.Literal);
        return payload.OnLeft
            ? (literalBase, payload.ElementBase)
            : (payload.ElementBase, literalBase);
    }

    /// <summary>
    /// What an arithmetic operator over two base primitives denotes when a
    /// temporal operand is involved.
    /// </summary>
    /// <param name="IsTemporal">
    /// Whether this operand pair is temporal arithmetic's question at all. When
    /// false, nothing here applies and the ordinary numeric rules answer.
    /// </param>
    /// <param name="Result">
    /// The base primitive the expression denotes, or null when the combination
    /// is REFUSED. A refusal is not "unknown": it is a positive statement that
    /// no value of any type is denoted.
    /// </param>
    public readonly record struct TemporalArithmeticFit(bool IsTemporal, string? Result);

    /// <summary>
    /// The temporal arithmetic table, and the SINGLE owner of it. The binder
    /// types an expression from it, and the analyzer refuses from it. The type
    /// a consumer reads and the refusal an author sees can never disagree.
    /// <para>
    /// Five rows and their inverse are defined. An instant plus or minus a
    /// window is an instant. A window plus or minus a window is a window. The
    /// difference of two instants is a window, and that is the operation a
    /// policy constant is usually derived from. A window times a whole count is
    /// a window.
    /// </para>
    /// <para>
    /// A window also scales by a whole count, in both operand orders. The
    /// product runs through <c>TimeSpan.FromTicks</c> over a checked tick
    /// multiply, so no <c>double</c> appears and no tick is lost (#796).
    /// </para>
    /// <para>
    /// The three CIVIL names — <c>Date</c>, <c>Time</c> and <c>LocalDateTime</c> —
    /// define ORDERING over two values of one name and nothing else. A day
    /// count is spelled <c>Date.daysUntil(Date)</c>, and shifting a calendar
    /// label is spelled <c>Date.plus(CalendarDuration)</c> or
    /// <c>Date.plusClamping(CalendarDuration)</c> (#798), never a <c>+</c>:
    /// "31 January plus one month" is a POLICY, and an operator has room for
    /// only one answer.
    /// </para>
    /// <para>
    /// <c>CalendarDuration</c> defines NOTHING here, ordering included. One
    /// month and thirty days agree on no date, so no comparison of two spans
    /// holds for every date they are added to.
    /// </para>
    /// <para>
    /// Everything else with a temporal operand is REFUSED, and refusing is the
    /// point rather than a gap. <c>Duration + Instant</c> would be a raw CS0019
    /// from generated code. <c>Duration / Integer</c> would round, and the
    /// language names no rounding mode there. Neither is an answer in this
    /// language's vocabulary.
    /// </para>
    /// <para>
    /// A civil pair is the sharper case, because the host answers where CS0019
    /// does not. <c>TimeOnly - TimeOnly</c> and <c>System.DateTime -
    /// System.DateTime</c> both yield a <c>TimeSpan</c>, so those two
    /// subtractions COMPILED, into a type §3.1 never named and no rule here
    /// governed. A pair this table declines is a pair the host decides.
    /// </para>
    /// <para>
    /// A <c>String</c> operand is NOT this table's question: <c>String + T</c>
    /// is TRULIC2106's, and a second refusal on the same expression would name
    /// two causes for one fault.
    /// </para>
    /// </summary>
    public static TemporalArithmeticFit ClassifyTemporalArithmetic(
        string op, string? left, string? right)
    {
        if (!IsTemporalBase(left) && !IsTemporalBase(right))
            return new TemporalArithmeticFit(false, null);
        if (left is null || right is null)
            return new TemporalArithmeticFit(false, null);
        // `String + T` is TRULIC2106's, so this table declines it and one fault
        // keeps one cause. Every OTHER operator over a String operand is this
        // table's. Nothing else refuses those, and the author would otherwise
        // read a CS0019 naming a C# type the source never spelled.
        if (op == "+" && (left is "String" || right is "String"))
            return new TemporalArithmeticFit(false, null);

        var result = DenotedName(ArithmeticPolicy.ScalarArithmeticPolicyFunctions.TemporalResult(op, left, right));
        return new TemporalArithmeticFit(true, result);
    }

    /// <summary>
    /// What an operator over two governed scalars denotes when neither is
    /// temporal (#882). <see cref="ClassifyTemporalArithmetic"/> answers for a
    /// temporal operand; this is the rest of the table, and together they cover
    /// every governed pair.
    /// </summary>
    /// <param name="Governed">
    /// Whether the pair is this table's question at all. False for an operand
    /// the binder cannot type or that no ABI row maps, for a temporal operand,
    /// for equality, and for <c>String + T</c> — each of those has its own
    /// owner, and one fault keeps one cause.
    /// </param>
    /// <param name="Result">
    /// The base primitive the expression denotes, or null when the pair is
    /// REFUSED. A refusal is not "unknown": it is a positive statement that no
    /// value of any type is denoted.
    /// </param>
    public readonly record struct ScalarArithmeticFit(bool Governed, string? Result);

    /// <summary>
    /// The scalar arithmetic table over the non-temporal governed names, and
    /// the SINGLE owner of it. The binder declines to type a refused pair from
    /// it, and the analyzer refuses from it, so the two cannot disagree.
    /// <para>
    /// Numeric operators read <see cref="ScalarArithmeticPolicy.ScalarArithmeticPolicyFunctions"/>.
    /// Division and fractional arithmetic preserve Rational; Integer-only
    /// addition, subtraction and multiplication remain checked.
    /// </para>
    /// <para>
    /// A <c>String</c> carries <c>+</c> with another <c>String</c> and
    /// code-point ordering (§3.1.2, ADR-0032), and nothing else: there is no
    /// <c>String - String</c>.
    /// </para>
    /// <para>
    /// Every other governed name carries equality alone, which is
    /// <see cref="ConversionLattice.EqualityAccepts"/>'s question and not this
    /// table's. A <c>Uuid</c> is an identifier and has no order, whatever the
    /// host defines over a <c>Guid</c>. A <c>Boolean</c>, a <c>Bytes</c>, a
    /// <c>DayOfWeek</c> and a <c>Zone</c> are not quantities. Every operator
    /// over one of them is refused, and so is every pairing of a number with
    /// one: <c>Decimal / Uuid</c> reached the author as CS0019 naming a host
    /// type, and <c>Boolean / Decimal</c> as CS0030.
    /// </para>
    /// <para>
    /// An aggregate (<see cref="IsAggregateName"/>), a built-in container or
    /// a map's entry, is no scalar. Every arithmetic operator over one is
    /// refused, against any partner that types (#1103).
    /// </para>
    /// <para>
    /// Declined rather than refused, so another rule keeps its one cause: a
    /// temporal operand (<see cref="ClassifyTemporalArithmetic"/>), equality
    /// (<c>TRULIC2116</c>), <c>String + T</c> for a non-<c>String</c>
    /// <c>T</c> (<c>TRULIC2106</c>), and an ordering over an aggregate
    /// (<c>TRULIC2126</c>).
    /// </para>
    /// </summary>
    public static ScalarArithmeticFit ClassifyScalarArithmetic(
        string op, string? left, string? right)
    {
        if (IsAggregateName(left) || IsAggregateName(right))
        {
            var declined = left is null || right is null
                || IsTemporalBase(left) || IsTemporalBase(right)
                || op is "==" or "!=" || IsOrderingOperator(op)
                || op == "+" && (left == "String" || right == "String");
            return new ScalarArithmeticFit(!declined, null);
        }
        if (!ConversionLattice.Governs(left, right))
            return new ScalarArithmeticFit(false, null);
        if (IsTemporalBase(left) || IsTemporalBase(right))
            return new ScalarArithmeticFit(false, null);
        if (op is "==" or "!=")
            return new ScalarArithmeticFit(false, null);

        var leftText = left == "String";
        var rightText = right == "String";
        if (op == "+" && leftText != rightText)
            return new ScalarArithmeticFit(false, null);

        if (leftText && rightText)
            return new ScalarArithmeticFit(
                true, DenotedName(ArithmeticPolicy.ScalarArithmeticPolicyFunctions.TextResult(op)));

        var leftKind = NumericKindOf(left!);
        var rightKind = NumericKindOf(right!);
        if (leftKind is not null && rightKind is not null)
            return new ScalarArithmeticFit(
                true, DenotedName(ArithmeticPolicy.ScalarArithmeticPolicyFunctions.NumericResult(op, leftKind, rightKind)));

        return new ScalarArithmeticFit(true, null);
    }

    private static string? NegatedBase(string? name) =>
        name is not null && NumericKindOf(name) is { } kind
            ? DenotedName(ArithmeticPolicy.ScalarArithmeticPolicyFunctions.NumericResult(
                "-", ArithmeticPolicy.NumericKind.Integer, kind))
            : null;

    private static ArithmeticPolicy.NumericKind? NumericKindOf(string name) =>
        ArithmeticPolicy.ScalarArithmeticPolicyFunctions.WidthOf(name) switch
        {
            ArithmeticPolicy.NumericWidth.Variants.Whole => ArithmeticPolicy.NumericKind.Integer,
            ArithmeticPolicy.NumericWidth.Variants.Real => ArithmeticPolicy.NumericKind.Decimal,
            _ => null,
        };

    /// <summary>
    /// The operators that ask for an ORDERING, as
    /// <see cref="ArithmeticPolicy.ScalarArithmeticPolicyFunctions.IsOrderingOperator"/>
    /// decides, so the tables, the two analyzers and the row rule ask one set.
    /// </summary>
    public static bool IsOrderingOperator(string op) =>
        ArithmeticPolicy.ScalarArithmeticPolicyFunctions.IsOrderingOperator(op);

    /// <summary>Whether values of <paramref name="type"/> order through a
    /// relational operator. The scalar and temporal tables own their names;
    /// an <c>Option</c> inherits its payload's answer.</summary>
    internal static bool Orders(BoundType type, ModuleAnalysis analysis)
    {
        var resolved = analysis.ResolveBaseType(type)?.Base;
        if (resolved?.Identity is not BoundTypeIdentity.BuiltIn { Name: var name })
            return false;
        if (name == "Option" && resolved.TypeArguments is [var payload])
            return Orders(payload, analysis);
        if (resolved.TypeArguments.Count != 0)
            return false;
        return Orders(name);
    }

    /// <summary>Whether the scalar or temporal operator tables define an
    /// ordering of two values with the built-in <paramref name="name"/>.</summary>
    internal static bool Orders(string name)
    {
        return IsTemporalBase(name)
            ? ClassifyTemporalArithmetic("<", name, name).Result is not null
            : ClassifyScalarArithmetic("<", name, name).Result is not null;
    }

    /// <summary>
    /// The type name an arithmetic table row denotes, or null for a refused
    /// pair, which is how both tables above report a refusal.
    /// </summary>
    private static string? DenotedName(ArithmeticPolicy.ArithmeticResult result) =>
        result is ArithmeticPolicy.ArithmeticResult.Variants.Denotes denotes ? denotes.TypeName : null;

    /// <summary>
    /// Whether the language defines a binary expression whose LEFT operand is a
    /// <c>String</c> and whose operator is <paramref name="op"/>. The table
    /// above answers for what it governs; equality is added because the table
    /// declines that pair to <c>TRULIC2116</c> rather than refusing it.
    /// <para>
    /// Asked by <c>Parser.StringContinuesAsCondition</c>: a leading string in a
    /// <c>check</c> clause is the condition's left operand exactly when an
    /// expression continues from it, and a label otherwise (#210). Reading the
    /// answer here rather than listing the operators keeps the two in step when
    /// the table gains a <c>String</c> pair.
    /// </para>
    /// </summary>
    public static bool StringTakesOperator(string op) =>
        op is "==" or "!="
        || ClassifyScalarArithmetic(op, "String", "String").Result is not null;

    /// <summary>
    /// A name the table above refuses every arithmetic operator over, and so
    /// the negation of: an aggregate, or a governed name that is neither a
    /// number nor temporal.
    /// </summary>
    internal static bool IsGovernedNonNumeric(string? baseType) =>
        IsAggregateName(baseType)
        || baseType is not null
           && ConversionLattice.Governs(baseType, baseType)
           && !ConversionLattice.IsNumeric(baseType)
           && !IsTemporalBase(baseType);

    /// <summary>
    /// Resolve a member of <paramref name="objType"/>. An owner-qualified
    /// variant type <c>Union.Variants.Variant</c> (a fact's event binding,
    /// or a rewriter-qualified subject) resolves its payload field via
    /// the owner-keyed variant index, bypassing the bare-name poison a
    /// same-named variant in another visible union would cause. Anything else
    /// uses the aggregate <c>(type, member)</c> index (shape/entity fields, and
    /// non-colliding variant payloads).
    /// </summary>
    public static string? ResolveMember(string objType, string member, ModuleAnalysis analysis)
    {
        var declared = ResolveMemberTypeRef(TypeRef.Simple(objType), member, analysis);
        // A member typed by its owner's type parameter names no type in a
        // name-keyed scope, which drops the type arguments; only the bound
        // reading types it at the instantiation (#1206).
        if (declared is not null) return analysis.IsTypeParameter(declared) ? null : declared.Name;
        if (analysis.BindType(TypeRef.Simple(objType)) is { } owner
            && (analysis.MemberTypeOf(owner, member) ?? AliasValue(owner, member, analysis)) is { } held)
            return NameHereAt(held, held.Type.Location, analysis);
        // A retained declaration wins downstream, so the time-component table
        // is asked last: a `shape Date { Year: Integer }` rejected by TRULIC2003
        // still owns its field for stable analysis (#795, ADR-0029).
        var component = TemporalMembers.Of(analysis.BaseTypeName(objType), member);
        return component is null ? null : Synthesised(component.Value.Result, analysis);
    }

    private static TypeRef? ResolveMemberTypeRef(
        TypeRef objectType, string member, ModuleAnalysis analysis)
    {
        var objType = objectType.Name;
        var parts = objType.Split('.');
        if (parts.Length >= 3 && parts[parts.Length - 2] == "Variants")
            return analysis.VariantNamedFieldTypeRef(
                parts[parts.Length - 3], parts[parts.Length - 1], member);
        return analysis.MemberDeclaredTypeRef(objType, member);
    }

    /// <summary>
    /// See through the <c>.Value</c> access the code-gen rewriter inserts to
    /// unwrap a refined alias into its primitive — but ONLY that. A refined
    /// alias is a fieldless primitive wrapper, so a <c>.Value</c> whose object
    /// resolves to a refined-alias type must be the rewriter's unwrap; a
    /// <c>.Value</c> whose object is a shape / entity / union variant is a real
    /// declared field and is kept. An unresolvable object is left unpeeled — a
    /// column over it then resolves null and refuses honestly rather than
    /// mis-typing. Also normalizes a transition arrow's synthetic
    /// <c>self.&lt;field&gt;</c> handle to the bare field name, gated on
    /// <c>self</c> not being a real in-scope binding.
    /// </summary>
    public static AstNode PeelValueAccess(
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (node is MemberAccessExpr { Object: IdentifierExpr { Name: "self" } } selfField
            && !scope.ContainsKey("self"))
        {
            node = new IdentifierExpr(selfField.MemberName, selfField.Location);
        }
        while (node is MemberAccessExpr { MemberName: "Value" } m)
        {
            var objType = DeclaredName(m.Object, scope, analysis);
            if (objType is not null && analysis.BaseTypeName(objType) != objType)
                node = m.Object; // refined-alias unwrap inserted by the rewriter
            else
                break; // a real `.Value` field (or unresolvable) — keep it
        }
        return node;
    }

    /// <summary>A short human-readable label for a column/binding input.</summary>
    public static string DescribeInput(AstNode input) => input switch
    {
        IdentifierExpr id => id.Name,
        LiteralExpr literal => CodeGen.TrulicExpressionFormatter.Format(literal),
        QualifiedIdentifierExpr q => string.Join(".", q.Parts),
        MemberAccessExpr m => $"{DescribeInput(m.Object)}.{m.MemberName}",
        IndexExpr i => $"{DescribeInput(i.Collection)}[{CodeGen.TrulicExpressionFormatter.Format(i.Index)}]",
        // A call result as written, with its arguments elided (#1110).
        CallExpr c => $"{DescribeInput(c.Target)}({(c.Arguments.Count == 0 ? "" : "…")})",
        IfExpr => "if (…)",
        MatchExpr => "match …",
        TableExpr => "table (…)",
        _ => "column",
    };

    /// <summary>
    /// The declared type a <c>let</c> binds — its annotation when present, else
    /// the initializer's resolved declared type (seeing through the rewriter's
    /// <c>.Value</c> unwrap). Null leaves the name unbound so a consumer
    /// refuses honestly rather than reasoning over a stale outer type.
    /// </summary>
    public static string? InferLetType(
        LetStatement let, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (let.TypeAnnotation is not null) return let.TypeAnnotation.Name;
        if (HoldsDivisionOrRounding(let.Value))
        {
            var sites = BoundSites.SitesUnder(
                let.Value, scope, new Dictionary<string, TypeRef>(StringComparer.Ordinal), null, analysis);
            return Synthesised(ArithmeticResult(let.Value, leaf => BaseTypeOf(
                leaf, sites.TryGetValue(leaf, out var site) ? site.Scope : scope, analysis)), analysis);
        }
        return DeclaredName(PeelValueAccess(let.Value, scope, analysis), scope, analysis);
    }

    public static TypeRef? InferLetTypeRef(
        LetStatement let,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        ModuleAnalysis analysis)
    {
        if (let.TypeAnnotation is not null) return let.TypeAnnotation;
        if (HoldsDivisionOrRounding(let.Value))
        {
            return ArithmeticResult(let.Value, BuiltInBaseOfParts(let.Value, scope, types, null, analysis, null))
                is { } builtIn
                ? analysis.BuiltInType(builtIn, let.Value.Location)?.Type
                : null;
        }
        return Read(
            PeelValueAccess(let.Value, scope, analysis), scope, types, null, analysis)?.Type;
    }

    /// <summary>
    /// The built-in base of each part of <paramref name="value"/>, each read
    /// at its own binder site, for <see cref="ArithmeticResult"/> and
    /// <see cref="Rounding.IsWholeNumber"/>. A <c>match</c> arm or a
    /// <c>table</c> row binds payload names that the scope at the value does
    /// not hold, so <c>Small(k) =&gt; k</c> reads <c>k</c> as its payload's
    /// type (#749). A part the walk does not reach is read in the value's
    /// scope.
    /// </summary>
    internal static Func<AstNode, string?> BuiltInBaseOfParts(
        AstNode value,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        string? Outer(AstNode part) => BoundBuiltInBase(part, scope, types, boundTypes, analysis, binders);
        if (!BindsInArms(value))
            return Outer;
        var sites = BoundSites.SitesUnder(value, scope, types, boundTypes, analysis);
        return part => sites.TryGetValue(part, out var site) ? BoundBuiltInBase(part, site, analysis) : Outer(part);
    }

    private static bool BindsInArms(AstNode node) =>
        node is MatchExpr or TableExpr || AstWalk.Children(node).Any(BindsInArms);

    /// <summary>Finds result arithmetic that needs the recursive synthesis
    /// in <see cref="ArithmeticResult"/>.</summary>
    internal static bool HoldsDivisionOrRounding(AstNode value) =>
        ResultFlow.Leaves(value).Any(HasDivisionOrRounding);

    private static bool HasDivisionOrRounding(AstNode node) => node switch
    {
        ExprStatement statement => HasDivisionOrRounding(statement.Expression),
        RoundedExpr or BinaryExpr { Operator: "/" } => true,
        BinaryExpr { Operator: "+" or "-" or "*" } binary =>
            HasDivisionOrRounding(binary.Left) || HasDivisionOrRounding(binary.Right),
        UnaryExpr { Operator: "-" } negation => HasDivisionOrRounding(negation.Operand),
        _ => false,
    };

    /// <summary>Computes the scalar type for arithmetic containing division or a grid.
    /// Uses the same operator policies as <see cref="Synthesize"/> and joins through <see cref="HostJoin"/>.</summary>
    private static string? ArithmeticResult(AstNode node, Func<AstNode, string?> baseOf)
    {
        switch (node)
        {
            case ExprStatement statement:
                return ArithmeticResult(statement.Expression, baseOf);
            case IfExpr or MatchExpr or TableExpr or Block:
            {
                var results = new List<string>();
                foreach (var leaf in ResultFlow.Leaves(node))
                {
                    if (ArithmeticResult(leaf, baseOf) is not { } type)
                        return null;
                    results.Add(type);
                }
                return HostJoin(results);
            }
            case RoundedExpr rounded:
                return IsNumber(ArithmeticResult(rounded.Operand, baseOf)) ? "Rational" : null;
            case BinaryExpr { Operator: "/" } division:
                return IsNumber(ArithmeticResult(division.Left, baseOf))
                       && IsNumber(ArithmeticResult(division.Right, baseOf))
                    ? "Rational"
                    : null;
            case BinaryExpr { Operator: "+" or "-" or "*" } binary:
            {
                var left = ArithmeticResult(binary.Left, baseOf);
                var right = ArithmeticResult(binary.Right, baseOf);
                return left is null || right is null ? null : SumResult(binary.Operator, left, right);
            }
            case UnaryExpr { Operator: "-" } negation:
                return ArithmeticResult(negation.Operand, baseOf) is { } negated
                       && ConversionLattice.IsNumeric(negated)
                    ? NegatedBase(negated)
                    : null;
            default:
                return baseOf(node);
        }

    }

    private static bool IsNumber(string? type) =>
        type is not null && (ConversionLattice.IsNumeric(type) || Rounding.IsWholeNumberBase(type));

    /// <summary>The exact common numeric representation, or null if no single
    /// result type accepts every branch.</summary>
    private static string? HostJoin(List<string> types)
    {
        if (types.Count == 0)
            return null;
        if (types.All(type => type == types[0]))
            return types[0];
        if (!types.All(IsNumber))
            return null;
        var widened = types.Distinct().ToList();
        var joins = widened.Where(candidate => widened.All(type => ConversionLattice.Accepts(type, candidate))).ToList();
        return joins.Count == 1 ? joins[0] : null;
    }

    /// <summary>
    /// The scope an arm of <paramref name="match"/> sees. Over the handling
    /// form (<see cref="RejectionSites.HandlingOf"/>) a binding arm binds the
    /// success value at the callee's success type, and a kind arm's payload
    /// types from the error union; any other match reads its subject.
    /// </summary>
    public static Dictionary<string, string> ExtendWithArmBindings(
        MatchExpr match, MatchArm arm, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis,
        string? subjectOwner, TypeRef? subjectType, BoundType? subjectUnion = null)
    {
        if (RejectionSites.HandlingOf(match) is not { } handling)
            return ExtendWithArmBindings(arm.Pattern, scope, analysis, subjectOwner, subjectType, subjectUnion);
        var armScope = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var kv in scope) armScope[kv.Key] = kv.Value;
        if (RejectionSites.ValueBinding(handling, arm.Pattern) is { } value)
        {
            armScope[value.Name] = ScopeName(handling.Success, analysis);
            return armScope;
        }
        foreach (var (name, type) in KindPayloadBindings(arm.Pattern, handling, analysis))
        {
            if (type is not null) armScope[name] = ScopeName(type, analysis);
            else armScope.Remove(name);
        }
        return armScope;
    }

    /// <summary>The declared types an arm of <paramref name="match"/> binds,
    /// read as <see cref="ExtendWithArmBindings(MatchExpr, MatchArm, IReadOnlyDictionary{string, string}, ModuleAnalysis, string?, TypeRef?, BoundType?)"/>
    /// reads them.</summary>
    public static IEnumerable<(string Name, TypeRef Type)> ArmBindingTypeRefs(
        MatchExpr match, MatchArm arm, TypeRef? subjectType, string? subjectOwner, ModuleAnalysis? analysis,
        BoundType? subjectUnion = null)
    {
        if (RejectionSites.HandlingOf(match) is not { } handling)
            return ArmBindingTypeRefs(arm.Pattern, subjectType, subjectOwner, analysis, subjectUnion);
        if (RejectionSites.ValueBinding(handling, arm.Pattern) is { } value)
            return [(value.Name, handling.Success)];
        return analysis is null
            ? []
            : KindPayloadBindings(arm.Pattern, handling, analysis)
                .Where(binding => binding.Type is not null)
                .Select(binding => (binding.Name, binding.Type!));
    }

    /// <summary>
    /// The names a kind arm of the handling form binds, each with its payload
    /// field's declared type in the error union's domain, read in the module
    /// that declares the union (<see cref="RejectionSites.ErrorDomainOf"/>), so
    /// a consumer's own union of the same name never answers. A name with no
    /// field to read (a nested binder, an unknown kind) carries null and is
    /// dropped from the scope, as <see cref="ExtendWithArmBindings(AstNode, IReadOnlyDictionary{string, string}, ModuleAnalysis, string?, TypeRef?, BoundType?)"/>
    /// drops it.
    /// </summary>
    internal static IEnumerable<(string Name, TypeRef? Type)> KindPayloadBindings(
        AstNode pattern, RejectionHandling handling, ModuleAnalysis analysis)
    {
        var variant = MatchArmSubsumption.VariantName(pattern);
        var payload = variant is null ? null : analysis.ErrorDomainOf(handling)?.PayloadOf(variant);
        foreach (var position in ArmBindingPositions(pattern))
        {
            if (position.Name == "_") continue;
            var field = payload is null ? null
                : position.Field is not null
                    ? payload.FirstOrDefault(f => string.Equals(f.Name, position.Field, System.StringComparison.Ordinal))
                    : position.Positional >= 0 && position.Positional < payload.Count
                        ? payload[position.Positional]
                        : null;
            yield return (position.Name, field?.Type);
        }
    }

    /// <summary>The names an arm of <paramref name="match"/> binds: its
    /// pattern's, or the success value a binding arm of the handling form
    /// takes.</summary>
    public static IEnumerable<string> ArmBoundNames(MatchExpr match, MatchArm arm) =>
        ArmBoundNames(arm.Pattern, RejectionSites.HandlingOf(match));

    /// <summary>The identifier nodes an arm of <paramref name="match"/>
    /// binds, as <see cref="ArmBoundNames(MatchExpr, MatchArm)"/>.</summary>
    public static IEnumerable<IdentifierExpr> ArmBindingIdentifiers(MatchExpr match, MatchArm arm) =>
        ArmBindingIdentifiers(arm.Pattern, RejectionSites.HandlingOf(match));

    /// <summary>
    /// A match arm pattern binds payload variables (<c>Bumped(amount)</c>,
    /// <c>Bumped(Amount: amount)</c>) that its guard/body see. Type each
    /// binding from the matched variant's payload field: positional index i →
    /// the variant's i-th declared payload field type; named path → that
    /// field's declared type. A pattern that QUALIFIES its union
    /// (<c>SomeUnion.Variants.Bumped</c>) — or a bare pattern whose match
    /// subject's union is known (<paramref name="subjectOwner"/>) — types via
    /// the owner-keyed lookup, bypassing the bare-name poison. A <c>Some(x)</c>
    /// payload is typed from <paramref name="subjectType"/>, the subject's
    /// declared <see cref="TypeRef"/>, where the caller carries one — the
    /// name-keyed scope holds only <c>Option</c>. A binding whose type can't
    /// be resolved is REMOVED from the copied scope, never left bound to an
    /// outer shadowed type — so a consumer refuses honestly rather than
    /// reasoning over the wrong domain.
    /// </summary>
    public static Dictionary<string, string> ExtendWithArmBindings(
        AstNode pattern, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis,
        string? subjectOwner = null, TypeRef? subjectType = null, BoundType? subjectUnion = null)
    {
        var armScope = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var kv in scope) armScope[kv.Key] = kv.Value;
        // A pattern whose variant this reader cannot NAME still BINDS. Scope
        // records a declared type by NAME, and `TypeRef.Name` for `Option<T>`
        // is `Option`, so a `Some(x)` payload is not derivable from the scope
        // alone — it is derived from <paramref name="subjectType"/>, the
        // subject's declared `TypeRef`, where the caller carries one
        // (<see cref="ArmBindingTypeRefs"/>). A name neither path types is
        // DROPPED rather than left carrying an enclosing declaration's type:
        // dropping loses a slot refusal the outer type sometimes supplied by
        // luck; keeping it loses the zero guard on a shadowed divisor, which
        // throws at run time. The louder failure is chosen.
        var variant = MatchArmSubsumption.VariantName(pattern);
        var byTypeRef = new Dictionary<string, TypeRef>(System.StringComparer.Ordinal);
        foreach (var (name, type) in ArmBindingTypeRefs(
                     pattern, subjectType, subjectOwner, analysis, subjectUnion))
            byTypeRef[name] = type;

        // A pattern that names its owner reads that owner's payload or none:
        // the bare case name may be a local namesake's (`LStatus.Full(v)`
        // where `LStatus` names nothing, beside a local `Status.Full`).
        var spelledOwner = PatternOwnerSpelling(pattern, analysis);
        var owner = spelledOwner ?? subjectOwner;
        // A bare pattern over a subject whose union its name misses reads
        // that union's payload through the declared occurrences above, and
        // never a name-keyed one, which the local namesake owns.
        var readsSubjectUnion = spelledOwner is null && subjectUnion is not null;

        string? Positional(int i) =>
            variant is null || readsSubjectUnion ? null
            : (owner is not null ? analysis.VariantPayloadTypeName(owner, variant, i) : null)
              ?? (spelledOwner is null ? analysis.VariantPayloadTypeName(variant, i) : null);
        string? Named(string field) =>
            variant is null || readsSubjectUnion ? null
            : (owner is not null ? analysis.VariantNamedFieldTypeName(owner, variant, field) : null)
              ?? (spelledOwner is null ? analysis.VariantNamedFieldTypeName(variant, field) : null);

        void Bind(string name, string? declaredType)
        {
            if (name == "_") return;
            if (declaredType is null && byTypeRef.TryGetValue(name, out var typed))
                declaredType = ScopeName(typed, analysis);
            if (declaredType is not null) armScope[name] = declaredType;
            else armScope.Remove(name);
        }

        // A NESTED binder (`Holds(Box(r))`) rebinds its name just as a
        // top-level one does, but typing it needs the INNER variant's payload
        // — which this reader does not resolve. Bind it to null so the name is
        // DROPPED from the scope rather than left carrying the outer
        // (shadowed) type: a consumer then refuses honestly instead of
        // reasoning over the wrong domain. Handled in source order, so a name
        // bound both nested and top-level takes its LAST occurrence.
        foreach (var position in ArmBindingPositions(pattern))
        {
            Bind(position.Name,
                position.Field is not null ? Named(position.Field)
                : position.Positional >= 0 ? Positional(position.Positional)
                : null);
        }
        return armScope;
    }

    /// <summary>
    /// The source occurrences carried by a pattern's bindings. Option patterns
    /// preserve their generic argument occurrence. Variant patterns read their
    /// positional or named payload occurrence from the subject's owned domain
    /// through <see cref="ModuleAnalysis"/>.
    /// </summary>
    public static IEnumerable<(string Name, TypeRef Type)> ArmBindingTypeRefs(
        AstNode pattern, TypeRef? subjectType,
        string? subjectOwner = null, ModuleAnalysis? analysis = null, BoundType? subjectUnion = null)
    {
        if (subjectType is not null)
        {
            switch (pattern)
            {
                case IdentifierExpr id when IsBinder(id):
                    yield return (id.Name, subjectType);
                    yield break;
                case BindingPattern binding:
                    // `Case name` (#1241, D16): the case's own binders, then
                    // the name. The whole value (`_`), `Some`, `None` and a
                    // headless destructure hold the subject's type; a variant
                    // narrows to its case, which no name-keyed scope spells,
                    // so that name is left to the typed table.
                    foreach (var inner in ArmBindingTypeRefs(binding.Case, subjectType, subjectOwner, analysis, subjectUnion))
                        yield return inner;
                    if (binding.Case is IdentifierExpr { Name: "_" } or SomeExpr or NoneExpr
                        or ConstructExpr { Bare: true })
                        yield return (binding.Name.Name, subjectType);
                    yield break;
                case SomeExpr some when subjectType is { Name: "Option", TypeArgs.Count: 1 }:
                    foreach (var inner in ArmBindingTypeRefs(
                                 some.Value, subjectType.TypeArgs[0],
                                 subjectType.TypeArgs[0].Name, analysis))
                        yield return inner;
                    yield break;
                case CallExpr call when subjectType is { Name: "Result", TypeArgs.Count: 2 }:
                {
                    var resultVariant = MatchArmSubsumption.VariantName(call);
                    var payload = resultVariant switch
                    {
                        "Ok" => subjectType.TypeArgs[0],
                        "Error" => subjectType.TypeArgs[1],
                        _ => null,
                    };
                    if (payload is not null && call.Arguments.Count == 1)
                    {
                        foreach (var inner in ArmBindingTypeRefs(
                                     call.Arguments[0], payload, payload.Name, analysis))
                            yield return inner;
                    }
                    yield break;
                }
            }
        }

        var variant = MatchArmSubsumption.VariantName(pattern);
        var spelledOwner = PatternOwnerSpelling(pattern, analysis);
        if (spelledOwner is null && subjectUnion is not null)
        {
            if (SubjectUnionPayload(pattern, variant, subjectUnion, analysis) is not { } payload) yield break;
            foreach (var position in ArmBindingPositions(pattern))
            {
                if (position.Name == "_") continue;
                var field = position.Field is not null
                    ? payload.FirstOrDefault(f => string.Equals(f.Name, position.Field, System.StringComparison.Ordinal))
                    : position.Positional >= 0 && position.Positional < payload.Count ? payload[position.Positional] : null;
                if (field is not null) yield return (position.Name, field.Type);
            }
            yield break;
        }
        var owner = spelledOwner ?? subjectOwner;
        if (variant is null || owner is null || analysis is null) yield break;
        foreach (var position in ArmBindingPositions(pattern))
        {
            if (position.Name == "_") continue;
            var type = position.Field is not null
                ? analysis.VariantNamedFieldTypeRef(owner, variant, position.Field)
                : position.Positional >= 0
                    ? analysis.VariantPayloadTypeRef(owner, variant, position.Positional)
                    : null;
            if (type is not null) yield return (position.Name, type);
        }
    }

    /// <summary>
    /// One binder POSITION in a match-arm / decision-table-row pattern: the name
    /// it binds, and where that name's type comes from — the matched variant's
    /// <see cref="Positional"/>-th payload field, its <see cref="Field"/>-named
    /// payload field, or NEITHER.
    /// </summary>
    /// <param name="Positional">
    /// The payload index, or <c>-1</c> when the position is not positional.
    /// </param>
    /// <param name="Field">
    /// The payload field name, or <see langword="null"/> when the position is
    /// not a named destructuring. <c>Positional == -1</c> AND
    /// <c>Field == null</c> means UNRESOLVABLE — a nested sub-pattern, whose
    /// inner variant this reader does not resolve — and the name must then be
    /// DROPPED from the scope rather than left carrying an outer, shadowed
    /// type, so a consumer refuses honestly instead of reasoning over the wrong
    /// domain.
    /// </param>
    public readonly record struct ArmBindingPosition(string Name, int Positional, string? Field);

    /// <summary>
    /// The binder positions a match-arm / table-row pattern establishes, in
    /// SOURCE ORDER (so a name bound twice takes its last occurrence). The
    /// pattern-shape half of <see cref="ExtendWithArmBindings"/>, split out so
    /// every consumer that has to know what an arm binds reads ONE algorithm
    /// and supplies only its own payload resolver.
    /// <para>
    /// <c>UfcsRewriter</c> is the second consumer: it types a nested
    /// <c>match</c> / <c>table</c> used as an expression. Resolving an arm
    /// body in the ENCLOSING scope would decline <c>match t { Set(enabled) =&gt;
    /// enabled, _ =&gt; false }</c> and leave the surrounding Boolean match
    /// untyped. It resolves payload types through
    /// <c>VariantDomains</c> rather than <see cref="ModuleAnalysis"/>; what it
    /// must NOT own is a second reading of what a pattern binds.
    /// </para>
    /// </summary>
    public static IEnumerable<ArmBindingPosition> ArmBindingPositions(AstNode pattern)
    {
        switch (pattern)
        {
            case BindingPattern binding:
                // `Case name` (#1241, D16): the case's payload positions, then
                // the name, which binds the matched value whole and so has no
                // payload position.
                foreach (var inner in ArmBindingPositions(binding.Case))
                    yield return inner;
                yield return new ArmBindingPosition(binding.Name.Name, -1, null);
                break;
            case CallExpr call:
                // Positional destructuring: `Bumped(amount, _)`.
                for (var i = 0; i < call.Arguments.Count; i++)
                {
                    if (call.Arguments[i] is IdentifierExpr id && IsBinder(id))
                    {
                        yield return new ArmBindingPosition(id.Name, i, null);
                    }
                    else
                    {
                        foreach (var nested in ArmBoundNames(call.Arguments[i]))
                            yield return new ArmBindingPosition(nested, -1, null);
                    }
                }
                break;
            case SomeExpr some:
                // `Some(x)` parses to its own node, not a call over `Some`, so
                // a switch over call shapes alone never sees its binder.
                // `BindingWalkConvergenceTests` crosses this spelling against
                // every other binder-reading owner.
                if (some.Value is IdentifierExpr someId && IsBinder(someId))
                {
                    yield return new ArmBindingPosition(someId.Name, 0, null);
                }
                else
                {
                    foreach (var nested in ArmBoundNames(some.Value))
                        yield return new ArmBindingPosition(nested, -1, null);
                }
                break;
            case ConstructExpr ctor:
                // Named destructuring: `Bumped { Amount: a }` — bind by field
                // name against the VARIANT's own payload, not the aggregate
                // `(name, field)` index (which a same-named shape would own).
                foreach (var asn in ctor.Assignments)
                {
                    if (asn is FieldAssignment { Path.Count: 1 } fa && fa.Value is IdentifierExpr id && IsBinder(id))
                    {
                        yield return new ArmBindingPosition(id.Name, -1, fa.Path[0]);
                    }
                    else if (asn is FieldAssignment nestedFa)
                    {
                        foreach (var nested in ArmBoundNames(nestedFa.Value))
                            yield return new ArmBindingPosition(nested, -1, null);
                    }
                }
                break;
        }
    }

    /// <summary>
    /// The union owner a match pattern names, or null when unqualified. The
    /// rewriter emits <c>Union.Variants.Variant</c>; an unrewritten qualified
    /// pattern is <c>Union.Variant</c>. Reads the owner from the segment before
    /// the variant, skipping a <c>Variants</c> holder where
    /// <paramref name="analysis"/> reads one (<see cref="ModuleAnalysis.ReadsTheHolder"/>):
    /// not where the segment is a type that declares the case, nor after an
    /// enum. A holder the rewrite wrote (<c>ReRootedOnTheSubjectUnion</c>,
    /// <c>HolderWrittenByTheRewrite</c>) is always the holder: only an author's
    /// spelling is read as written first. With no analysis, every
    /// <c>Variants</c> segment is the holder.
    /// </summary>
    public static string? PatternUnionOwner(AstNode pattern, ModuleAnalysis? analysis) => pattern switch
    {
        BindingPattern binding => PatternUnionOwner(binding.Case, analysis),
        CallExpr { Target: { } target } => PatternUnionOwner(target, analysis),
        ConstructExpr ctor => QualifiedOwner(ctor.Type.Name.Split('.'), ctor.HolderWrittenByTheRewrite ? null : analysis),
        QualifiedIdentifierExpr q => QualifiedOwner(q.Parts, q.ReRootedOnTheSubjectUnion ? null : analysis),
        _ => null,
    };

    /// <summary>
    /// The MODULE PREFIX a qualified pattern carries — the segments to the left
    /// of the owner segment <see cref="PatternUnionOwner"/> returns, joined with
    /// <c>.</c> — or null when it carries none (<c>Union.Variant</c>,
    /// <c>Union.Variants.Variant</c>, or an unqualified pattern).
    /// <para>
    /// <see cref="PatternUnionOwner"/> DISCARDS this prefix, which is safe only
    /// for a consumer that treats an unresolvable owner as "nothing to say".
    /// It is not safe for one that makes a CLAIM about the owner: over
    /// <c>Gamma.Other.Ev.Missing</c> the owner reads as <c>Ev</c>, which
    /// resolves to whatever <c>Ev</c> the consuming module happens to see — a
    /// different declaration from the one the author spelled. A consumer that
    /// names the owner in a diagnostic must check this prefix first and decline
    /// when it does not name a module in scope, or it reports about a type the
    /// source never referenced. The emitter applies the same rule when deciding
    /// whether to re-root a pattern (<see cref="ModuleAnalysis.PatternQualifierNames"/>),
    /// so the two stay in step.
    /// </para>
    /// </summary>
    public static string? PatternOwnerPrefix(AstNode pattern, ModuleAnalysis? analysis) => pattern switch
    {
        BindingPattern binding => PatternOwnerPrefix(binding.Case, analysis),
        CallExpr { Target: { } target } => PatternOwnerPrefix(target, analysis),
        ConstructExpr ctor => QualifiedPrefix(ctor.Type.Name.Split('.'), ctor.HolderWrittenByTheRewrite ? null : analysis),
        QualifiedIdentifierExpr q => QualifiedPrefix(q.Parts, q.ReRootedOnTheSubjectUnion ? null : analysis),
        _ => null,
    };

    /// <summary>The owner a pattern or variant reference names with its
    /// <see cref="PatternOwnerPrefix"/> kept (<c>L.Status</c> for
    /// <c>L.Status.Full</c>), for a consumer that claims something about the
    /// owner: <c>ModuleAnalysis.VariantPayloadTypeRef</c> resolves such a
    /// spelling as a pair. Null for an unqualified pattern.</summary>
    public static string? PatternOwnerSpelling(AstNode pattern, ModuleAnalysis? analysis) =>
        PatternUnionOwner(pattern, analysis) is not { } owner
            ? null
            : PatternOwnerPrefix(pattern, analysis) is { } prefix ? prefix + "." + owner : owner;

    /// <summary>
    /// The owner segment of a dotted SPELLING — the same split
    /// <see cref="PatternUnionOwner"/> applies to a node, exposed so a consumer
    /// holding only the spelling asks this rule rather than re-deriving it.
    /// <c>Signal.Ready</c> owns at <c>Signal</c>, <c>Foreign.Lib.Ready</c> at
    /// <c>Lib</c>, and the rewriter's <c>Signal.Variants.Ready</c> at
    /// <c>Signal</c>. A consumer deciding whether a constructor form CLAIMS a
    /// spelling must split it exactly where the door that answers for it does,
    /// or the two disagree about which spellings are the constructor's.
    /// </summary>
    internal static string? QualifiedOwner(IReadOnlyList<string> parts, ModuleAnalysis? analysis)
    {
        var index = OwnerIndex(parts, analysis);
        return index < 0 ? null : parts[index];
    }

    private static string? QualifiedPrefix(IReadOnlyList<string> parts, ModuleAnalysis? analysis)
    {
        var index = OwnerIndex(parts, analysis);
        return index <= 0 ? null : string.Join(".", parts.Take(index));
    }

    /// <summary>The index of the owner segment, or -1 when the pattern names
    /// none. Shared so the owner and its prefix can never disagree about where
    /// the split is. Read as written first, as a case value is
    /// (<see cref="VariantValueBoundType"/>).</summary>
    private static int OwnerIndex(IReadOnlyList<string> parts, ModuleAnalysis? analysis)
    {
        if (parts.Count < 2) return -1;
        if (parts[parts.Count - 2] == "Variants" && analysis?.ReadsTheHolder(parts) != false)
            return parts.Count >= 3 ? parts.Count - 3 : -1;
        return parts.Count - 2;
    }

    /// <summary>
    /// The plain-identifier names a match-arm / table-row pattern binds
    /// (positional args and named field bindings), excluding the <c>_</c>
    /// discard, in SOURCE ORDER — the order consumers rely on to decide which
    /// occurrence of a repeated name is the last (authoritative) one.
    /// <para>
    /// Recurses into NESTED sub-patterns (<c>Holds(Box(r))</c>,
    /// <c>Holds { Slot: Box { X: r } }</c>): those positions bind names too,
    /// and a reader that stops at the top level under-reports them — a
    /// guard referencing the outer <c>r</c> then survives a rebind
    /// (<see cref="BoundSites"/> shadow-dropping) and the emitter leaves the
    /// nested binder un-renamed (CS0136). Over-reporting
    /// is the sound direction for every consumer: more guards dropped, more
    /// binders renamed.
    /// </para>
    /// </summary>
    public static IEnumerable<string> ArmBoundNames(AstNode pattern, RejectionHandling? handling = null)
    {
        foreach (var binding in ArmBindingIdentifiers(pattern, handling))
            yield return binding.Name;
    }

    /// <summary>
    /// The identifier nodes that bind match-arm and table-row locals, in the
    /// same source order as <see cref="ArmBoundNames"/>. Consumers that need a
    /// definition span use these nodes instead of re-walking pattern shapes.
    /// </summary>
    /// <param name="pattern">The arm or row pattern.</param>
    /// <param name="handling">The handling form the arm's <c>match</c> is
    /// over, if any: its binding arm binds the success value
    /// (<see cref="RejectionSites.ValueBinding"/>).</param>
    public static IEnumerable<IdentifierExpr> ArmBindingIdentifiers(AstNode pattern, RejectionHandling? handling) =>
        ArmBindingIdentifiers(pattern);

    /// <summary>
    /// The identifier nodes a pattern binds (#1241, D16): a lowercase name
    /// binds at the top of an arm and at any depth, a case followed by a
    /// name binds that name, and a PascalCase name is a case and binds
    /// nothing. The handling form reads the same rule.
    /// </summary>
    public static IEnumerable<IdentifierExpr> ArmBindingIdentifiers(AstNode pattern)
    {
        switch (pattern)
        {
            case IdentifierExpr top when IsBinder(top):
                yield return top;
                break;
            case BindingPattern binding:
                foreach (var nested in ArmBindingIdentifiers(binding.Case))
                    yield return nested;
                yield return binding.Name;
                break;
            case SomeExpr some:
                // `Some(x)` parses to its own node, not a call over `Some`.
                foreach (var binding in BindingIdentifiers(some.Value))
                    yield return binding;
                break;
            case CallExpr call:
                foreach (var arg in call.Arguments)
                    foreach (var binding in BindingIdentifiers(arg))
                        yield return binding;
                break;
            case ConstructExpr ctor:
                foreach (var asn in ctor.Assignments)
                    foreach (var binding in BindingIdentifiers(asn.Value))
                        yield return binding;
                break;
        }
    }

    // One binder POSITION: a plain identifier binds (unless it is the discard);
    // anything else is a sub-pattern whose own binder positions are read
    // recursively. A literal / relational sub-pattern yields nothing.
    private static IEnumerable<IdentifierExpr> BindingIdentifiers(AstNode subPattern) =>
        ArmBindingIdentifiers(subPattern);

    /// <summary>Whether <paramref name="name"/> is spelled as a value
    /// (#1241, D16): it starts with a lowercase letter or <c>_</c>, or with a
    /// letter of a script without case. A PascalCase name is a type, a case,
    /// a field or a capability.</summary>
    public static bool IsValueName(string name) => name.Length > 0 && !char.IsUpper(name[0]);

    /// <summary>Whether a pattern node is a name that binds: a value name
    /// other than the discard <c>_</c> (#1241, D16).</summary>
    public static bool IsBinder(AstNode pattern) =>
        pattern is IdentifierExpr { Name: not "_" } id && IsValueName(id.Name);

    /// <summary>The case a pattern matches, without the name a
    /// <see cref="BindingPattern"/> binds: what every rule that reads the
    /// case (exhaustiveness, the variant it names, its payload) reads.</summary>
    public static AstNode CaseOf(AstNode pattern) => pattern is BindingPattern binding ? binding.Case : pattern;

    /// <summary>The name a lowercase name at the top of an arm binds: the
    /// whole value, with no case (#1241, D16). The parser reads it as the
    /// wildcard case with that name; null for any other pattern.</summary>
    public static IdentifierExpr? TopBinder(AstNode pattern) =>
        pattern is BindingPattern { Case: IdentifierExpr { Name: "_" } } binding ? binding.Name : null;
}
