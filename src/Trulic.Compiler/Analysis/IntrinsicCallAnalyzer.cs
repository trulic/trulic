using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class IntrinsicCallAnalyzer
{
    internal static IReadOnlyList<Diagnostic> Analyze(BoundModule hir)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));

        var diagnostics = new List<Diagnostic>();
        var analysis = hir.Analysis;
        var qualifiers = new HashSet<string>(StringComparer.Ordinal) { hir.Name };
        foreach (var import in hir.Imports)
            qualifiers.UnionWith(import.Qualifiers);
        foreach (var node in MemberCallAnalyzer.MemberOperations(hir))
        {
            var scope = hir.ScopeAt(node);
            if (CalledValueMember(node, scope, hir) is (var value, var at)
                && !WouldRefuse(node.Syntax, scope, analysis))
                diagnostics.Add(MemberSpellings.CallSpelling(
                    value, at, analysis.NamesAFunction([value]),
                    ((BoundCall)node).Arguments.Length > 0));
            else if (ParenlessMember(node, qualifiers) is { } parenless)
                CheckParenless(node, scope, parenless, hir, diagnostics);
            else
                Check(node, scope, hir, diagnostics);
        }
        return diagnostics;
    }

    private static string? ParenlessMember(BoundExpr node, HashSet<string> qualifiers)
    {
        switch (node)
        {
            case BoundMemberAccess member:
                return NeedsParentheses(member.Member) ? member.Member : null;
            case BoundFieldReference { SelfObject: not null } selfField:
                return NeedsParentheses(selfField.Name) ? selfField.Name : null;
            case BoundPath { Parts.Length: >= 2 } path:
                return path.Parts.Skip(FirstMember(path.Parts, qualifiers)).FirstOrDefault(NeedsParentheses);
            case BoundFieldReference { WrittenPath: { Count: >= 2 } selfPath }:
                return selfPath.Skip(FirstMember(selfPath, qualifiers)).FirstOrDefault(NeedsParentheses);
            case BoundCall { WrittenCallPath: { Count: > 2 } called }:
                return called.Take(called.Count - 1)
                    .Skip(FirstMember(called, qualifiers))
                    .FirstOrDefault(NeedsParentheses);
            default:
                return null;
        }
    }

    private static int FirstMember(IReadOnlyList<string> parts, HashSet<string> qualifiers)
    {
        var first = 1;
        for (var i = 1; i <= parts.Count; i++)
        {
            if (qualifiers.Contains(string.Join(".", parts.Take(i)))) first = i;
        }
        return first;
    }

    private static (string Member, SourceLocation At)? CalledValueMember(
        BoundExpr node, BoundScope? scope, BoundModule hir)
    {
        if (node is not BoundCall call) return null;
        var analysis = hir.Analysis;
        var callee = HirBinder.Unwrap(call.Callee);

        BoundType? type;
        string member;
        SourceLocation at;
        if (callee.WrittenMemberAccess is (var obj, var memberName))
        {
            member = memberName;
            if (!IntrinsicMemberCalls.ZeroArgument(member)) return null;
            type = call.ReceiverType ?? MemberCallAnalyzer.ReadType(obj, scope, analysis);
            at = !callee.Synthesized && SyntaxView.Of(callee.Syntax) is MemberAccessExpressionSyntax access
                ? MemberSpellings.NameLocation(access)
                : callee.Location;
        }
        else if (call.WrittenCallPath is { Count: >= 2 } parts)
        {
            member = parts[parts.Count - 1];
            if (!IntrinsicMemberCalls.ZeroArgument(member)) return null;
            var prefixCount = parts.Count - 1;
            var prefixParts = parts.Take(prefixCount).ToList();
            type = call.ReceiverType
                ?? hir.PathPrefixTypeAt(callee, prefixCount)
                ?? MemberCallAnalyzer.FallbackReadPath(prefixParts, callee.Location, scope, analysis);
            var headInScope = scope is not null && MemberCallAnalyzer.HasInScope(scope, parts[0]);
            if (!headInScope && (parts.Count < 3 || type is null))
                return null;
            at = MemberSurfaceAnalyzer.SegmentLocation(callee, parts, parts.Count - 1);
        }
        else
        {
            return null;
        }

        // A member a byte string does not carry is TRULIC2118's to refuse.
        if (type is not null
            && analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Bytes" }
            && BytesMembers.Of(member) is null && !IntrinsicMemberCalls.UniversalProjection(member))
        {
            return null;
        }
        return type is not null && analysis.DeclaresMember(type, member) ? null : (member, at);
    }

    internal static bool QualifiedCallReadsAValue(
        QualifiedNameExpressionSyntax called, BoundScope? scope, ModuleAnalysis analysis)
    {
        if (called.Parts.Count == 0)
            return false;
        if (scope is not null && MemberCallAnalyzer.HasInScope(scope, called.Parts[0]))
            return true;
        if (called.Parts.Count < 3)
            return false;
        var receiver = called.Parts.Take(called.Parts.Count - 1).ToList();
        return MemberCallAnalyzer.FallbackReadPath(receiver, called.Location, scope, analysis) is not null;
    }

    private static bool NeedsParentheses(string name) =>
        IntrinsicMemberCalls.IsReserved(name) && !IntrinsicMemberCalls.ZeroArgument(name);

    private static void CheckParenless(
        BoundExpr node, BoundScope? scope, string member, BoundModule hir, List<Diagnostic> diagnostics)
    {
        var analysis = hir.Analysis;
        if (WouldRefuse(ParenlessSpelling(node.Syntax, member), scope, analysis))
            return;
        var scopeNames = scope is null ? MemberCallAnalyzer.EmptyScopeNames : MemberCallAnalyzer.ScopeNames(scope);
        var view = SyntaxView.Of(node.Syntax);
        if (view is not null
            && BytesMembers.AsMemberPath(view, scopeNames) is { Object: { } obj }
            && BytesMembers.ReceiverIsAByteString(obj, scopeNames, analysis))
        {
            return;
        }
        if ((view as QualifiedNameExpressionSyntax
                ?? (view as CallExpressionSyntax)?.Target as QualifiedNameExpressionSyntax) is { } longer
            && BytesMembers.PathSegments(longer, scopeNames).Any(segment =>
                segment.Member.MemberName == member
                && segment.Member.Object is { } segObj
                && BytesMembers.ReceiverIsAByteString(segObj, scopeNames, analysis)))
        {
            return;
        }
        if (ConstructorPathRoot(node) is ({ } root, var segments)
            && BuiltInConstructors.Of(root) is not null
            && scope?.Binders.Contains(root) != true
            && !segments.TakeWhile(segment => segment != member)
                .Any(IntrinsicMemberCalls.UniversalProjection))
        {
            return;
        }

        var end = node.End;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.IntrinsicCallTypeMismatch,
            ParenlessMessage(member),
            DiagnosticSeverity.Error,
            node.Location)
        {
            Length = end is not null && node.Location.Line == end.Line
                ? Math.Max(1, end.Column - node.Location.Column)
                : 1,
        });
    }

    private static SyntaxNode ParenlessSpelling(SyntaxNode node, string member)
    {
        if (SyntaxView.Of(node) is not CallExpressionSyntax { Target: QualifiedNameExpressionSyntax { Parts.Count: > 2 } called })
            return node;
        for (var i = 1; i < called.Parts.Count - 1; i++)
        {
            if (called.Parts[i] == member)
                return SyntheticQualifiedName(called.Parts.Take(i + 1));
        }
        return node;
    }

    private static SyntaxNode SyntheticQualifiedName(IEnumerable<string> parts)
    {
        var partList = parts.ToList();
        var children = new List<GreenElement>(partList.Count * 2 - 1);
        for (var i = 0; i < partList.Count; i++)
        {
            if (i > 0)
                children.Add(new GreenToken(TokenKind.Dot, ".", ".", null, null));
            var part = partList[i];
            var kind = part.Length > 0 && char.IsUpper(part[0]) ? TokenKind.TypeIdentifier : TokenKind.Identifier;
            children.Add(new GreenToken(kind, part, part, null, null));
        }
        var green = new GreenNode(SyntaxKind.QualifiedNameExpression, children.ToArray());
        var tree = new SyntaxTree(string.Join(".", partList), green, []);
        return tree.Root;
    }

    private static (string? Root, List<string> Segments) ConstructorPathRoot(BoundExpr node)
    {
        var unwrapped = HirBinder.Unwrap(node);
        switch (unwrapped)
        {
            case BoundPath path:
                return (path.Parts[0], path.Parts.Skip(1).ToList());
            case BoundMemberAccess member:
                if (member.WrittenPath is { Count: >= 2 } dotted)
                    return (dotted[0], dotted.Skip(1).ToList());
                var (root, segments) = ConstructorPathRoot(member.Object);
                segments.Add(member.Member);
                return (root, segments);
            case BoundFieldReference { SelfObject: { } self } selfField:
                var (selfRoot, selfSegments) = ConstructorPathRoot(self);
                selfSegments.Add(selfField.Name);
                return (selfRoot, selfSegments);
            case BoundFieldReference { WrittenPath: { Count: >= 2 } selfPath }:
                return (selfPath[0], selfPath.Skip(1).ToList());
            case BoundCall call:
                return ConstructorPathRoot(call.Callee);
            default:
                return (null, []);
        }
    }

    private static string ParenlessMessage(string member)
    {
        var takes = TemporalMembers.ArgumentOf(member) is { } argument
            ? $": it takes a `{argument}`"
            : IntrinsicReceivers.CompletionsFor(member) is [var way, ..] && way.Arity > 0
                ? $": it takes {way.Arity} {Arguments(way.Arity)}, such as `{member}{way.Arguments}`"
                : "";
        return $"`{member}` must be called with parentheses{takes}.";
    }

    private static void Check(
        BoundExpr node,
        BoundScope? scope,
        BoundModule hir,
        List<Diagnostic> diagnostics)
    {
        var analysis = hir.Analysis;
        CheckArgumentTypes(node, scope, hir, diagnostics);
        if (ResolveOperation(node, scope, hir) is not (var memberName, var receiverDescription, var receiver, var arguments, var called))
            return;

        var named = IntrinsicCallSignatures.Named(memberName);
        var collection = IntrinsicCallSignatures.CollectionOperation(memberName);
        if (memberName == "indexOf" && receiver is not null
            && analysis.ResolveBaseType(receiver)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments: [var item] }
            && !analysis.HasDeclaredEquality(item))
            Add($"`indexOf` requires an element type with declared equality, and {MapEntry.Spell(item)} has none.");
        if (named.Count == 0 && collection is null) return;
        if (receiver is not null && analysis.DeclaresMember(receiver, memberName)) return;

        var signature = named.FirstOrDefault(candidate => candidate.Arity == arguments.Length);
        var resolvedReceiver = receiver is null || signature is null
            ? null
            : IntrinsicCallSignatures.ResolveReceiver(signature, receiver, analysis);
        var resolvedCollection = receiver is null || collection is null
            ? null
            : IntrinsicCallSignatures.ResolveCollectionReceiver(collection, receiver, analysis);

        if (IntrinsicCallSignatures.IsCollatedSort(memberName, arguments.Length))
        {
            if (!WouldRefuse(node.Syntax, scope, analysis))
                CheckCollatedSort(node, arguments, resolvedCollection, scope, hir, diagnostics);
            return;
        }
        if (receiver is not null
            && analysis.ResolveBaseType(receiver)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Bytes" })
        {
            return;
        }

        if (named.Count == 0)
        {
            // A declared type carries no collection operation; a built-in receiver keeps its own members (TRULIC2122).
            if (called && collection is not null && receiver is not null && resolvedCollection is null
                && analysis.ResolveBaseType(receiver)?.Base.Identity is BoundTypeIdentity.Declared
                && !WouldRefuse(node.Syntax, scope, analysis))
            {
                Add($"`{memberName}` requires a {ReceiverSpelling(collection.ReceiverKind)} receiver, and "
                    + $"`{receiverDescription}` {MapEntry.TypeClause(receiver)}.");
                return;
            }
            if (called && collection is not null
                && resolvedCollection is not null
                && !WouldRefuse(node.Syntax, scope, analysis))
            {
                if (!IntrinsicCallSignatures.Accepts(collection, arguments.Length))
                {
                    // A keyed row owns the count of its member (CheckArgumentTypes).
                    if (node is BoundCall keyedCall && KeyedRow(keyedCall, scope, hir) is not null) return;
                    if (memberName == "sum" && arguments.IsEmpty && node is BoundCall { Callee: var callee }
                        && callee.View is MemberAccessExpressionSyntax access
                        && callee.WrittenMemberAccess is (var obj, _)
                        && MemberCallAnalyzer.IsUnaryCollectionCall(HirBinder.Unwrap(obj), "map", hir))
                    {
                        diagnostics.Add(new Diagnostic(DiagnosticCodes.IntrinsicCallTypeMismatch,
                            "Pass the selector from `map` directly to `sum`, as in `xs.sum(x => x + 1)`.",
                            DiagnosticSeverity.Error, MemberSpellings.NameLocation(access)) { Length = memberName.Length });
                        return;
                    }
                    Add($"`{memberName}` takes {collection.Arity} {Arguments(collection.Arity)}, and this call passes {arguments.Length}.");
                }
                else if (memberName == "zip" && MemberCallAnalyzer.ReadType(arguments[0], scope, analysis) is { } other
                    && analysis.ResolveBaseType(other)?.Base.Identity is not BoundTypeIdentity.BuiltIn { Name: "List" })
                    Add($"`zip` takes a list as its first argument, and `{arguments[0].Spelling}` {MapEntry.TypeClause(other)}.");
                else
                    CheckCallbackResult(node, memberName, arguments, resolvedCollection, scope, hir, diagnostics);
            }
            return;
        }

        if (WouldRefuse(node.Syntax, scope, analysis))
            return;

        if (signature is null)
        {
            // A keyed row owns the count of its member (CheckArgumentTypes).
            if (node is BoundCall keyedCall && KeyedRow(keyedCall, scope, hir) is not null) return;
            var expected = string.Join(" or ", named.Select(candidate => candidate.Arity));
            Add($"`{memberName}` takes {expected} {Arguments(named[0].Arity)}, and this call passes {arguments.Length}.");
            return;
        }
        if (receiver is not null && resolvedReceiver is null)
        {
            Add($"`{signature.Name}` requires a `{signature.ReceiverType}` receiver, and "
                + $"`{receiverDescription}` {MapEntry.TypeClause(receiver)}."
                + (signature.ReceiverKind == IntrinsicReceiverKind.StringList
                    ? " Render each element as text first, such as with `map(e => e.Text)`."
                    : ""));
            return;
        }

        if (resolvedReceiver is not null && signature.RequiresDeclaredEquality
            && resolvedReceiver.Element is { } element
            && !analysis.HasDeclaredEquality(element))
        {
            Add($"`{signature.Name}` requires an element type with declared equality, and {MapEntry.Spell(element)} has none.");
            return;
        }

        void Add(string message)
        {
            var end = node.End;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.IntrinsicCallTypeMismatch,
                message,
                DiagnosticSeverity.Error,
                node.Location)
            {
                Length = end is not null && node.Location.Line == end.Line
                    ? Math.Max(1, end.Column - node.Location.Column)
                    : 1,
            });
        }
    }

    private static (string MemberName, string ReceiverDescription, BoundType? Receiver, ImmutableArray<BoundExpr> Arguments, bool Called)?
        ResolveOperation(BoundExpr node, BoundScope? scope, BoundModule hir)
    {
        var analysis = hir.Analysis;
        if (node is BoundCall call)
        {
            var callee = HirBinder.Unwrap(call.Callee);
            if (callee.WrittenMemberAccess is (var obj, var memberName))
            {
                var receiverExpr = HirBinder.Unwrap(obj);
                var receiver = call.ReceiverType ?? MemberCallAnalyzer.ReadType(receiverExpr, scope, analysis);
                return (memberName, HirReader.DescribeInput(receiverExpr), receiver, call.Arguments, true);
            }
            if (callee is BoundMemberAccess ma)
            {
                var receiverExpr = HirBinder.Unwrap(ma.Object);
                var receiver = call.ReceiverType
                    ?? (ma.Symbol is BoundMemberSymbol { Owner: { } owner } ? owner : null)
                    ?? MemberCallAnalyzer.ReadType(receiverExpr, scope, analysis);
                if (receiver is null) return null;
                return (ma.Member, HirReader.DescribeInput(receiverExpr), receiver, call.Arguments, true);
            }
            if (call.WrittenCallPath is { Count: >= 2 } parts)
            {
                var member = parts[parts.Count - 1];
                var prefixCount = parts.Count - 1;
                var prefixParts = parts.Take(prefixCount).ToList();
                var receiver = call.ReceiverType
                    ?? (callee is BoundPath { Symbol: BoundMemberSymbol { Owner: { } owner } } ? owner : null)
                    ?? hir.PathPrefixTypeAt(callee, prefixCount)
                    ?? MemberCallAnalyzer.FallbackReadPath(prefixParts, callee.Location, scope, analysis);
                if (receiver is null) return null;
                return (member, string.Join(".", prefixParts), receiver, call.Arguments, true);
            }
            return null;
        }

        if (node.WrittenMemberAccess is (var accessObj, var accessName))
        {
            var receiverExpr = HirBinder.Unwrap(accessObj);
            var receiver = MemberCallAnalyzer.ReadType(receiverExpr, scope, analysis);
            return (accessName, HirReader.DescribeInput(receiverExpr), receiver, ImmutableArray<BoundExpr>.Empty, false);
        }
        if (node.WrittenPath is { Count: >= 2 } pathParts)
        {
            var member = pathParts[pathParts.Count - 1];
            var prefixCount = pathParts.Count - 1;
            var prefixParts = pathParts.Take(prefixCount).ToList();
            var receiver = (node is BoundPath { Symbol: BoundMemberSymbol { Owner: { } owner } } ? owner : null)
                ?? hir.PathPrefixTypeAt(node, prefixCount)
                ?? MemberCallAnalyzer.FallbackReadPath(prefixParts, node.Location, scope, analysis);
            if (receiver is null) return null;
            return (member, string.Join(".", prefixParts), receiver, ImmutableArray<BoundExpr>.Empty, false);
        }
        return null;
    }

    private static (string MemberName, BoundType Base, string Kind, IReadOnlyList<IntrinsicArgument> Expected)?
        KeyedRow(BoundCall call, BoundScope? scope, BoundModule hir)
    {
        var analysis = hir.Analysis;
        var callee = HirBinder.Unwrap(call.Callee);
        if (call.WrittenCallPath is [var ownerName, var methodName]
            && call.Target is not BoundDeclarationSymbol
            && scope?.BoundTypes.ContainsKey(ownerName) != true
            && IntrinsicCallSignatures.ConstructorArguments(ownerName, methodName) is { } arguments)
            return (methodName, analysis.BuiltInType(ownerName, call.Location), ownerName, arguments);
        string memberName;
        BoundType? receiver;
        if (callee.WrittenMemberAccess is (var obj, var accessName))
        {
            memberName = accessName;
            if (!IntrinsicMemberCalls.IsReserved(memberName)) return null;
            receiver = analysis.Facts.JudgedReceiverOf(call.Syntax) ?? call.ReceiverType ?? MemberCallAnalyzer.ReadType(obj, scope, analysis);
        }
        else if (callee is BoundMemberAccess ma)
        {
            memberName = ma.Member;
            if (!IntrinsicMemberCalls.IsReserved(memberName)) return null;
            receiver = call.ReceiverType ?? MemberCallAnalyzer.ReadType(ma.Object, scope, analysis);
        }
        else if (call.WrittenCallPath is { Count: >= 2 } parts)
        {
            memberName = parts[parts.Count - 1];
            if (!IntrinsicMemberCalls.IsReserved(memberName)) return null;
            var prefixCount = parts.Count - 1;
            receiver = call.ReceiverType
                ?? hir.PathPrefixTypeAt(callee, prefixCount)
                ?? MemberCallAnalyzer.FallbackReadPath(parts.Take(prefixCount).ToList(), callee.Location, scope, analysis);
        }
        else
        {
            return null;
        }

        if (receiver is null
            || analysis.ResolveBaseType(receiver)?.Base is not { Identity: BoundTypeIdentity.BuiltIn kind } baseType
            || IntrinsicCallSignatures.ArgumentsOf(kind.Name, memberName) is not { } expected
            || WouldRefuse(call.Syntax, scope, analysis))
        {
            return null;
        }
        return (memberName, baseType, kind.Name, expected);
    }

    internal static IEnumerable<(LiteralExpressionSyntax Literal, string TypeName)> TargetTypedArgumentLiterals(
        ParsedModule module, ModuleAnalysis analysis)
    {
        var hir = HirBinder.BindOver(module, analysis);
        foreach (var node in MemberCallAnalyzer.MemberOperations(hir))
        {
            var scope = hir.ScopeAt(node);
            if (node is not BoundCall call
                || KeyedRow(call, scope, hir) is not (_, var baseType, var kind, var expected)
                || expected.Count != call.Arguments.Length)
            {
                continue;
            }
            var element = kind is "List" or "Set" && baseType.TypeArguments.Count == 1 ? baseType.TypeArguments[0] : null;
            var (mapKey, mapValue) = kind == "Map" && baseType.TypeArguments.Count == 2
                ? (baseType.TypeArguments[0], baseType.TypeArguments[1])
                : ((BoundType?)null, (BoundType?)null);
            for (var i = 0; i < expected.Count; i++)
            {
                if (IntrinsicCallSignatures.ArgumentSlot(
                        expected[i], element, mapKey, mapValue, analysis, call.Location) is not { } slot)
                    continue;
                var arg = HirBinder.Unwrap(call.Arguments[i]);
                if (!arg.Synthesized
                    && SyntaxView.Of(arg.Syntax) is LiteralExpressionSyntax literal
                    && IntrinsicCallSignatures.StringLiteralScalarAt(literal, slot, analysis) is { } scalar)
                {
                    yield return (literal, scalar);
                }
            }
        }
    }

    internal static IEnumerable<(SyntaxView Node, BoundType Type, BoundType Slot, BoundType OuterSlot)>
        BranchArgumentMismatches(BoundExpr argument, BoundType slot, ModuleAnalysis analysis)
    {
        if (argument.Synthesized || SyntaxView.Of(argument.Syntax) is not { } argView || !ResultFlow.Branches(argView)) yield break;
        foreach (var result in analysis.Facts.ResultsAt(argument.Syntax, slot, analysis))
        {
            var resultNode = result.Node;
            var resultSlot = result.Slot;
            while (resultNode is SomeExpressionSyntax { Value: { } payload }
                   && analysis.ResolveBaseType(resultSlot)?.Base is
                       { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payloadSlot] }
                   && NumericNarrowingAnalyzer.IsConstant(payload))
            {
                (resultNode, resultSlot) = (payload, payloadSlot);
            }
            var judged = ReferenceEquals(resultSlot, result.Slot) ? result.Type : analysis.Facts.TypeOf(resultNode);
            if (judged is not { } resultType
                || analysis.ValueFitsSlot(resultType, resultSlot)
                || IntrinsicCallSignatures.ConstantSpellsSlot(resultNode, resultSlot, analysis))
            {
                continue;
            }
            yield return (resultNode, resultType, resultSlot, result.Slot);
        }
    }

    private static void CheckArgumentTypes(
        BoundExpr node, BoundScope? scope, BoundModule hir, List<Diagnostic> diagnostics)
    {
        if (node is not BoundCall call) return;
        if (KeyedRow(call, scope, hir) is not (var memberName, var baseType, var kind, var expected)) return;
        var analysis = hir.Analysis;

        if (expected.Count != call.Arguments.Length)
        {
            var end = call.End;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.IntrinsicCallTypeMismatch,
                $"`{memberName}` on {TypeProse.Describe(kind)} takes {expected.Count} "
                    + $"{Arguments(expected.Count)}, and this call passes {call.Arguments.Length}.",
                DiagnosticSeverity.Error,
                call.Location)
            {
                Length = end is not null && call.Location.Line == end.Line
                    ? Math.Max(1, end.Column - call.Location.Column)
                    : 1,
            });
            return;
        }

        if (HirBinder.Unwrap(call.Callee).WrittenMemberAccess is (var receiverObj, _)
            && analysis.Facts.HasSiblingRefusalBelow(HirBinder.Unwrap(receiverObj).Syntax, analysis))
            return;

        var element = kind is "List" or "Set" && baseType.TypeArguments.Count == 1 ? baseType.TypeArguments[0] : null;
        var (mapKey, mapValue) = kind == "Map" && baseType.TypeArguments.Count == 2
            ? (baseType.TypeArguments[0], baseType.TypeArguments[1])
            : ((BoundType?)null, (BoundType?)null);
        // A container converts to its slot as at a declared slot, but not to the type that a list at an inferred slot has by itself.
        var own = analysis.Facts.JudgedReceiverOf(call.Syntax);
        for (var i = 0; i < expected.Count; i++)
        {
            var argExpr = HirBinder.Unwrap(call.Arguments[i]);
            // The slot owner judges an item a fold's step adds at its slot, but not when the list has another type by itself.
            if ((own is null || call.ReceiverType is not { } built || ModuleAnalysis.SameType(own, built))
                && analysis.IsFoldStepItem(argExpr.Syntax)) continue;
            var slot = IntrinsicCallSignatures.ArgumentSlot(
                expected[i], element, mapKey, mapValue, analysis, call.Location);
            if (analysis.Facts.HasSiblingRefusalBelow(argExpr.Syntax, analysis)) continue;
            // The result slot already checks the item in List.add, which can widen with the list.
            if (slot is not null && (kind, memberName) != ("List", "add")
                && analysis.ResolveBaseType(slot)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Integer" })
                IntegerRangeAnalyzer.CheckSlotLiterals(argExpr, slot, analysis, diagnostics);
            var argument = MemberCallAnalyzer.ReadType(argExpr, scope, analysis);
            if (slot is not null && (argument is null || analysis.ValueFitsSlot(argument, slot))
                && !argExpr.Synthesized && SyntaxView.Of(argExpr.Syntax) is { } argView && ResultFlow.Branches(argView))
            {
                foreach (var (resultNode, resultType, resultSlot, outerSlot) in BranchArgumentMismatches(argExpr, slot, analysis))
                {
                    if (own is null && ConversionLattice.StoredLands(analysis.AtItsUnion(resultType), resultSlot, analysis)) continue;
                    var boundResult = hir.Bind(resultNode.Node);
                    var resultEnd = boundResult.End;
                    var (resultName, resultSlotName) = TypeProse.Spellings(resultType, resultSlot);
                    var outerSlotName = ReferenceEquals(resultSlot, outerSlot) ? resultSlotName : outerSlot.Name.Format();
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.IntrinsicArgumentType,
                        $"`{memberName}` on {TypeProse.Describe(kind)} takes "
                            + (expected[i].Kind == IntrinsicArgumentKind.Element
                                ? $"an element of type `{outerSlotName}`"
                                : $"a `{outerSlotName}` argument")
                            + (ReferenceEquals(resultSlot, outerSlot) ? "" : $" (a `{resultSlotName}` inside its `Some`)")
                            + $", and the result `{boundResult.Spelling}` of its argument "
                            + $"{MapEntry.TypeClause(resultType, resultName)}.",
                        DiagnosticSeverity.Error,
                        boundResult.Location)
                    {
                        Length = resultEnd is not null && boundResult.Location.Line == resultEnd.Line
                            ? Math.Max(1, resultEnd.Column - boundResult.Location.Column)
                            : 1,
                    });
                }
                continue;
            }
            if (slot is null || argument is null || analysis.ValueFitsSlot(argument, slot)) continue;
            if (own is null && ConversionLattice.StoredLands(analysis.AtItsUnion(argument), slot, analysis)) continue;
            if (argExpr.View is { } constArgView && IntrinsicCallSignatures.ConstantSpellsSlot(constArgView, slot, analysis)) continue;

            var position = expected.Count > 1 ? $" at position {i + 1}" : string.Empty;
            // Two declarations that spell alike are named by module.
            var (argumentName, slotName) = TypeProse.Spellings(argument, slot);
            var requirement = expected[i].Kind switch
            {
                IntrinsicArgumentKind.SetOfElement => $"a set of type `{slotName}`{position}",
                IntrinsicArgumentKind.ListOfElement => $"a list of type `{slotName}`{position}",
                IntrinsicArgumentKind.MapKey => $"a key {MapEntry.SlotClause(slot, slotName)}{position}",
                IntrinsicArgumentKind.MapValue => $"a value {MapEntry.SlotClause(slot, slotName)}{position}",
                IntrinsicArgumentKind.Element => MapEntry.Describe(slot) is { } entry
                    ? entry + position
                    : $"an element of type `{slotName}`{position}",
                _ => $"{TypeProse.Describe(slot.Name.Head)} argument{position}",
            };
            var written = argExpr is BoundConditional or BoundMatch or BoundTable
                ? HirReader.DescribeInput(argExpr)
                : argExpr.Spelling;
            var end = argExpr.End;
            var start = argExpr.Location;
            var refusal = argExpr.View is { } literalArgView
                ? IntrinsicCallSignatures.LiteralTextRefusal(
                    literalArgView, slot, analysis, $"the argument of `{memberName}`")
                : null;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.IntrinsicArgumentType,
                $"`{memberName}` on {TypeProse.Describe(kind)} takes {requirement}"
                    + (refusal is null
                        ? $", and `{written}` {MapEntry.TypeClause(argument, argumentName)}."
                        : ". " + refusal.Message),
                DiagnosticSeverity.Error,
                start)
            {
                Length = end is not null && start.Line == end.Line
                    ? Math.Max(1, end.Column - start.Column)
                    : 1,
            });
        }
    }

    private static void CheckCollatedSort(
        BoundExpr node,
        ImmutableArray<BoundExpr> arguments,
        ResolvedBoundCollectionReceiver? receiver,
        BoundScope? scope,
        BoundModule hir,
        List<Diagnostic> diagnostics)
    {
        var analysis = hir.Analysis;
        string? message = null;
        if (receiver?.Element is not { } element)
        {
            message = "`sort` with a collation requires a `List` or a `Map` receiver.";
        }
        else if (HirBinder.Unwrap(arguments[0]) is not BoundLambda selector
                 || LambdaResultType(selector, element, scope, hir) is not { } result
                 || analysis.ResolveBaseType(result)?.Base.Identity is not BoundTypeIdentity.BuiltIn { Name: "String" })
        {
            message = "`sort` with a collation requires a selector that returns `String`.";
        }
        else if (HirBinder.Unwrap(arguments[1]) is not BoundReference { WrittenName: "Collation" } capArg
                 || MemberCallAnalyzer.ReadType(capArg, scope, analysis) is not { } capability
                 || analysis.ResolveBaseType(capability)?.Base.Identity is not BoundTypeIdentity.BuiltIn { Name: "Collation" })
        {
            message = "`sort` with a collation requires the declared `Collation` capability.";
        }

        if (message is null) return;
        var end = node.End;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.IntrinsicCallTypeMismatch,
            message,
            DiagnosticSeverity.Error,
            node.Location)
        {
            Length = end is not null && node.Location.Line == end.Line
                ? Math.Max(1, end.Column - node.Location.Column)
                : 1,
        });
    }

    private static readonly HashSet<string> PredicateMembers =
        new(StringComparer.Ordinal) { "filter", "any", "all", "count" };

    private static void CheckCallbackResult(
        BoundExpr node,
        string name,
        ImmutableArray<BoundExpr> arguments,
        ResolvedBoundCollectionReceiver receiver,
        BoundScope? scope,
        BoundModule hir,
        List<Diagnostic> diagnostics)
    {
        var analysis = hir.Analysis;
        var predicate = PredicateMembers.Contains(name);
        if (!predicate && name != "sum") return;
        if (receiver.Element is not { } element
            || HirBinder.Unwrap(arguments[0]) is not BoundLambda callback
            || LambdaResultType(callback, element, scope, hir) is not { } returned)
        {
            return;
        }
        var fits = predicate
            ? analysis.ResolveBaseType(returned)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Boolean" }
            : HirReader.SumWidth(returned, analysis) is not null;
        if (fits) return;
        var requirement = predicate ? "a predicate that returns `Boolean`" : "a selector that returns a number";
        var end = node.End;
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.IntrinsicCallTypeMismatch,
            $"`{name}` requires {requirement}, and "
            + $"`{callback.Spelling}` returns {MapEntry.Spell(returned)}.",
            DiagnosticSeverity.Error,
            node.Location)
        {
            Length = end is not null && node.Location.Line == end.Line
                ? Math.Max(1, end.Column - node.Location.Column)
                : 1,
        });
    }

    internal static BoundType? LambdaResultType(
        BoundLambda lambda, BoundType parameterType, BoundScope? scope, BoundModule hir)
    {
        if (lambda.Parameters is not [var parameter])
            return null;
        if (HirBinder.Unwrap(lambda.Body).Type is { } known)
            return known;
        if (lambda.Body.Synthesized)
            return null;
        var name = parameter.Name;
        var lambdaScope = scope is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : MemberCallAnalyzer.ScopeNames(scope);
        lambdaScope[name] = HirReader.ScopeName(parameterType);
        var lambdaTypes = new Dictionary<string, WrittenType>(StringComparer.Ordinal);
        if (scope is not null)
            foreach (var pair in scope.Types)
                lambdaTypes[pair.Key] = pair.Value;
        lambdaTypes.Remove(name);
        var lambdaBoundTypes = new Dictionary<string, BoundType>(StringComparer.Ordinal);
        if (scope is not null)
            foreach (var pair in scope.BoundTypes)
                lambdaBoundTypes[pair.Key] = pair.Value;
        lambdaBoundTypes[name] = parameterType;
        var lambdaBinders = scope is null
            ? new HashSet<string>(StringComparer.Ordinal) { name }
            : new HashSet<string>(scope.Binders, StringComparer.Ordinal) { name };
        return HirReader.After.Read(
            lambda.Body.Syntax, lambdaScope, lambdaTypes, lambdaBoundTypes, hir.Analysis, lambdaBinders);
    }

    private static string ReceiverSpelling(CollectionReceiverKind kind) => kind switch
    {
        CollectionReceiverKind.List => "`List<T>`",
        CollectionReceiverKind.Map => "`Map<K, V>`",
        CollectionReceiverKind.MapOrSet => "`Map<K, V>` or `Set<T>`",
        CollectionReceiverKind.String => "`String`",
        CollectionReceiverKind.ListOrMap => "`List<T>` or `Map<K, V>`",
        CollectionReceiverKind.ListOrString => "`List<T>` or `String`",
        _ => "`List<T>`, `Map<K, V>` or `String`",
    };

    private static bool WouldRefuse(SyntaxNode node, BoundScope? scope, ModuleAnalysis analysis) =>
        SyntaxView.Of(node) is { } view
        && (scope is null
            ? IntrinsicReceivers.WouldRefuse(
                view, MemberCallAnalyzer.EmptyScopeNames, MemberCallAnalyzer.EmptyTypes, null, analysis)
            : IntrinsicReceivers.WouldRefuse(
                view, MemberCallAnalyzer.ScopeNames(scope), scope.Types, scope.BoundTypes, analysis));

    private static string Arguments(int count) => count == 1 ? "argument" : "arguments";
}
