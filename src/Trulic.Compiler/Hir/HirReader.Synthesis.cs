using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;
using ArithmeticPolicy = Trulic.Compiler.Analysis.ScalarArithmeticPolicy;

namespace Trulic.Compiler.Hir;

internal sealed partial class HirReader
{
    private readonly record struct MemberPath(
        SyntaxView? ObjectView,
        IReadOnlyList<string>? ObjectParts,
        SourceLocation ObjectLocation,
        string MemberName);

    private static MemberPath? AsMemberPath(SyntaxView? node, IReadOnlyDictionary<string, string> scope) =>
        UnwrapParens(node) switch
        {
            MemberAccessExpressionSyntax { Object: { } obj, MemberName: { } memberName } =>
                new MemberPath(obj, null, obj.Location, memberName),
            MemberAccessPatternSyntax { Object: { } obj, MemberName: { } memberName } =>
                new MemberPath(obj, null, obj.Location, memberName),
            QualifiedNameExpressionSyntax { Parts.Count: 2 } qualified when scope.ContainsKey(qualified.Parts[0]) =>
                new MemberPath(null, [qualified.Parts[0]], qualified.Location, qualified.Parts[1]),
            QualifiedNameExpressionSyntax { Parts.Count: > 2 } longer =>
                new MemberPath(null, Slice(longer.Parts, longer.Parts.Count - 1), longer.Location, longer.Parts[longer.Parts.Count - 1]),
            _ => null,
        };

    private static string[] Slice(IReadOnlyList<string> parts, int count)
    {
        var result = new string[count];
        for (var i = 0; i < count; i++) result[i] = parts[i];
        return result;
    }

    private static SyntaxView? UnwrapParens(SyntaxView? node)
    {
        while (true)
        {
            if (node is ParenthesizedExpressionSyntax { Expression: { } expr })
                node = expr;
            else if (node is ParenthesizedPatternSyntax { Pattern: { } pat })
                node = pat;
            else
                return node;
        }
    }

    private static bool IsConstantExpression(SyntaxView value) => UnwrapParens(value) switch
    {
        LiteralExpressionSyntax or LiteralPatternSyntax => true,
        UnaryExpressionSyntax { Operator: "-", Operand: { } operand } => IsConstantExpression(operand),
        UnaryPatternSyntax { FoldedSignedLiteral: not null } => true,
        UnaryPatternSyntax { Operator: "-", Operand: { } operand } => IsConstantExpression(operand),
        BinaryExpressionSyntax { Operator: "+" or "-" or "*", Left: { } left, Right: { } right } =>
            IsConstantExpression(left) && IsConstantExpression(right),
        BinaryPatternSyntax { Operator: "+" or "-" or "*", Left: { } left, Right: { } right } =>
            IsConstantExpression(left) && IsConstantExpression(right),
        _ => false,
    };

    private static string? ClassifyScalarLiteralConstructor(CallExpressionSyntax call, ModuleAnalysis analysis) =>
        call.Target is NameExpressionSyntax { Name: { } head }
        && ScalarLiteralConstructors.Names.Contains(head)
        && call.Arguments.Count == 1
        && !analysis.DeclarationClaimsBuiltInName(head)
        && call.Arguments[0] is LiteralExpressionSyntax { LiteralKind: LiteralKind.String }
            ? head
            : null;

    private bool IfResultTypes(
        SyntaxView node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders,
        List<BoundType> into)
    {
        var unwrapped = UnwrapParens(node);
        var value = unwrapped is ExpressionStatementSyntax { Expression: { } inner } ? inner : unwrapped;
        if (value is null) return false;
        if (value is TernaryExpressionSyntax conditional)
        {
            return conditional.ThenBranch is { } thenBranch
                && conditional.ElseBranch is { } elseBranch
                && IfResultTypes(thenBranch, scope, types, boundTypes, analysis, binders, into)
                && IfResultTypes(elseBranch, scope, types, boundTypes, analysis, binders, into);
        }
        if (Read(value, scope, types, boundTypes, analysis, binders) is not { } type)
            return false;
        into.Add(type);
        return true;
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

    public static bool IsWildcard(SyntaxView? pattern) => SyntaxPatternHelpers.IsWildcard(pattern);

    public static bool IsWildcard(SyntaxNode? pattern) => IsWildcard(SyntaxView.Of(pattern));

    internal BoundType? Read(
        SyntaxNode? node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null) =>
        SyntaxView.Of(node) is { } view
            ? Read(view, scope, types, boundTypes, analysis, binders)
            : null;

    internal BoundType? Read(
        SyntaxView? node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null)
    {
        if (UnwrapParens(node) is not { } unwrapped)
            return null;
        // The typing pass takes `self.Field` as written, and records no type for it; a reader after it reads the
        // field by its name.
        Func<SyntaxView, BoundType?>? recorded = null;
        if (!TypingOf(analysis))
        {
            if (SelfFieldPath(unwrapped, scope) is { } selfField)
                return ReadSelfField(selfField, unwrapped, scope, types, boundTypes, analysis, binders);
            if (analysis.Facts.TryGetType(unwrapped, out var known)) return known;
            recorded = analysis.Facts.TypeOf;
        }
        if (FoundSoFar(unwrapped, analysis) is not { } found)
            return Synthesize(unwrapped, scope, types, boundTypes, analysis, binders, recorded);
        var place = new Place(unwrapped.Node, analysis, scope, types, boundTypes, binders);
        if (found.Types.TryGetValue(place, out var type))
            return type;
        found.Enter();
        try
        {
            return found.Types[place] = Synthesize(unwrapped, scope, types, boundTypes, analysis, binders, recorded);
        }
        finally
        {
            found.Leave();
        }
    }

    // A case with much of its own has its own method, to keep the stack of each level small (ADR-0104).
    internal BoundType? Synthesize(
        SyntaxView node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null,
        Func<SyntaxView, BoundType?>? knownTypes = null)
    {
        if (UnwrapParens(node) is not { } current)
            return null;
        node = current;
        if (!TypingOf(analysis) && SelfFieldPath(node, scope) is { } selfField)
            return ReadSelfField(selfField, node, scope, types, boundTypes, analysis, binders);
        var lookupKnown = knownTypes ?? KnownTo(analysis);
        if (lookupKnown?.Invoke(node) is { } known)
            return known;
        if (node is LiteralExpressionSyntax or LiteralPatternSyntax or UnaryPatternSyntax { FoldedSignedLiteral: not null })
            return LiteralType(node, analysis);

        if (node is NameExpressionSyntax { Name: { } boundIdName }
            && boundTypes is not null
            && boundTypes.TryGetValue(boundIdName, out var bound))
            return bound;

        if (node is NameExpressionSyntax { Name: { } idName } && types.TryGetValue(idName, out var typed))
            return analysis.BindType(typed);

        if (node is NamePatternSyntax { Name: { } patIdName })
        {
            if (boundTypes is not null && boundTypes.TryGetValue(patIdName, out var patBound))
                return patBound;
            if (types.TryGetValue(patIdName, out var patTyped))
                return analysis.BindType(patTyped);
        }

        if (node is QualifiedNameExpressionSyntax { Parts.Count: >= 2 } examplePath
            && !scope.ContainsKey(examplePath.Parts[0])
            && binders?.Contains(examplePath.Parts[0]) != true
            && NamesAnExample(examplePath.Parts, analysis))
        {
            return analysis.ExamplePathType(examplePath.Parts) is { } examplePathType
                ? analysis.Relocate(examplePathType, node.Location)
                : SynthesizeLastSegmentAsMember(
                    examplePath.Parts, examplePath.Location, scope, types, boundTypes, analysis, binders);
        }

        if (node is ExpressionStatementSyntax { Expression: { } wrappedExpr })
            return Read(wrappedExpr, scope, types, boundTypes, analysis, binders);

        if (node is MatchExpressionSyntax or TableExpressionSyntax || SyntaxBlockReturn.IsLambdaBody(node))
            return SynthesizeBranches(node, scope, types, boundTypes, analysis);

        if (node is TernaryExpressionSyntax conditional)
        {
            var results = new List<BoundType>();
            return IfResultTypes(conditional, scope, types, boundTypes, analysis, binders, results)
                   && ConversionLattice.CommonType(results, analysis) is { } join
                ? analysis.Relocate(join, conditional.Location)
                : null;
        }

        if (node is WithExpressionSyntax { Base: { } withBase })
            return Read(withBase, scope, types, boundTypes, analysis, binders) is { } baseType
                ? analysis.Relocate(baseType, node.Location)
                : null;

        if (node is BinaryExpressionSyntax { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" or "&&" or "||" }
            or BinaryPatternSyntax { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" or "&&" or "||" }
            or UnaryExpressionSyntax { Operator: "not" or "!" }
            or UnaryPatternSyntax { Operator: "not" or "!" })
            return analysis.BuiltInType("Boolean", node.Location);

        if (node is BinaryExpressionSyntax { Operator: "+" or "-" or "*", Left: { } left, Right: { } right } sum)
            return SynthesizeSum(sum.Operator, left, right, node.Location, scope, types, boundTypes, analysis, binders);

        if (node is BinaryPatternSyntax { Operator: "+" or "-" or "*", Left: { } patLeft, Right: { } patRight } patSum)
            return SynthesizeSum(patSum.Operator, patLeft, patRight, node.Location, scope, types, boundTypes, analysis, binders);

        // Grid operations and division preserve Rational through containers.
        if (node is RoundedExpressionSyntax
            or BinaryExpressionSyntax { Operator: "/" }
            or BinaryPatternSyntax { Operator: "/" })
        {
            return ArithmeticResult(node, BuiltInBaseOfParts(node, scope, types, boundTypes, analysis, binders))
                is { } hostType
                ? analysis.BuiltInType(hostType, node.Location)
                : null;
        }

        if (node is UnaryExpressionSyntax { Operator: "-", Operand: { } operand })
            return SynthesizeNegation(operand, node.Location, scope, types, boundTypes, analysis, binders);

        if (node is UnaryPatternSyntax { Operator: "-", Operand: { } patOperand })
            return SynthesizeNegation(patOperand, node.Location, scope, types, boundTypes, analysis, binders);

        if (node is ListExpressionSyntax { Elements.Count: > 0 } list
            && ComposeList(list, scope, types, boundTypes, analysis, binders).ElementType is { } element)
            return analysis.BuiltInType("List", [element], list.Location);

        if (node is SetExpressionSyntax set)
            return analysis.BindType(set.Type);
        if (node is ConstructExpressionSyntax { Type: { } constructType })
            return analysis.ConstructType(constructType)
                   ?? (constructType.Name is { } constructName
                       && constructName.Split('.') is { Length: >= 2 } constructParts
                       && !scope.ContainsKey(constructParts[0])
                       && binders?.Contains(constructParts[0]) != true
                           ? VariantValueBoundType(constructParts, analysis, node.Location)
                           : null);

        if (node is SomeExpressionSyntax { Value: { } someVal } some
            && !IsConstantExpression(someVal)
            && Read(someVal, scope, types, boundTypes, analysis, binders) is { } payload)
        {
            return analysis.BuiltInType("Option", [payload], some.Location);
        }

        if (node is CallExpressionSyntax { Target: QualifiedNameExpressionSyntax { Parts: [var owner, var operation] } } direct
            && !scope.ContainsKey(owner)
            && IntrinsicConstructorTable.SignatureOf(owner, operation, direct.Arguments.Count) is { } signature)
        {
            var constructed = signature.Kind switch
            {
                Lowering.ConstructorPolicy.IntrinsicConstructorKind.ListRange =>
                    analysis.BuiltInType("List", [analysis.BuiltInType("Integer", node.Location)], node.Location),
                Lowering.ConstructorPolicy.IntrinsicConstructorKind.IntegerTryParse or Lowering.ConstructorPolicy.IntrinsicConstructorKind.DecimalTryParse =>
                    analysis.BuiltInType(owner, node.Location),
                _ => null,
            };
            if (constructed is not null) return analysis.BuiltInType("Option", [constructed], node.Location);
        }

        if (node is CallExpressionSyntax repeat
            && ListBuilders.IsRepeat(repeat)
            && Read(
                repeat.Arguments[0], scope, types, boundTypes, analysis, binders) is { } repeated)
        {
            return analysis.BuiltInType("List", [repeated], repeat.Location);
        }

        if (node is IndexExpressionSyntax { Collection: { } indexCollection })
            return Read(indexCollection, scope, types, boundTypes, analysis, binders) is { } collection
                ? ListElementOf(collection, analysis)
                : null;

        if (node is MemberAccessExpressionSyntax { Object: { } memberObj, MemberName: { } memberName }
            && TrySynthesizeMemberRead(
                memberObj, memberName, node.Location, scope, types, boundTypes, analysis, binders, out var memberType))
            return memberType;

        if (node is CallExpressionSyntax call
            && SynthesizeReceiverCall(call, scope, types, boundTypes, analysis, binders) is { } receiverCall)
            return receiverCall;

        if (SynthesizeProperty(node, scope, types, boundTypes, analysis, binders) is { } property)
            return property;

        if (node is CallExpressionSyntax { Target: MemberAccessExpressionSyntax { Object: { } ufcsObj, MemberName: { } ufcsMember } } ufcsCall
            && Read(ufcsObj, scope, types, boundTypes, analysis, binders) is { } ufcsReceiver
            && analysis.UfcsCallResultType(
                ufcsMember, ufcsCall.Arguments.Count, ufcsReceiver, node.Location) is { } ufcsResult)
        {
            return ufcsResult;
        }

        return SynthesizeDeclared(node, scope, types, boundTypes, analysis, binders);
    }

    private static BoundType? LiteralType(SyntaxView node, ModuleAnalysis analysis) =>
        (node switch
        {
            LiteralExpressionSyntax literal => LiteralShapes.DefaultLiteralTypeName(literal.LiteralKind),
            LiteralPatternSyntax literal => LiteralShapes.DefaultLiteralTypeName(literal.LiteralKind),
            UnaryPatternSyntax { FoldedSignedLiteral: { } folded } => LiteralShapes.DefaultLiteralTypeName(folded.Kind),
            _ => null,
        }) is { } name
            ? analysis.BuiltInType(name, node.Location)
            : null;

    private static bool NamesAnExample(IReadOnlyList<string> parts, ModuleAnalysis analysis) =>
        analysis.ExampleRoot(parts) is { } root && analysis.BindType(root.Type) is not null;

    private BoundType? SynthesizeBranches(
        SyntaxView node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        var branchSites = BranchResults(node, scope, types, boundTypes, analysis);
        var expected = node switch
        {
            MatchExpressionSyntax match => match.Arms.Count,
            TableExpressionSyntax table => table.Rows.Count,
            _ => SyntaxBlockReturn.ReturnedExpressions((BlockSyntax)node).Count(),
        };
        if (expected == 0) return null;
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
        return ConversionLattice.CommonType(candidates, analysis) is { } common ? analysis.Relocate(common, node.Location) : null;
    }

    private BoundType? SynthesizeSum(
        string @operator,
        SyntaxView left,
        SyntaxView right,
        SourceLocation location,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        var leftType = Read(left, scope, types, boundTypes, analysis, binders);
        var rightType = Read(right, scope, types, boundTypes, analysis, binders);
        return SumResult(@operator, BuiltInBaseName(leftType, analysis), BuiltInBaseName(rightType, analysis)) is { } sum
            ? analysis.BuiltInType(sum, location)
            : null;
    }

    private BoundType? SynthesizeNegation(
        SyntaxView operand,
        SourceLocation location,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders) =>
        BuiltInBaseName(Read(operand, scope, types, boundTypes, analysis, binders), analysis) is { } operandBase
        && ConversionLattice.IsNumeric(operandBase)
            ? analysis.BuiltInType(NegatedBase(operandBase)!, location)
            : null;

    private static BoundType? ListElementOf(BoundType collection, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(collection)?.Base is
            { Identity: BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments: [var element] }
            ? element
            : null;

    /// <summary>Whether <paramref name="memberName"/> is a field that the object declares. A field whose own type does not
    /// bind has a null <paramref name="type"/>.</summary>
    private bool TrySynthesizeMemberRead(
        SyntaxView memberObj,
        string memberName,
        SourceLocation location,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders,
        out BoundType? type)
    {
        var objectType = Read(memberObj, scope, types, boundTypes, analysis, binders);
        if (memberName == "Length"
            && objectType is not null
            && analysis.ResolveBaseType(objectType)?.Base.Identity is
                BoundTypeIdentity.BuiltIn { Name: "String" or "Bytes" or "List" or "Map" or "Set" })
        {
            type = analysis.BuiltInType("Integer", location);
            return true;
        }
        if (objectType is not null)
        {
            var ownedField = analysis.MemberTypeOf(objectType, memberName)
                ?? (memberName == "Value" ? ValueOf(objectType, analysis) : null);
            type = ownedField is null ? null : analysis.Relocate(ownedField, location);
            return ownedField is not null;
        }
        var declaredField = DeclaredName(memberObj, scope, analysis) is { } declaredObject
            ? ResolveMemberTypeRef(declaredObject, memberName, analysis)
            : null;
        type = declaredField is null ? null : analysis.BindType(declaredField);
        return declaredField is not null;
    }

    private BoundType? SynthesizeReceiverCall(
        CallExpressionSyntax call,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        if (AsMemberPath(call.Target, scope) is not { } calledMember)
            return null;
        var receiver = ReadMemberObject(calledMember, scope, types, boundTypes, analysis, binders);
        var signature = IntrinsicCallSignatures.Named(MemberForTyping(calledMember.MemberName, analysis, called: true))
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
            && BytesMembers.NamesAByteString(MemberObjectTypeName(calledMember, scope, analysis), analysis)
            && BytesMembers.ResultTypeOf(calledMember.MemberName, call.Location, analysis) is { } bytesResult)
            return bytesResult;

        if (CollectionIntrinsicBoundResult(
                call, call.Location, receiver, calledMember.MemberName, call.Arguments, called: true,
                scope, types, boundTypes, analysis, binders) is { } collectionResult)
            return collectionResult;

        if (call.Arguments.Count == 0
            && IntrinsicMemberCalls.ZeroArgument(calledMember.MemberName)
            && call.Target is { } callTarget
            && Read(callTarget, scope, types, boundTypes, analysis, binders) is { } parenless)
            return analysis.Relocate(parenless, call.Location);
        return null;
    }

    private BoundType? SynthesizeProperty(
        SyntaxView node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        if (AsMemberPath(node, scope) is not { } propertyMember)
            return null;
        var signature = IntrinsicCallSignatures.Named(MemberForTyping(propertyMember.MemberName, analysis))
            .FirstOrDefault(candidate => candidate.Arity == 0 && candidate.AllowsProperty);
        if (signature is not null)
        {
            var receiver = ReadMemberObject(propertyMember, scope, types, boundTypes, analysis, binders);
            var intrinsicResult = IntrinsicCallSignatures.ResultOf(signature,
                receiver is null
                    ? null
                    : IntrinsicCallSignatures.ResolveReceiver(signature, receiver, analysis),
                node.Location,
                analysis);
            if (intrinsicResult is not null) return intrinsicResult;
        }

        if (TemporalMembers.ReceiversCarrying(propertyMember.MemberName).Count > 0
            && TemporalResult(
                ReadMemberObject(propertyMember, scope, types, boundTypes, analysis, binders),
                propertyMember.MemberName, 0, node.Location, analysis) is { } temporalComponent)
            return temporalComponent;

        if (CollectionIntrinsicBoundResult(
                node, node.Location,
                ReadMemberObject(propertyMember, scope, types, boundTypes, analysis, binders),
                propertyMember.MemberName, Array.Empty<SyntaxView>(), called: false,
                scope, types, boundTypes, analysis, binders) is { } collectionResult)
            return collectionResult;
        return null;
    }

    /// <summary>The type that a declaration gives <paramref name="node"/>, a call or a name that no operation of its
    /// receiver types.</summary>
    private BoundType? SynthesizeDeclared(
        SyntaxView node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        if (node is CallExpressionSyntax { Target: { } aliasTarget }
            && AliasCallOf(aliasTarget, analysis, binders) is { } aliasPlan)
            return analysis.Relocate(aliasPlan.ResultType, node.Location);

        if (node is CallExpressionSyntax { Target: { } regularTarget }
            && CallReturnTypeRefOf(regularTarget, analysis) is { } result)
            return analysis.BindType(result) is { } callResult
                ? analysis.Relocate(callResult, node.Location)
                : null;

        if (node is CallExpressionSyntax { Target: { } foreignTarget }
            && analysis.DeclaredCallReturnType(foreignTarget) is { } foreignResult)
            return analysis.Relocate(foreignResult, node.Location);

        if (node is QualifiedNameExpressionSyntax { Parts.Count: > 0 } qualified
            && binders?.Contains(qualified.Parts[0]) == true
            && !scope.ContainsKey(qualified.Parts[0]))
            return null;

        if (node is QualifiedNameExpressionSyntax { Parts.Count: >= 2 } valuePath
            && scope.ContainsKey(valuePath.Parts[0])
            && BoundValuePath(valuePath, types, boundTypes, analysis) is { } pathType)
            return analysis.Relocate(pathType, node.Location);

        if (node is QualifiedNameExpressionSyntax { Parts.Count: > 0 } variantValue
            && !scope.ContainsKey(variantValue.Parts[0])
            && VariantValueBoundType(variantValue.Parts, analysis, node.Location) is { } variantType)
        {
            return variantType;
        }

        if (node is CallExpressionSyntax { Target: QualifiedNameExpressionSyntax { Parts.Count: >= 2 } construction }
            && (construction.Parts.Count >= 3
                || analysis.BindTypeNamed(construction.Parts[0], node.Location) is { } head
                   && analysis.ResolveBaseType(head) is { AliasHops: > 0 })
            && !scope.ContainsKey(construction.Parts[0])
            && binders?.Contains(construction.Parts[0]) != true
            && VariantValueBoundType(construction.Parts, analysis, node.Location) is { } constructedType)
        {
            return constructedType;
        }

        if (DeclaredName(node, scope, analysis) is { } declared
            && analysis.BindTypeNamed(declared, node.Location) is { } named
            && !OpenContainer(named))
            return named;
        return node is QualifiedNameExpressionSyntax longer
            ? SynthesizeLastSegmentAsMember(longer.Parts, longer.Location, scope, types, boundTypes, analysis, binders)
            : null;
    }

    private static BoundAliasCall? AliasCallOf(SyntaxView target, ModuleAnalysis analysis, ISet<string>? binders) =>
        target switch
        {
            NameExpressionSyntax { Name: { } name } => analysis.AliasCall([name], target.Location, binders),
            QualifiedNameExpressionSyntax { Parts.Count: >= 2 } q => analysis.AliasCall(q.Parts, target.Location, binders),
            _ => null,
        };

    private static WrittenType? CallReturnTypeRefOf(SyntaxView target, ModuleAnalysis analysis) =>
        target switch
        {
            NameExpressionSyntax { Name: { } name } => analysis.CallReturnTypeRef(name),
            QualifiedNameExpressionSyntax { Parts.Count: >= 2 } q => analysis.CallReturnTypeRef(q.Parts),
            _ => null,
        };

    private static string? CallReturnTypeNameOf(SyntaxView target, ModuleAnalysis analysis) =>
        CallReturnTypeRefOf(target, analysis) is { Arguments.Count: 0 } type ? type.Head : null;

    private BoundType? ReadMemberObject(
        MemberPath member,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders) =>
        member.ObjectView is { } obj
            ? Read(obj, scope, types, boundTypes, analysis, binders)
            : SynthesizePath(member.ObjectParts!, member.ObjectLocation, scope, types, boundTypes, analysis, binders);

    private string? MemberObjectTypeName(
        MemberPath member,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis)
    {
        if (member.ObjectView is { } obj)
            return TypeNameOf(obj, scope, analysis);
        var parts = member.ObjectParts!;
        var declared = DeclaredPathName(parts, parts.Count, member.ObjectLocation, scope, analysis);
        if (declared is not null) return declared;
        if (scope is TypedScope typed)
        {
            var bound = parts.Count == 1
                ? SynthesizeIdentifier(parts[0], member.ObjectLocation, typed.Names, typed.Types, typed.BoundTypes, analysis)
                : SynthesizePath(parts, member.ObjectLocation, typed.Names, typed.Types, typed.BoundTypes, analysis, typed.Binders);
            if (bound is not null) return NameHereAt(bound, member.ObjectLocation, analysis);
        }
        return null;
    }

    private string? MemberObjectBaseType(
        MemberPath member,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis)
    {
        if (member.ObjectView is { } obj)
            return BaseTypeOf(obj, scope, analysis);
        var parts = member.ObjectParts!;
        if (scope is TypedScope typed)
        {
            var bound = parts.Count == 1
                ? SynthesizeIdentifier(parts[0], member.ObjectLocation, typed.Names, typed.Types, typed.BoundTypes, analysis)
                : SynthesizePath(parts, member.ObjectLocation, typed.Names, typed.Types, typed.BoundTypes, analysis, typed.Binders);
            if (bound is not null && analysis.ResolveBaseType(bound)?.Base is { } boundBase)
                return NameHereAt(boundBase, member.ObjectLocation, analysis);
        }
        if (DeclaredPathName(parts, parts.Count, member.ObjectLocation, scope, analysis) is { } declared)
            return analysis.BaseTypeName(declared);
        return null;
    }

    internal static BoundType? SynthesizeIdentifier(
        string name,
        SourceLocation location,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        if (boundTypes is not null && boundTypes.TryGetValue(name, out var bound))
            return bound;
        if (types.TryGetValue(name, out var typed))
            return analysis.BindType(typed);
        return scope.TryGetValue(name, out var declared) && declared.Length > 0
            && analysis.BindTypeNamed(declared, location) is { } named
            && !OpenContainer(named)
            ? named
            : null;
    }

    internal BoundType? SynthesizePath(
        IReadOnlyList<string> parts,
        SourceLocation location,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null)
    {
        if (parts.Count == 0) return null;
        if (parts.Count == 1)
            return SynthesizeIdentifier(parts[0], location, scope, types, boundTypes, analysis);
        if (!TypingOf(analysis) && !scope.ContainsKey("self") && parts[0] == "self")
            return ReadSelfFieldCore([.. parts.Skip(1)], location, scope, types, boundTypes, analysis, binders);

        if (!scope.ContainsKey(parts[0])
            && binders?.Contains(parts[0]) != true
            && analysis.ExampleRoot(parts) is { } exampleRoot
            && analysis.BindType(exampleRoot.Type) is not null)
        {
            if (analysis.ExamplePathType(parts) is { } examplePathType)
                return analysis.Relocate(examplePathType, location);
            return SynthesizeLastSegmentAsMember(parts, location, scope, types, boundTypes, analysis, binders);
        }

        if (parts.Count > 2 || scope.ContainsKey(parts[0]))
        {
            var memberName = parts[parts.Count - 1];
            BoundType? ReadPrefix() => parts.Count == 2
                ? SynthesizeIdentifier(parts[0], location, scope, types, boundTypes, analysis)
                : SynthesizePath(Slice(parts, parts.Count - 1), location, scope, types, boundTypes, analysis, binders);

            var signature = IntrinsicCallSignatures.Named(MemberForTyping(memberName, analysis))
                .FirstOrDefault(candidate => candidate.Arity == 0 && candidate.AllowsProperty);
            if (signature is not null)
            {
                var receiver = ReadPrefix();
                var intrinsicResult = IntrinsicCallSignatures.ResultOf(signature,
                    receiver is null
                        ? null
                        : IntrinsicCallSignatures.ResolveReceiver(signature, receiver, analysis),
                    location,
                    analysis);
                if (intrinsicResult is not null) return intrinsicResult;
            }

            if (TemporalMembers.ReceiversCarrying(memberName).Count > 0
                && TemporalResult(ReadPrefix(), memberName, 0, location, analysis) is { } temporalComponent)
                return temporalComponent;

            if (IntrinsicCallSignatures.CollectionOperation(memberName) is { AllowsProperty: true } contract
                && IntrinsicCallSignatures.Accepts(contract, 0)
                && CollectionIntrinsicBoundResult(
                    null, location, ReadPrefix(), memberName, Array.Empty<SyntaxView>(), called: false,
                    scope, types, boundTypes, analysis, binders) is { } collectionResult)
                return collectionResult;
        }

        if (binders?.Contains(parts[0]) == true && !scope.ContainsKey(parts[0]))
            return null;

        if (scope.ContainsKey(parts[0])
            && BoundValuePath(parts, types, boundTypes, analysis) is { } pathType)
            return analysis.Relocate(pathType, location);

        if (!scope.ContainsKey(parts[0])
            && VariantValueBoundType(parts, analysis, location) is { } variantType)
            return variantType;

        if (DeclaredPathName(parts, parts.Count, location, scope, analysis) is { } declared
            && analysis.BindTypeNamed(declared, location) is { } named
            && !OpenContainer(named))
            return named;

        return SynthesizeLastSegmentAsMember(parts, location, scope, types, boundTypes, analysis, binders);
    }

    // Keep the receiver and callback types available for diagnostics inside a chain that needs a spelling fix.
    private static string MemberForTyping(string name, ModuleAnalysis analysis, bool called = false) =>
        (MemberSpellings.CollectionReplacement(name) ?? (called ? MemberSpellings.CurrentOf(name) : null)) is { } current
        && (!called || !analysis.NamesAFunction([name])) ? current : name;

    internal BoundType? SynthesizeMember(
        BoundType receiver,
        string memberName,
        SourceLocation location,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null) =>
        SynthesizeMemberCore(
            receiver,
            declaredObject: null,
            objectTypeName: scope is TypedScope ? NameHereAt(receiver, location, analysis) : null,
            memberName, location, scope, types, boundTypes, analysis, binders);

    internal BoundType? SynthesizeMemberCall(
        BoundType receiver,
        string memberName,
        IReadOnlyList<SyntaxView> arguments,
        SourceLocation location,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null)
    {
        var signature = IntrinsicCallSignatures.Named(MemberForTyping(memberName, analysis, called: true))
            .FirstOrDefault(candidate => candidate.Arity == arguments.Count);
        if (signature is not null)
        {
            var intrinsicResult = IntrinsicCallSignatures.ResultOf(signature,
                IntrinsicCallSignatures.ResolveReceiver(signature, receiver, analysis),
                location,
                analysis);
            if (intrinsicResult is not null) return intrinsicResult;
        }

        if (TemporalResult(receiver, memberName, arguments.Count, location, analysis) is { } temporalResult)
            return temporalResult;

        if (IntrinsicCallSignatures.KeyedResult(receiver, memberName, arguments.Count, location, analysis) is { } keyedResult)
            return keyedResult;

        var objectTypeName = scope is TypedScope ? NameHereAt(receiver, location, analysis) : null;
        if (BytesMembers.Of(memberName) is { } bytesMember
            && bytesMember.Arity == arguments.Count
            && BytesMembers.NamesAByteString(objectTypeName, analysis)
            && BytesMembers.ResultTypeOf(memberName, location, analysis) is { } bytesResult)
            return bytesResult;

        if (CollectionIntrinsicBoundResult(
                null, location, receiver, memberName, arguments, called: true,
                scope, types, boundTypes, analysis, binders) is { } collectionResult)
            return collectionResult;

        if (arguments.Count == 0
            && IntrinsicMemberCalls.ZeroArgument(memberName)
            && SynthesizeMemberCore(
                receiver, declaredObject: null, objectTypeName, memberName, location,
                scope, types, boundTypes, analysis, binders) is { } parenless)
            return analysis.Relocate(parenless, location);

        if (analysis.UfcsCallResultType(memberName, arguments.Count, receiver, location) is { } ufcsResult)
            return ufcsResult;

        var objectBaseType = scope is TypedScope && analysis.ResolveBaseType(receiver)?.Base is { } receiverBase
            ? NameHereAt(receiverBase, location, analysis)
            : null;
        string? declared = null;
        if (TemporalMembers.Of(objectBaseType, memberName) is { } temporalMember
            && temporalMember.Arity == arguments.Count)
            declared = Synthesised(temporalMember.Result, analysis);
        else if (BytesMembers.Of(memberName) is { } scalarBytes
            && scalarBytes.Arity == arguments.Count
            && BytesMembers.ScalarResultOf(memberName) is { } scalarBytesResult
            && BytesMembers.NamesAByteString(objectTypeName, analysis))
            declared = Synthesised(scalarBytesResult, analysis);
        else if (arguments.Count == 0 && IntrinsicMemberCalls.ZeroArgument(memberName))
            declared = DeclaredMemberName(declaredObject: null, objectTypeName, memberName, analysis);
        else if (objectBaseType is not null
            && analysis.BindTypeNamed(objectBaseType, location) is { } keyedReceiver
            && IntrinsicCallSignatures.KeyedResult(keyedReceiver, memberName, arguments.Count, location, analysis)
                is { Identity: BoundTypeIdentity.BuiltIn { Name: var keyedName }, TypeArguments.Count: 0 })
            declared = Synthesised(keyedName, analysis);

        return declared is not null
            && analysis.BindTypeNamed(declared, location) is { } named
            && !OpenContainer(named)
            ? named
            : null;
    }

    private BoundType? SynthesizeLastSegmentAsMember(
        IReadOnlyList<string> parts,
        SourceLocation location,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        if (parts.Count < 2 || !parts.Skip(1).Any(part =>
                IntrinsicMemberCalls.IsReserved(part) || MemberSpellings.CollectionReplacement(part) is not null))
            return null;
        var objectType = parts.Count == 2
            ? SynthesizeIdentifier(parts[0], location, scope, types, boundTypes, analysis)
            : SynthesizePath(Slice(parts, parts.Count - 1), location, scope, types, boundTypes, analysis, binders);
        var declaredObject = DeclaredPathName(parts, parts.Count - 1, location, scope, analysis);
        var objectTypeName = declaredObject
            ?? (scope is TypedScope && objectType is not null ? NameHereAt(objectType, location, analysis) : null);
        return SynthesizeMemberCore(
            objectType, declaredObject, objectTypeName, parts[parts.Count - 1], location,
            scope, types, boundTypes, analysis, binders);
    }

    private BoundType? SynthesizeMemberCore(
        BoundType? objectType,
        string? declaredObject,
        string? objectTypeName,
        string memberName,
        SourceLocation location,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        if (memberName == "Length"
            && objectType is not null
            && analysis.ResolveBaseType(objectType)?.Base.Identity is
                BoundTypeIdentity.BuiltIn { Name: "String" or "Bytes" or "List" or "Map" or "Set" })
            return analysis.BuiltInType("Integer", location);
        if (objectType is not null)
        {
            var ownedField = analysis.MemberTypeOf(objectType, memberName)
                ?? (memberName == "Value" ? ValueOf(objectType, analysis) : null);
            if (ownedField is not null)
                return analysis.Relocate(ownedField, location);
        }
        else if (declaredObject is not null)
        {
            var fieldType = ResolveMemberTypeRef(declaredObject, memberName, analysis);
            if (fieldType is not null)
                return analysis.BindType(fieldType);
        }

        var signature = IntrinsicCallSignatures.Named(MemberForTyping(memberName, analysis))
            .FirstOrDefault(candidate => candidate.Arity == 0 && candidate.AllowsProperty);
        if (signature is not null)
        {
            var intrinsicResult = IntrinsicCallSignatures.ResultOf(signature,
                objectType is null
                    ? null
                    : IntrinsicCallSignatures.ResolveReceiver(signature, objectType, analysis),
                location,
                analysis);
            if (intrinsicResult is not null) return intrinsicResult;
        }

        if (TemporalMembers.ReceiversCarrying(memberName).Count > 0
            && TemporalResult(objectType, memberName, 0, location, analysis) is { } temporalComponent)
            return temporalComponent;

        if (CollectionIntrinsicBoundResult(
                null, location, objectType, memberName, Array.Empty<SyntaxView>(), called: false,
                scope, types, boundTypes, analysis, binders) is { } collectionResult)
            return collectionResult;

        return DeclaredMemberName(declaredObject, objectTypeName, memberName, analysis) is { } declared
            && analysis.BindTypeNamed(declared, location) is { } named
            && !OpenContainer(named)
            ? named
            : null;
    }

    private static string? DeclaredMemberName(
        string? declaredObject, string? objectTypeName, string memberName, ModuleAnalysis analysis)
    {
        if (memberName == "Text"
            && (declaredObject is null || ResolveMember(declaredObject, "Text", analysis) is null))
            return Synthesised("String", analysis);
        if (BytesMembers.Of(memberName) is { Arity: 0 }
            && BytesMembers.ScalarResultOf(memberName) is { } zeroResult
            && BytesMembers.NamesAByteString(objectTypeName, analysis))
            return Synthesised(zeroResult, analysis);
        return declaredObject is null ? null : ResolveMember(declaredObject, memberName, analysis);
    }

    /// <summary>The field path <paramref name="node"/> reads through <c>self</c> where <paramref name="scope"/> binds
    /// no <c>self</c>: there the host's fields are in scope by name, and the read is a read of the field by its name
    /// (<see cref="SelfFieldReads"/>). Null otherwise.</summary>
    internal static IReadOnlyList<string>? SelfFieldPath(SyntaxView? node, IReadOnlyDictionary<string, string> scope) =>
        scope.ContainsKey("self") ? null : SelfFieldReads.PathOf(node);

    internal static IReadOnlyList<string>? SelfFieldPath(SyntaxNode? node, IReadOnlyDictionary<string, string> scope) =>
        SelfFieldPath(SyntaxView.Of(node), scope);

    /// <summary>The type of <paramref name="node"/>, the read of the field path <paramref name="path"/> by its name:
    /// the value a presence test narrows the read to, where one does, and otherwise the type the scope gives the
    /// field, and the members it reads off it.</summary>
    private BoundType? ReadSelfField(
        IReadOnlyList<string> path,
        SyntaxView node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        if (!TypingOf(analysis) && analysis.Facts.Unwraps(node)
            && analysis.Facts.TryGetType(node, out var narrowed) && narrowed is not null)
            return narrowed;
        return ReadSelfFieldCore(path, node.Location, scope, types, boundTypes, analysis, binders);
    }

    private static BoundType? ReadSelfFieldCore(
        IReadOnlyList<string> path,
        SourceLocation location,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        var field = path[0];
        if (path.Count == 1)
        {
            if (boundTypes is not null && boundTypes.TryGetValue(field, out var bound)) return bound;
            if (types.TryGetValue(field, out var typed)) return analysis.BindType(typed);
            return scope.TryGetValue(field, out var declared) && declared.Length > 0
                && analysis.BindTypeNamed(declared, location) is { } named && !OpenContainer(named)
                ? named
                : null;
        }
        if (!scope.ContainsKey(field))
            return binders?.Contains(field) == true ? null : VariantValueBoundType(path, analysis, location);
        if (BoundValuePath(path, types, boundTypes, analysis) is { } pathType)
            return analysis.Relocate(pathType, location);
        return DeclaredSelfField(path, scope, analysis) is { } member
            && analysis.BindTypeNamed(member, location) is { } memberType && !OpenContainer(memberType)
            ? memberType
            : null;
    }

    /// <summary>The declared type name of the read of the field path <paramref name="path"/> by its name.</summary>
    private static string? DeclaredSelfField(
        IReadOnlyList<string> path, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (!scope.TryGetValue(path[0], out var current) || current.Length == 0) return null;
        for (var i = 1; i < path.Count && current is not null; i++)
            current = ResolveMember(current, path[i], analysis);
        return current;
    }

    private static BoundType? BoundValuePath(
        QualifiedNameExpressionSyntax path,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis) =>
        BoundValuePath(path.Parts, types, boundTypes, analysis);

    private static BoundType? BoundValuePath(
        IReadOnlyList<string> parts,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        var head = parts[0];
        var current = boundTypes is not null && boundTypes.TryGetValue(head, out var owned)
            ? owned
            : types.TryGetValue(head, out var declared) ? analysis.BindType(declared) : null;
        if (current is null) return null;
        for (var index = 1; index < parts.Count; index++)
        {
            current = analysis.MemberTypeOf(current, parts[index])
                ?? (parts[index] == "Value" ? ValueOf(current, analysis) : null);
            if (current is null) return null;
        }
        return current;
    }

    private static BoundType? ValueOf(BoundType receiver, ModuleAnalysis analysis) =>
        AliasValue(receiver, "Value", analysis)
        ?? (analysis.ResolveBaseType(receiver) is
                { Base: { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var held] } }
            ? held
            : null);

    private static BoundType? TemporalResult(
        BoundType? receiver, string member, int arity, SourceLocation location, ModuleAnalysis analysis) =>
        receiver is not null
        && TemporalMembers.Of(BuiltInBaseName(receiver, analysis), member) is { Rejects: null } temporal
        && temporal.Arity == arity
        && analysis.MemberDeclaredTypeName(receiver.Name.Head, member) is null
        && !analysis.RebindsBuiltInName(temporal.Result)
            ? analysis.BuiltInType(temporal.Result, location)
            : null;

    public static bool OwnsBoundResult(
        SyntaxView? node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis? analysis = null)
    {
        var unwrapped = UnwrapParens(node);
        if (unwrapped is null) return false;
        if (unwrapped is TernaryExpressionSyntax or MatchExpressionSyntax or TableExpressionSyntax or WithExpressionSyntax
            or BinaryExpressionSyntax or UnaryExpressionSyntax or ListExpressionSyntax) return true;
        if (analysis is not null
            && unwrapped is CallExpressionSyntax { Target: { } aliasTarget }
            && AliasCallOf(aliasTarget, analysis, new HashSet<string>(scope.Keys, StringComparer.Ordinal)) is { } plan
            && ModuleAnalysis.SameType(plan.ResultType, plan.AliasType))
        {
            return true;
        }
        var target = unwrapped is CallExpressionSyntax call ? call.Target : unwrapped;
        var member = AsMemberPath(target, scope);
        return member is { } found
               && (IntrinsicCallSignatures.Named(found.MemberName).Count > 0
                   || IntrinsicCallSignatures.CollectionOperation(found.MemberName) is not null
                   || unwrapped is CallExpressionSyntax && IntrinsicCallSignatures.HasKeyedResult(found.MemberName));
    }

    public static bool OwnsBoundResult(
        SyntaxNode? node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis? analysis = null) =>
        OwnsBoundResult(SyntaxView.Of(node), scope, analysis);

    internal static bool IsAggregateBuiltIn(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn builtIn
        && (SymbolTable.BuiltInGenericArities.ContainsKey(builtIn.Name) || builtIn.Name == MapEntry.TypeName);

    internal static string? AggregateName(BoundType type, ModuleAnalysis analysis) =>
        IsAggregateBuiltIn(type, analysis) && analysis.ResolveBaseType(type) is { Base: var baseType }
            ? MapEntry.SpellAggregate(baseType)
            : null;

    internal static bool IsAggregateName(string? name)
    {
        if (name is null) return false;
        var open = name.IndexOf('<');
        var head = open < 0 ? name : name.Substring(0, open);
        return SymbolTable.BuiltInGenericArities.ContainsKey(head)
            || open > 0 && head == MapEntry.AggregateHead;
    }

    internal string? BaseOrAggregateName(
        SyntaxView operand, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        BaseTypeOf(operand, scope, analysis)
        ?? (BoundTypeOf(operand, scope, analysis) is { } bound ? AggregateName(bound, analysis) : null);

    internal string? BaseOrAggregateName(
        SyntaxNode operand, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        SyntaxView.Of(operand) is { } view ? BaseOrAggregateName(view, scope, analysis) : null;

    internal string? ArithmeticOperand(SyntaxView operand, BoundSite site, ModuleAnalysis analysis) =>
        AggregateOperand(operand, site, analysis) ?? BaseTypeOf(operand, site.Scope, analysis);

    internal (string? Left, string? Right) ArithmeticOperands(
        BinaryExpressionSyntax node, BoundSite site, ModuleAnalysis analysis)
    {
        var (left, right) = OperandBaseTypes(node, site.Scope, analysis);
        return (node.Left is not null ? AggregateOperand(node.Left, site, analysis) ?? left : left,
            node.Right is not null ? AggregateOperand(node.Right, site, analysis) ?? right : right);
    }

    internal string? BoundBuiltInBase(SyntaxView node, BoundSite site, ModuleAnalysis analysis) =>
        BoundBuiltInBase(node, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);

    internal string? BoundBuiltInBase(SyntaxNode node, BoundSite site, ModuleAnalysis analysis) =>
        SyntaxView.Of(node) is { } view ? BoundBuiltInBase(view, site, analysis) : null;

    internal string? BoundBuiltInBase(
        SyntaxView node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders) =>
        Read(node, scope, types, boundTypes, analysis, binders) is { } bound
        && analysis.ResolveBaseType(bound)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var name } }
            ? name
            : null;

    private string? AggregateOperand(SyntaxView operand, BoundSite site, ModuleAnalysis analysis) =>
        Read(operand, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders) is { } bound
            ? AggregateName(bound, analysis)
            : null;

    internal static string ScopeName(BoundType type) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: var name }
        && !SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true)
            ? string.Empty
            : type.Name.Head;

    internal static string ScopeName(WrittenType type, ModuleAnalysis analysis) =>
        analysis.BindType(type) is { } bound ? ScopeName(bound) : type.Head;

    internal static string ScopeName(TypeReferenceSyntax type, ModuleAnalysis analysis) =>
        analysis.BindType(type) is { } bound ? ScopeName(bound) : type.Name ?? "";

    internal static string ScopeName(ScopeType type, ModuleAnalysis analysis) =>
        type.Bind(analysis) is { } bound ? ScopeName(bound) : type.Head;

    internal static bool OpenContainer(BoundType type) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Option" or "Map" or "Set" or "Result" }, TypeArguments.Count: 0 };

    internal static string? BuiltInBaseName(BoundType? type, ModuleAnalysis analysis) =>
        type is not null
        && analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn builtIn
            ? builtIn.Name
            : null;

    internal ListComposition ComposeList(
        ListExpressionSyntax list,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null,
        IReadOnlyDictionary<SyntaxView, BoundType?>? joinTypes = null)
    {
        if (list.Elements.Count == 0)
            return new ListComposition(
                ListCompositionKind.Unknown, null, Array.Empty<BoundType>());

        var elements = new List<BoundType>(list.Elements.Count);
        foreach (var item in list.Elements)
        {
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

        if (ConversionLattice.MixedNumericListElement(elements) is { } result)
        {
            return new ListComposition(
                ListCompositionKind.BuiltInNumeric,
                analysis.BuiltInType(result, list.Location),
                elements);
        }

        return new ListComposition(ListCompositionKind.Conflict, null, elements);
    }

    private BoundType? CollectionIntrinsicBoundResult(
        SyntaxView? callNode,
        SourceLocation location,
        BoundType? receiver,
        string memberName,
        IReadOnlyList<SyntaxView> arguments,
        bool called,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        var contract = IntrinsicCallSignatures.CollectionOperation(MemberForTyping(memberName, analysis, called));
        if (contract is null
            || !IntrinsicCallSignatures.Accepts(contract, arguments.Count)
            || !called && !contract.AllowsProperty)
            return null;
        var resolved = receiver is null
            ? null
            : IntrinsicCallSignatures.ResolveCollectionReceiver(contract, receiver, analysis);
        if (resolved is null) return null;
        return contract.ResultKind switch
        {
            CollectionResultKind.Receiver =>
                analysis.Relocate(resolved.Base, location),
            CollectionResultKind.Walk =>
                IntrinsicCallSignatures.WalkResult(resolved, location, analysis),
            CollectionResultKind.Groups
                when resolved.Element is { } item && arguments is [LambdaExpressionSyntax selector]
                     && LambdaBoundResult(selector, [item], scope, types, boundTypes, analysis, binders) is { } groupKey =>
                analysis.BuiltInType("Map", [groupKey, resolved.Base], location),
            CollectionResultKind.Zipped
                when resolved.Element is { } left && arguments is [var other, LambdaExpressionSyntax zip]
                     && Read(other, scope, types, boundTypes, analysis, binders) is { } second
                     && ListElementOf(second, analysis) is { } right
                     && LambdaBoundResult(zip, [left, right], scope, types, boundTypes, analysis, binders) is { } zipped =>
                analysis.BuiltInType("Option", [analysis.BuiltInType("List", [zipped], location)], location),
            CollectionResultKind.LambdaList
                when resolved.Element is { } element
                     && contract.ResultArgumentIndex >= 0
                     && contract.ResultArgumentIndex < arguments.Count
                     && arguments[contract.ResultArgumentIndex] is LambdaExpressionSyntax lambda
                     && LambdaBoundResult(lambda, [element], scope, types, boundTypes, analysis, binders) is { } result =>
                analysis.BuiltInType("List", [result], location),
            CollectionResultKind.StringList =>
                analysis.BuiltInType("List",
                    [analysis.BuiltInType("String", location)], location),
            CollectionResultKind.MapKeys when resolved.MapKey is { } key =>
                analysis.BuiltInType("List", [key], location),
            CollectionResultKind.MapValues when resolved.MapValue is { } value =>
                analysis.BuiltInType("List", [value], location),
            CollectionResultKind.FoldSeed
                when contract.ResultArgumentIndex >= 0
                     && contract.ResultArgumentIndex < arguments.Count =>
                (callNode is not null ? analysis.FoldSlotOf(callNode) : null)
                ?? FoldAccumulator(
                    arguments, contract, resolved.Element, target: null,
                    scope, types, boundTypes, analysis, binders),
            CollectionResultKind.ReduceElement when resolved.Element is { } element =>
                analysis.Relocate(element, location),
            CollectionResultKind.Boolean =>
                analysis.BuiltInType("Boolean", location),
            CollectionResultKind.Integer =>
                analysis.BuiltInType("Integer", location),
            // A nonnumeric selector stays untyped so the call rule can report TRULIC2120.
            CollectionResultKind.NumericSelector
                when resolved.Element is { } element
                     && contract.ResultArgumentIndex >= 0
                     && contract.ResultArgumentIndex < arguments.Count
                     && arguments[contract.ResultArgumentIndex] is LambdaExpressionSyntax selector
                     && LambdaBoundResult(selector, [element], scope, types, boundTypes, analysis, binders) is { } selected
                     && SumWidth(selected, analysis) is { } width =>
                analysis.BuiltInType(width, location),
            CollectionResultKind.ElementOption when resolved.Element is { } element =>
                analysis.BuiltInType("Option", [element], location),
            _ => null,
        };
    }

    /// <summary>The numeric join of the values a fold step's branches give, each a built-in numeric scalar; the
    /// accumulator widens to it (§3.3). An alias keeps its own type, and other joins stay with the branches' slot.</summary>
    private BoundType? NumericStepJoin(SyntaxView body, FoldCallbackBody step, ModuleAnalysis analysis)
    {
        string? joined = null;
        foreach (var read in BranchLeafReads(body, step.Scope, step.Types, step.BoundTypes, step.Binders, analysis))
        {
            if (read is not { Identity: BoundTypeIdentity.BuiltIn { Name: var name }, TypeArguments.Count: 0 }
                || !ConversionLattice.IsNumeric(name))
                return null;
            joined = joined is null ? name : ConversionLattice.NumericJoin(joined, name);
            if (joined is null) return null;
        }
        return joined is null ? null : analysis.BuiltInType(joined, body.Location);
    }

    /// <summary>The type of each value <paramref name="node"/> can give, each read where it stands: an arm's binders
    /// and a block's <c>let</c>s are in scope.</summary>
    private IEnumerable<BoundType?> BranchLeafReads(
        SyntaxView node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ISet<string>? binders,
        ModuleAnalysis analysis)
    {
        if (UnwrapParens(node) is not { } unwrapped) return [null];
        var value = unwrapped is ExpressionStatementSyntax { Expression: { } inner } ? inner : unwrapped;
        if (!ResultFlow.Branches(value)) return [Read(value, scope, types, boundTypes, analysis, binders)];
        var sites = BranchResults(value, scope, types, boundTypes, analysis);
        return sites.Count == 0
            ? [null]
            : sites.SelectMany(site => BranchLeafReads(site.Node, site.Scope, site.Types, site.BoundTypes, site.Binders, analysis));
    }

    internal static string? SumWidth(BoundType selected, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(selected)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: var name }
        && ConversionLattice.IsNumeric(name)
            ? SumResult("+", name, name)
            : null;

    private BoundType? LambdaBoundResult(
        LambdaExpressionSyntax lambda,
        IReadOnlyList<BoundType> parameterTypes,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        if (lambda.Body is not { } body || lambda.Parameters.Count != parameterTypes.Count)
            return null;
        var inner = LambdaScope(lambda, parameterTypes, scope, types, boundTypes, binders);
        return Read(body, inner.Scope, inner.Types, inner.BoundTypes, analysis, inner.Binders);
    }

    /// <summary>The scope inside <paramref name="lambda"/>: each parameter bound at its type.</summary>
    private static FoldCallbackBody LambdaScope(
        LambdaExpressionSyntax lambda,
        IReadOnlyList<BoundType> parameterTypes,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ISet<string>? binders)
    {
        var parameters = lambda.Parameters;
        var innerScope = scope.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var innerTypes = types.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var innerBound = boundTypes?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
            ?? new Dictionary<string, BoundType>(StringComparer.Ordinal);
        for (var i = 0; i < parameters.Count; i++)
        {
            innerScope[parameters[i]] = ScopeName(parameterTypes[i]);
            innerTypes.Remove(parameters[i]);
            innerBound[parameters[i]] = parameterTypes[i];
        }
        HashSet<string>? innerBinders = null;
        if (binders is not null)
        {
            innerBinders = new HashSet<string>(binders, StringComparer.Ordinal);
            innerBinders.UnionWith(parameters);
        }
        return new FoldCallbackBody(lambda.Body!, innerScope, innerTypes, innerBound, innerBinders);
    }

    internal BoundType? FoldAccumulator(
        IReadOnlyList<SyntaxView> arguments,
        CollectionOperationContract contract,
        BoundType? element,
        BoundType? target,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        if (contract.SeedArgumentIndex < 0 || contract.SeedArgumentIndex >= arguments.Count)
            return null;
        var seed = arguments[contract.SeedArgumentIndex];
        if (!LiteralShapes.IsIntegerLiteralSeed(seed))
            return Read(seed, scope, types, boundTypes, analysis, binders);
        if (target is not null)
            return target;
        var integer = analysis.BuiltInType("Integer", seed.Location);
        return FoldCallbackResult(arguments, contract, integer, element, scope, types, boundTypes, analysis, binders)
            is { Identity: BoundTypeIdentity.BuiltIn { Name: "Decimal" or "Rational" } } wider
            ? wider
            : integer;
    }

    internal BoundType? FoldCallbackResult(
        IReadOnlyList<SyntaxView> arguments,
        CollectionOperationContract contract,
        BoundType accumulator,
        BoundType? element,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        if (element is null
            || contract.CallbackArgumentIndex < 0 || contract.CallbackArgumentIndex >= arguments.Count
            || arguments[contract.CallbackArgumentIndex] is not LambdaExpressionSyntax { Parameters.Count: 2 } step)
            return null;
        return LambdaBoundResult(step, [accumulator, element], scope, types, boundTypes, analysis, binders)
            ?? (step.Body is { } body
                ? NumericStepJoin(body, LambdaScope(step, [accumulator, element], scope, types, boundTypes, binders), analysis)
                : null);
    }

    internal (BoundType Accumulator, FoldCallbackBody Step)? FoldStep(
        CallExpressionSyntax call,
        BoundType? target,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        if (AsMemberPath(call.Target, scope) is not { } member
            || IntrinsicCallSignatures.CollectionOperation(member.MemberName) is not
                { ResultKind: CollectionResultKind.FoldSeed } contract
            || !IntrinsicCallSignatures.Accepts(contract, call.Arguments.Count)
            || contract.SeedArgumentIndex < 0 || contract.SeedArgumentIndex >= call.Arguments.Count
            || LiteralShapes.IsIntegerLiteralSeed(call.Arguments[contract.SeedArgumentIndex])
            || contract.CallbackArgumentIndex < 0 || contract.CallbackArgumentIndex >= call.Arguments.Count
            || call.Arguments[contract.CallbackArgumentIndex] is not LambdaExpressionSyntax { Parameters.Count: 2, Body: not null } step
            || (target ?? analysis.FoldSlotOf(call) ?? Read(
                    call.Arguments[contract.SeedArgumentIndex], scope, types, boundTypes, analysis, binders))
                is not { } accumulator
            || ReadMemberObject(member, scope, types, boundTypes, analysis, binders) is not { } receiver
            || IntrinsicCallSignatures.ResolveCollectionReceiver(contract, receiver, analysis)?.Element is not { } element)
        {
            return null;
        }
        return (accumulator, LambdaScope(step, [accumulator, element], scope, types, boundTypes, binders));
    }

    internal sealed record FoldCallbackBody(
        SyntaxView Body,
        IReadOnlyDictionary<string, string> Scope,
        IReadOnlyDictionary<string, WrittenType> Types,
        IReadOnlyDictionary<string, BoundType> BoundTypes,
        ISet<string>? Binders);

    public IReadOnlyList<BoundType?> CollectionLambdaParameterBoundTypes(
        CallExpressionSyntax call,
        int argumentIndex,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        if (call.Target is null) return Array.Empty<BoundType?>();
        var member = ResolveMemberPath(call.Target, scope, types, boundTypes, analysis);
        if (member is null || member.Object is null || member.MemberName is null) return Array.Empty<BoundType?>();
        var contract = IntrinsicCallSignatures.CollectionOperation(MemberForTyping(member.MemberName, analysis, called: true));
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
            CollectionCallbackKind.Fold
                when contract.SeedArgumentIndex >= 0
                     && contract.SeedArgumentIndex < call.Arguments.Count =>
                [analysis.FoldSlotOf(call)
                 ?? FoldAccumulator(
                     call.Arguments, contract, element, target: null,
                     scope, types, boundTypes, analysis, binders: null), element],
            CollectionCallbackKind.Zip when Read(call.Arguments[0], scope, types, boundTypes, analysis) is { } other =>
                [element, ListElementOf(other, analysis)],
            CollectionCallbackKind.Reduce => [element, element],
            _ => Array.Empty<BoundType?>(),
        };
    }

    public MemberAccessExpressionSyntax? ResolveMemberPath(
        SyntaxView node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        var unwrapped = UnwrapParens(node);
        if (unwrapped is MemberAccessExpressionSyntax member) return member;
        if (unwrapped is not QualifiedNameExpressionSyntax { Parts.Count: >= 2 } path) return null;
        var prefixParts = Slice(path.Parts, path.Parts.Count - 1);
        var receiverType = prefixParts.Length == 1
            ? SynthesizeIdentifier(prefixParts[0], path.Location, scope, types, boundTypes, analysis)
            : SynthesizePath(prefixParts, path.Location, scope, types, boundTypes, analysis);
        if (receiverType is null) return null;
        return SyntheticMemberAccess(prefixParts, path.Parts[path.Parts.Count - 1]);
    }

    public MemberAccessExpressionSyntax? ResolveMemberPath(
        SyntaxNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis) =>
        SyntaxView.Of(node) is { } view
            ? ResolveMemberPath(view, scope, types, boundTypes, analysis)
            : null;

    private static GreenToken MakeIdentToken(string name) =>
        new(name.Length > 0 && char.IsUpper(name[0]) ? TokenKind.TypeIdentifier : TokenKind.Identifier, name, name, null, null);

    private static MemberAccessExpressionSyntax SyntheticMemberAccess(string[] objectParts, string member)
    {
        GreenNode obj;
        if (objectParts.Length == 1)
        {
            obj = new GreenNode(SyntaxKind.NameExpression, [MakeIdentToken(objectParts[0])]);
        }
        else
        {
            var elements = new GreenElement[objectParts.Length * 2 - 1];
            for (var i = 0; i < objectParts.Length; i++)
            {
                if (i > 0)
                    elements[i * 2 - 1] = new GreenToken(TokenKind.Dot, ".", ".", null, null);
                elements[i * 2] = MakeIdentToken(objectParts[i]);
            }
            obj = new GreenNode(SyntaxKind.QualifiedNameExpression, elements);
        }
        var dot = new GreenToken(TokenKind.Dot, ".", ".", null, null);
        var green = new GreenNode(SyntaxKind.MemberAccessExpression, [obj, dot, MakeIdentToken(member)]);
        var sb = new StringBuilder(green.FullWidth);
        green.WriteTo(sb, leading: true, trailing: true);
        var tree = new SyntaxTree(sb.ToString(), green, []);
        return (MemberAccessExpressionSyntax)SyntaxView.Of(tree.Root)!;
    }

    private bool ReadsDeclaredText(
        IReadOnlyList<string> parts, int count, SourceLocation location, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (count == 2 && !scope.ContainsKey(parts[0]))
        {
            IReadOnlyList<string> pair = count == parts.Count ? parts : [parts[0], parts[1]];
            return VariantValueUnion(pair, analysis) is not null || analysis.ExampleRoot(pair) is not null;
        }
        return DeclaredPathName(parts, count - 1, location, scope, analysis) is { } owner
            && ResolveMember(owner, "Text", analysis) is not null;
    }

    private string? DeclaredPathName(
        IReadOnlyList<string> parts,
        int count,
        SourceLocation location,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis)
    {
        if (count == 0) return null;
        if (count == 1)
            return scope.TryGetValue(parts[0], out var bare) && bare.Length > 0 ? bare : null;
        if (!TypingOf(analysis) && !scope.ContainsKey("self") && parts[0] == "self")
            return DeclaredSelfField([.. parts.Skip(1).Take(count - 1)], scope, analysis);
        if ((count > 2 || scope.ContainsKey(parts[0]))
            && BytesMembers.Of(parts[count - 1]) is { Arity: 0 }
            && BytesMembers.ScalarResultOf(parts[count - 1]) is { } zeroResult)
        {
            var prefixName = DeclaredPathName(parts, count - 1, location, scope, analysis);
            if (prefixName is null && scope is TypedScope typed)
            {
                var bound = count == 2
                    ? SynthesizeIdentifier(parts[0], location, typed.Names, typed.Types, typed.BoundTypes, analysis)
                    : SynthesizePath(Slice(parts, count - 1), location, typed.Names, typed.Types, typed.BoundTypes, analysis, typed.Binders);
                if (bound is not null) prefixName = NameHereAt(bound, location, analysis);
            }
            if (BytesMembers.NamesAByteString(prefixName, analysis))
                return Synthesised(zeroResult, analysis);
        }
        if (parts[count - 1] == "Text" && !ReadsDeclaredText(parts, count, location, scope, analysis))
            return Synthesised("String", analysis);
        if (!scope.TryGetValue(parts[0], out var cur))
        {
            IReadOnlyList<string> slice = count == parts.Count ? parts : Slice(parts, count);
            if (analysis.ExampleRoot(slice) is { } exampleRoot)
            {
                if (exampleRoot.Type.Name.Arguments.Count > 0)
                    return analysis.ExamplePathType(slice) is { } spelled
                        ? NameHereAt(spelled, location, analysis)
                        : null;
                var current = exampleRoot.Type.Name.Head;
                for (var i = exampleRoot.Length; i < count; i++)
                {
                    var next = ResolveMember(current, parts[i], analysis);
                    if (next is null) return null;
                    current = next;
                }
                return current;
            }
            return BuiltInConstructed(slice, analysis)
                ?? VariantValueUnion(slice, analysis)
                ?? IntrinsicValueConstructed(slice, analysis);
        }
        for (var i = 1; i < count; i++)
        {
            var next = ResolveMember(cur, parts[i], analysis);
            if (next is null) return null;
            cur = next;
        }
        return cur;
    }

    private string? DeclaredName(
        SyntaxView node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (UnwrapParens(node) is not { } unwrapped)
            return null;
        if (FoundSoFar(unwrapped, analysis) is not { } found)
            return DeclaredNameAnew(unwrapped, scope, analysis);
        var place = new Place(unwrapped.Node, analysis, scope, null, null, null);
        if (found.Names.TryGetValue(place, out var name))
            return name;
        found.Enter();
        try
        {
            return found.Names[place] = DeclaredNameAnew(unwrapped, scope, analysis);
        }
        finally
        {
            found.Leave();
        }
    }

    private string? DeclaredNameAnew(
        SyntaxView node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (!TypingOf(analysis) && SelfFieldPath(node, scope) is { } selfField)
            return DeclaredSelfField(selfField, scope, analysis);
        switch (node)
        {
            case NameExpressionSyntax { Name: { } name }:
                return scope.TryGetValue(name, out var t) && t.Length > 0 ? t : null;
            case NamePatternSyntax { Name: { } patName }:
                return scope.TryGetValue(patName, out var pt) && pt.Length > 0 ? pt : null;
            case MemberAccessExpressionSyntax { Object: { } renderedObj, MemberName: "Text" }
                when DeclaredName(renderedObj, scope, analysis) is not { } renderedType
                     || ResolveMember(renderedType, "Text", analysis) is null:
                return Synthesised("String", analysis);
            case MemberAccessExpressionSyntax or QualifiedNameExpressionSyntax
                when AsMemberPath(node, scope) is { } bytesMember
                     && BytesMembers.Of(bytesMember.MemberName) is { Arity: 0 }
                     && BytesMembers.ScalarResultOf(bytesMember.MemberName) is { } zeroResult
                     && BytesMembers.NamesAByteString(MemberObjectTypeName(bytesMember, scope, analysis), analysis):
                return Synthesised(zeroResult, analysis);
            case MemberAccessExpressionSyntax { Object: { } mObj, MemberName: { } mName }:
            {
                var objType = DeclaredName(mObj, scope, analysis);
                return objType is null ? null : ResolveMember(objType, mName, analysis);
            }
            case QualifiedNameExpressionSyntax q when q.Parts.Count >= 1:
                return DeclaredPathName(q.Parts, q.Parts.Count, q.Location, scope, analysis);
            case CallExpressionSyntax { Target: QualifiedNameExpressionSyntax ctor } ctorCall
                when ctor.Parts.Count > 0
                     && !scope.ContainsKey(ctor.Parts[0])
                     && IntrinsicConstructed(ctor.Parts, ctorCall.Arguments.Count, analysis)
                         is { } constructed:
                return constructed;
            case CallExpressionSyntax { Target: QualifiedNameExpressionSyntax ct }
                when ct.Parts.Count > 0 && !scope.ContainsKey(ct.Parts[0]) && !IsMemberCallOnAPath(ct, scope, analysis):
            {
                var union = VariantValueUnion(ct.Parts, analysis);
                var callee = CallReturnTypeNameOf(ct, analysis);
                return union is null ? callee : callee is null ? union : null;
            }
            case BinaryExpressionSyntax { Operator: "+" or "-" or "*" } b:
            {
                var (leftBase, rightBase) = OperandBaseTypes(b, scope, analysis);
                return Synthesised(SumResult(b.Operator!, leftBase, rightBase), analysis);
            }
            case BinaryPatternSyntax { Operator: "+" or "-" or "*" } bp:
            {
                var leftBase = bp.Left is null ? null : BaseTypeOf(bp.Left, scope, analysis);
                var rightBase = bp.Right is null ? null : BaseTypeOf(bp.Right, scope, analysis);
                return Synthesised(SumResult(bp.Operator!, leftBase, rightBase), analysis);
            }
            case RoundedExpressionSyntax
                or BinaryExpressionSyntax { Operator: "/" }
                or BinaryPatternSyntax { Operator: "/" }:
                return Synthesised(ArithmeticResult(node, leaf => BaseTypeOf(leaf, scope, analysis)), analysis);
            case UnaryPatternSyntax { FoldedSignedLiteral: { } folded }:
                return Synthesised(LiteralShapes.DefaultLiteralTypeName(folded.Kind), analysis);
            case UnaryExpressionSyntax { Operator: "-", Operand: { } negOp }:
            {
                var operandBase = BaseTypeOf(negOp, scope, analysis);
                return TemporalArithmetic.IsTemporalBase(operandBase) || IsGovernedNonNumeric(operandBase)
                    ? null
                    : Synthesised(NegatedBase(operandBase), analysis);
            }
            case UnaryPatternSyntax { Operator: "-", Operand: { } negPatOp }:
            {
                var operandBase = BaseTypeOf(negPatOp, scope, analysis);
                return TemporalArithmetic.IsTemporalBase(operandBase) || IsGovernedNonNumeric(operandBase)
                    ? null
                    : Synthesised(NegatedBase(operandBase), analysis);
            }
            case BinaryExpressionSyntax { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" or "&&" or "||" }:
            case BinaryPatternSyntax { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" or "&&" or "||" }:
            case UnaryExpressionSyntax { Operator: "!" }:
            case UnaryPatternSyntax { Operator: "!" or "not" }:
                return Synthesised("Boolean", analysis);
            case CallExpressionSyntax spelling when ClassifyScalarLiteralConstructor(spelling, analysis) is { } hit:
                return Synthesised(hit, analysis);
            case CallExpressionSyntax call
                when AsMemberPath(call.Target, scope) is { } projection
                     && TemporalMembers.Of(
                         MemberObjectBaseType(projection, scope, analysis),
                         projection.MemberName) is { } member
                     && member.Arity == call.Arguments.Count:
                return Synthesised(member.Result, analysis);
            case CallExpressionSyntax bytesMemberCall
                when AsMemberPath(bytesMemberCall.Target, scope) is { } bytesCall
                     && BytesMembers.Of(bytesCall.MemberName) is { } bytesMember
                     && bytesMember.Arity == bytesMemberCall.Arguments.Count
                     && BytesMembers.ScalarResultOf(bytesCall.MemberName) is { } bytesResult
                     && BytesMembers.NamesAByteString(MemberObjectTypeName(bytesCall, scope, analysis), analysis):
                return Synthesised(bytesResult, analysis);
            case CallExpressionSyntax keyedCall
                when AsMemberPath(keyedCall.Target, scope) is { } keyedMember
                     && KeyedResultName(keyedCall, keyedMember, scope, analysis) is { } keyedResult:
                return keyedResult;
            case CallExpressionSyntax call:
                return call.Target is null or QualifiedNameExpressionSyntax
                    ? null
                    : CallReturnTypeNameOf(call.Target, analysis);
            case ConstructExpressionSyntax { Type.Name: { } ctorName }:
                return analysis.AggregateEqualityFor(ctorName) is not null
                       && !analysis.IsAmbiguousAggregate(ctorName)
                    ? ctorName
                    : null;
            case LiteralExpressionSyntax lit:
                return Synthesised(LiteralShapes.DefaultLiteralTypeName(lit.LiteralKind), analysis);
            case LiteralPatternSyntax litPat:
                return Synthesised(LiteralShapes.DefaultLiteralTypeName(litPat.LiteralKind), analysis);
            default:
                return null;
        }
    }

    private static string? Synthesised(string? builtIn, ModuleAnalysis analysis) =>
        builtIn is not null && analysis.RebindsBuiltInName(builtIn) ? null : builtIn;

    /// <summary>The type of the built-in value a two-part name names, such as <c>Zone.Utc</c> or <c>Bytes.Empty</c>;
    /// null for any other name or when the head is an import qualifier of this module.</summary>
    internal static BoundType? BuiltInValueOf(
        string head, string member, SourceLocation location, ModuleAnalysis analysis)
    {
        if (analysis.Module.SyntaxTree is { } tree
            && ModuleSyntax.Of(tree) is { } syntax
            && syntax.Imports.Any(import => ImportBindings.QualifiersOf(import).Contains(head)))
            return null;
        string[] parts = [head, member];
        return (BuiltInConstructed(parts, analysis) ?? IntrinsicValueConstructed(parts, analysis)) is { } name
            ? analysis.BuiltInType(name, location)
            : null;
    }

    private static string? BuiltInConstructed(
        IReadOnlyList<string> parts, ModuleAnalysis analysis)
    {
        if (parts.Count != 2) return null;
        if (BuiltInConstructors.Named(parts[0], parts[1]) is not { IsValue: true })
            return null;
        return NoCompetingCallee(parts, parts[0], analysis);
    }

    private static string? IntrinsicValueConstructed(
        IReadOnlyList<string> parts, ModuleAnalysis analysis)
    {
        if (parts.Count != 2) return null;
        return IntrinsicConstructorTable.IntrinsicValueDenotes(parts[0], parts[1])
            is { } denoted
            ? NoCompetingCallee(parts, denoted, analysis)
            : null;
    }

    private static string? IntrinsicConstructed(
        IReadOnlyList<string> parts, int arity, ModuleAnalysis analysis)
    {
        if (parts.Count != 2) return null;
        var denoted = IntrinsicConstructorTable.IntrinsicConstructorDenotes(
            parts[0], parts[1], arity);
        return denoted is null ? null : NoCompetingCallee(parts, denoted, analysis);
    }

    private static string? NoCompetingCallee(
        IReadOnlyList<string> parts, string denoted, ModuleAnalysis analysis) =>
        analysis.HasCallParameterSlots(parts) ? null : Synthesised(denoted, analysis);

    private static string? VariantValueUnion(IReadOnlyList<string> parts, ModuleAnalysis analysis) =>
        VariantValueBoundType(parts, analysis, new SourceLocation(0, 0))?.Name.Head;

    internal static BoundType? VariantReferenceOf(
        string typeName, SourceLocation location, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (typeName.IndexOf('.') < 0)
            return null;
        var parts = typeName.Split('.');
        if (parts.Length < 2 || scope.ContainsKey(parts[0]))
            return null;
        var index = parts[parts.Length - 2] == "Variants" && analysis.ReadsTheHolder(parts)
            ? (parts.Length >= 3 ? parts.Length - 3 : -1)
            : parts.Length - 2;
        if (index < 0)
            return null;
        IReadOnlyList<string> qualified = index == parts.Length - 2
            ? parts
            : [.. parts.Take(index), parts[index], parts[parts.Length - 1]];
        return VariantValueBoundType(qualified, analysis, location);
    }

    internal static BoundType? VariantReferenceOf(
        SyntaxView value, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        var unwrapped = UnwrapParens(value);
        if (unwrapped is null) return null;
        var head = unwrapped switch
        {
            QualifiedNameExpressionSyntax { Parts.Count: >= 2 } path => path.Parts[0],
            CasePatternSyntax { Parts.Count: >= 2 } path => path.Parts[0],
            CallExpressionSyntax { Target: QualifiedNameExpressionSyntax { Parts.Count: >= 2 } target } => target.Parts[0],
            CasePayloadPatternSyntax { Target: CasePatternSyntax { Parts.Count: >= 2 } target } => target.Parts[0],
            ConstructExpressionSyntax { Type.Name: { } typeName } when typeName.IndexOf('.') >= 0 => typeName.Split('.')[0],
            RecordPatternSyntax { Type.Name: { } typeName } when typeName.IndexOf('.') >= 0 => typeName.Split('.')[0],
            _ => null,
        };
        if (head is null
            || scope.ContainsKey(head)
            || MatchArmSubsumption.VariantName(unwrapped) is not { } variant
            || WrittenOwners.PatternUnionOwner(unwrapped, analysis) is not { } owner
            || unwrapped is CallExpressionSyntax { Target: QualifiedNameExpressionSyntax callee } && CallReturnTypeNameOf(callee, analysis) is not null)
        {
            return null;
        }
        // A module prefix (`Right.Box.Full`) binds the owner in its module.
        return VariantValueBoundType(
            WrittenOwners.PatternOwnerPrefix(unwrapped, analysis) is { } prefix ? [.. prefix.Split('.'), owner, variant] : [owner, variant],
            analysis, unwrapped.Location);
    }

    private static BoundType? VariantValueBoundType(
        IReadOnlyList<string> parts,
        ModuleAnalysis analysis,
        SourceLocation location) =>
        WrittenVariantValueBoundType(parts, analysis, location)
        ?? (parts.Count >= 3 && parts[parts.Count - 2] == "Variants"
            && WrittenVariantValueBoundType([.. parts.Take(parts.Count - 2), parts[parts.Count - 1]], analysis, location) is { } held
            && analysis.VariantDomainOf(held, analysis.VariantInjectionScope())?.IsEnum != true
            ? held
            : null);

    private static BoundType? WrittenVariantValueBoundType(
        IReadOnlyList<string> parts,
        ModuleAnalysis analysis,
        SourceLocation location)
    {
        if (parts.Count >= 3)
        {
            return analysis.ConstructType(
                       string.Join(".", parts.Take(parts.Count - 1)), location) is { } qualified
                   && analysis.VariantDomainOf(qualified, analysis.VariantInjectionScope()) is { } qualifiedDomain
                   && qualifiedDomain.EffectiveVariants.Any(variant => variant.Name == parts[parts.Count - 1])
                   && analysis.ResolveBaseType(qualified) is { Base: var union }
                ? analysis.Relocate(union, location)
                : null;
        }
        if (parts.Count != 2) return null;
        var head = parts[0];
        if (analysis.AggregateEqualityFor(head) is not null
            || analysis.IsAmbiguousAggregate(head)
            || analysis.FunctionsByName.ContainsKey(head)
            || analysis.BindTypeNamed(head, location) is not { } declared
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

    private bool IsMemberCallOnAPath(
        QualifiedNameExpressionSyntax target, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        target.Parts.Count >= 3
        && DeclaredPathName(target.Parts, target.Parts.Count - 1, target.Location, scope, analysis) is not null;

    private string? KeyedResultName(
        CallExpressionSyntax call, MemberPath member, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (call.Arguments.Count == 0 && IntrinsicMemberCalls.ZeroArgument(member.MemberName))
            return call.Target is null ? null : DeclaredName(call.Target, scope, analysis);
        if (MemberObjectBaseType(member, scope, analysis) is not { } kind
            || analysis.BindTypeNamed(kind, call.Location) is not { } receiver)
            return null;
        return IntrinsicCallSignatures.KeyedResult(
                receiver, member.MemberName, call.Arguments.Count, call.Location, analysis)
            is { Identity: BoundTypeIdentity.BuiltIn { Name: var name }, TypeArguments.Count: 0 }
            ? Synthesised(name, analysis)
            : null;
    }

    public string? BaseTypeOf(
        SyntaxView node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (Tabled(node, scope, analysis, out var tabled))
            return tabled is not null && analysis.ResolveBaseType(tabled)?.Base is { } tabledBase
                ? NameHere(tabledBase, node, analysis)
                : null;
        if (BoundTypeOf(node, scope, analysis) is { } bound
            && analysis.ResolveBaseType(bound)?.Base is { } boundBase)
            return NameHere(boundBase, node, analysis);
        if (DeclaredName(node, scope, analysis) is { } declared)
            return analysis.BaseTypeName(declared);
        return null;
    }

    public string? BaseTypeOf(
        SyntaxNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        SyntaxView.Of(node) is { } view ? BaseTypeOf(view, scope, analysis) : null;

    internal BoundType? SubjectUnionTheNameMisses(
        SyntaxView subject, string? owner, IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types, IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis, ISet<string>? binders)
    {
        if ((Read(subject, scope, types, boundTypes, analysis, binders) ?? VariantReferenceOf(subject, scope, analysis))
                is not { } bound
            || analysis.ResolveBaseType(bound)?.Base is not { Identity: BoundTypeIdentity.Declared } union
            || owner is not null && analysis.BindTypeNamed(owner) is { } named
                && analysis.ResolveBaseType(named)?.Base.Identity == union.Identity)
            return null;
        return union;
    }

    private static IReadOnlyList<VariantField>? SubjectUnionPayload(
        SyntaxView pattern, string? variant, BoundType? subjectUnion, ModuleAnalysis? analysis) =>
        subjectUnion is null || variant is null || analysis is null || WrittenOwners.PatternOwnerSpelling(pattern, analysis) is not null
            ? null
            : analysis.VariantDomainOf(subjectUnion, analysis.VariantInjectionScope())?.PayloadOf(variant);

    internal string? TypeNameOf(
        SyntaxView node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        Tabled(node, scope, analysis, out var tabled)
            ? tabled is null ? DeclaredName(node, scope, analysis) : NameHere(tabled, node, analysis)
            : DeclaredName(node, scope, analysis)
              ?? (BoundTypeOf(node, scope, analysis) is { } bound ? NameHere(bound, node, analysis) : null);

    internal string? TypeNameOf(
        SyntaxNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        SyntaxView.Of(node) is { } view ? TypeNameOf(view, scope, analysis) : null;

    // A read of a field through `self` is read by the field's name, not from what typing recorded for it.
    private bool Tabled(
        SyntaxView node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis, out BoundType? type)
    {
        type = null;
        return !TypingOf(analysis) && SelfFieldPath(node, scope) is null && analysis.Facts.TryGetType(node, out type);
    }

    internal BoundType? BoundTypeOf(
        SyntaxView node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        scope is TypedScope typed
            ? Read(node, typed.Names, typed.Types, typed.BoundTypes, analysis, typed.Binders)
            : null;

    internal static string? NameHere(BoundType type, SyntaxView node, ModuleAnalysis analysis) =>
        NameHereAt(type, node.Location, analysis);

    internal static string? NameHere(BoundType type, SyntaxNode node, ModuleAnalysis analysis) =>
        NameHereAt(type, SyntaxView.Of(node)?.Location ?? node.Location, analysis);

    private static string? NameHereAt(BoundType type, SourceLocation location, ModuleAnalysis analysis) =>
        ScopeName(type) is { Length: > 0 } name
        && analysis.BindTypeNamed(name, location) is { } here
        && here.Identity == type.Identity
            ? name
            : null;

    internal static BoundType? AliasValue(BoundType owner, string member, ModuleAnalysis analysis) =>
        member == "Value" && analysis.ResolveBaseType(owner) is { AliasHops: >= 1, AliasPath: var path }
            ? path[1]
            : null;

    private static string? SumResult(string op, string? leftBase, string? rightBase)
    {
        var temporal = TemporalArithmetic.Classify(op, leftBase, rightBase);
        return temporal.IsTemporal
            ? temporal.Result
            : ClassifyScalarArithmetic(op, leftBase, rightBase).Result;
    }

    public ScalarLiteralOperands.TargetTypedLiteral? TargetTypedLiteralOperand(
        BinaryExpressionSyntax node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis)
    {
        if (node is null || node.Operator is null || node.Left is null || node.Right is null) return null;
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

        if (LiteralShapes.AsNumericLiteral(node.Left) is { } leftNum
            && LiteralShapes.AsNumericLiteral(node.Right) is null)
        {
            return TargetTypedNumeric(leftNum, node.Right, scope, analysis);
        }
        if (LiteralShapes.AsNumericLiteral(node.Right) is { } rightNum
            && LiteralShapes.AsNumericLiteral(node.Left) is null)
        {
            return TargetTypedNumeric(rightNum, node.Left, scope, analysis);
        }

        return null;
    }

    public ScalarLiteralOperands.TargetTypedLiteral? TargetTypedLiteralOperand(
        BinaryExpressionSyntax node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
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

    internal readonly record struct SiteTypes(
        IReadOnlyDictionary<string, WrittenType> Types,
        IReadOnlyDictionary<string, BoundType>? BoundTypes,
        ISet<string>? Binders)
    {
        public static SiteTypes Of(BoundSite site) => new(site.Types, site.BoundTypes, site.Binders);
    }

    private readonly record struct OptionPayload(
        LiteralExpressionSyntax Literal,
        SyntaxView Payload,
        int Depth,
        BoundType Compared,
        BoundType Element,
        string ElementBase,
        bool Spells,
        bool OnLeft);

    internal (BoundType Element, string ElementBase)? SpelledOptionPayloadElement(
        BinaryExpressionSyntax node,
        IReadOnlyDictionary<string, string> scope,
        SiteTypes site,
        ModuleAnalysis analysis) =>
        OptionPayloadLiteral(node, scope, site.Types, site.BoundTypes, analysis, site.Binders)
            is { } payload
            && (payload.Spells
                || string.Equals(OwnBase(payload.Literal), payload.ElementBase, StringComparison.Ordinal))
            ? (payload.Element, payload.ElementBase)
            : null;

    internal (SyntaxView Payload, int Depth, string Compared, string Element, string ElementBase)?
        OptionPayloadConstant(
            BinaryExpressionSyntax node,
            IReadOnlyDictionary<string, string> scope,
            SiteTypes site,
            ModuleAnalysis analysis) =>
        OptionPayloadLiteral(node, scope, site.Types, site.BoundTypes, analysis, site.Binders)
            is { } payload
        && payload.Literal.LiteralKind != LiteralKind.String
            ? (payload.Payload, payload.Depth, payload.Compared.Name.Format(),
               payload.Element.Name.Head, payload.ElementBase)
            : null;

    private OptionPayload? OptionPayloadLiteral(
        BinaryExpressionSyntax node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        if (node.Operator is null || node.Left is null || node.Right is null) return null;
        if (!ScalarLiteralOperands.IsTargetTypingOperator(node.Operator)) return null;
        if (SomePayload(node.Left) is { } left && SomePayload(node.Right) is null)
            return Against(left, node.Right, onLeft: true);
        if (SomePayload(node.Right) is { } right && SomePayload(node.Left) is null)
            return Against(right, node.Left, onLeft: false);
        return null;

        OptionPayload? Against((LiteralExpressionSyntax Literal, SyntaxView Payload, int Depth) some, SyntaxView other, bool onLeft)
        {
            if (Read(other, scope, types, boundTypes, analysis, binders) is not { } bound)
                return null;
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
            if (analysis.ResolveBaseType(element)?.Base.Name.Head is not { } elementBase)
                return null;
            return new OptionPayload(
                some.Literal, some.Payload, some.Depth, bound, element, elementBase,
                LiteralSpellsBase(some.Literal, elementBase), onLeft);
        }
    }

    private static (LiteralExpressionSyntax Literal, SyntaxView Payload, int Depth)? SomePayload(SyntaxView node)
    {
        if (UnwrapParens(node) is not SomeExpressionSyntax { Value: { } value }) return null;
        if (UnwrapParens(value) is SomeExpressionSyntax)
            return SomePayload(value) is { } inner
                ? (inner.Literal, inner.Payload, inner.Depth + 1)
                : null;
        var literal = LiteralShapes.AsNumericLiteral(value)
            ?? AsStringLiteral(value)
            ?? (UnwrapParens(value) switch
            {
                LiteralExpressionSyntax { LiteralKind: LiteralKind.HexByte } hex => hex,
                UnaryExpressionSyntax { Operator: "-", Operand: LiteralExpressionSyntax { LiteralKind: LiteralKind.HexByte } hex } => hex,
                _ => null,
            });
        return literal is null ? null : (literal, value, 1);
    }

    private static string OwnBase(LiteralExpressionSyntax literal) => LiteralShapes.DefaultLiteralTypeName(literal.LiteralKind) ?? "";

    public static bool LiteralSpellsBase(LiteralExpressionSyntax literal, string slotBase) =>
        LiteralSpellsBase(literal.LiteralKind, slotBase);

    public static bool LiteralSpellsBase(LiteralPatternSyntax literal, string slotBase) =>
        LiteralSpellsBase(literal.LiteralKind, slotBase);

    public static bool LiteralSpellsBase(LiteralKind kind, string slotBase) =>
        kind switch
        {
            LiteralKind.String => ScalarLiteralConstructors.Names.Contains(slotBase),
            LiteralKind.Integer or LiteralKind.HexByte => ConversionLattice.IsNumeric(slotBase),
            LiteralKind.Decimal =>
                slotBase is "Decimal" or "Rational",
            _ => false,
        };

    private static LiteralExpressionSyntax? AsStringLiteral(SyntaxView node) =>
        UnwrapParens(node) is LiteralExpressionSyntax { LiteralKind: LiteralKind.String } lit ? lit : null;

    private static bool SideHostsLiteral(SyntaxView side, LiteralExpressionSyntax literal) =>
        UnwrapParens(side) is { } unwrapped
        && (unwrapped.Equals(literal)
            || (unwrapped is UnaryExpressionSyntax { Operator: "-", Operand: { } inner }
                && UnwrapParens(inner)?.Equals(literal) == true));

    private ScalarLiteralOperands.TargetTypedLiteral? TargetTypedString(
        LiteralExpressionSyntax literal, SyntaxView other,
        IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        var baseType = BaseTypeOf(other, scope, analysis);
        return baseType is not null && ScalarLiteralConstructors.Names.Contains(baseType)
            ? new ScalarLiteralOperands.TargetTypedLiteral(literal, baseType)
            : null;
    }

    private ScalarLiteralOperands.TargetTypedLiteral? TargetTypedNumeric(
        LiteralExpressionSyntax literal, SyntaxView other,
        IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        var baseType = BaseTypeOf(other, scope, analysis);
        return baseType is not null && ConversionLattice.IsNumeric(baseType)
               && ConversionLattice.NumericJoin(OwnBase(literal), baseType) is { } common
            ? new ScalarLiteralOperands.TargetTypedLiteral(literal, common)
            : null;
    }

    public (string? Left, string? Right) OperandBaseTypes(
        BinaryExpressionSyntax node,
        IReadOnlyDictionary<string, string> scope,
        ModuleAnalysis analysis)
    {
        if (node is null || node.Left is null || node.Right is null) return (null, null);
        var left = BaseTypeOf(node.Left, scope, analysis);
        var right = BaseTypeOf(node.Right, scope, analysis);
        if (TargetTypedLiteralOperand(node, scope, analysis) is not { } hit)
            return (left, right);
        return SideHostsLiteral(node.Left, hit.Literal)
            ? (hit.TypeName, right)
            : (left, hit.TypeName);
    }

    public (string? Left, string? Right) OperandBaseTypes(
        BinaryExpressionSyntax node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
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

    public readonly record struct ScalarArithmeticFit(bool Governed, string? Result);

    public static ScalarArithmeticFit ClassifyScalarArithmetic(
        string op, string? left, string? right)
    {
        if (IsAggregateName(left) || IsAggregateName(right))
        {
            var declined = left is null || right is null
                || TemporalArithmetic.IsTemporalBase(left) || TemporalArithmetic.IsTemporalBase(right)
                || op is "==" or "!=" || IsOrderingOperator(op)
                || op == "+" && (left == "String" || right == "String");
            return new ScalarArithmeticFit(!declined, null);
        }
        if (!ConversionLattice.Governs(left, right))
            return new ScalarArithmeticFit(false, null);
        if (TemporalArithmetic.IsTemporalBase(left) || TemporalArithmetic.IsTemporalBase(right))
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

    public static bool IsOrderingOperator(string op) =>
        ArithmeticPolicy.ScalarArithmeticPolicyFunctions.IsOrderingOperator(op);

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

    internal static bool Orders(string name)
    {
        return TemporalArithmetic.IsTemporalBase(name)
            ? TemporalArithmetic.Classify("<", name, name).Result is not null
            : ClassifyScalarArithmetic("<", name, name).Result is not null;
    }

    private static string? DenotedName(ArithmeticPolicy.ArithmeticResult result) =>
        result is ArithmeticPolicy.ArithmeticResult.Variants.Denotes denotes ? denotes.TypeName : null;

    public static bool StringTakesOperator(string op) =>
        op is "==" or "!="
        || ClassifyScalarArithmetic(op, "String", "String").Result is not null;

    internal static bool IsGovernedNonNumeric(string? baseType) =>
        IsAggregateName(baseType)
        || baseType is not null
           && ConversionLattice.Governs(baseType, baseType)
           && !ConversionLattice.IsNumeric(baseType)
           && !TemporalArithmetic.IsTemporalBase(baseType);

    public static string? ResolveMember(string objType, string member, ModuleAnalysis analysis)
    {
        var declared = ResolveMemberTypeRef(objType, member, analysis);
        if (declared is not null) return analysis.IsTypeParameter(declared) ? null : declared.Head;
        if (analysis.BindTypeNamed(objType) is { } owner
            && (analysis.MemberTypeOf(owner, member) ?? AliasValue(owner, member, analysis)) is { } held)
            return NameHereAt(held, held.Location, analysis);
        var component = TemporalMembers.Of(analysis.BaseTypeName(objType), member);
        return component is null ? null : Synthesised(component.Value.Result, analysis);
    }

    private static WrittenType? ResolveMemberTypeRef(
        string objType, string member, ModuleAnalysis analysis)
    {
        var parts = objType.Split('.');
        if (parts.Length >= 3 && parts[parts.Length - 2] == "Variants")
            return analysis.VariantNamedFieldTypeRef(
                parts[parts.Length - 3], parts[parts.Length - 1], member);
        return analysis.MemberDeclaredTypeRef(objType, member);
    }

    public SyntaxView PeelValueAccess(
        SyntaxView node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (UnwrapParens(node) is { } unwrapped)
            node = unwrapped;
        if (node is MemberAccessExpressionSyntax { Object: NameExpressionSyntax { Name: "self" } } selfField
            && !scope.ContainsKey("self"))
        {
            node = SelfFieldReads.ByName(selfField);
        }
        while (node is MemberAccessExpressionSyntax { Object: { } obj, MemberName: "Value" })
        {
            var objType = DeclaredName(obj, scope, analysis);
            if (objType is not null && analysis.BaseTypeName(objType) != objType)
                node = obj; // an alias's `.Value` reads its base value
            else
                break; // a real `.Value` field (or unresolvable) — keep it
        }
        return node;
    }

    public SyntaxView? PeelValueAccess(
        SyntaxNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        SyntaxView.Of(node) is { } view ? PeelValueAccess(view, scope, analysis) : null;

    public static string DescribeInput(SyntaxView? input) => UnwrapParens(input) switch
    {
        NameExpressionSyntax { Name: { } name } => name,
        NamePatternSyntax { Name: { } name } => name,
        WildcardPatternSyntax => "_",
        LiteralExpressionSyntax literal => SyntaxSpelling.Spell(literal),
        LiteralPatternSyntax literal => SyntaxSpelling.Spell(literal),
        QualifiedNameExpressionSyntax q => string.Join(".", q.Parts),
        CasePatternSyntax c => string.Join(".", c.Parts),
        MemberAccessExpressionSyntax m => $"{DescribeReceiver(m.Object)}.{m.MemberName}",
        MemberAccessPatternSyntax m => $"{DescribeReceiver(m.Object)}.{m.MemberName}",
        IndexExpressionSyntax i => $"{DescribeReceiver(i.Collection)}[{SyntaxSpelling.Spell(i.Index)}]",
        // A call result as written, with its arguments elided (#1110).
        CallExpressionSyntax c => $"{DescribeReceiver(c.Target)}({(c.Arguments.Count == 0 ? "" : "…")})",
        TernaryExpressionSyntax => "… ? … : …",
        MatchExpressionSyntax => "match …",
        TableExpressionSyntax => "match (…)",
        { } other => SyntaxSpelling.Spell(other),
        null => "column",
    };

    public static string DescribeInput(SyntaxNode? input) => DescribeInput(SyntaxView.Of(input));

    /// <summary>A value the binder made, such as the head of <c>Color.Wide.fold(…)</c>, has no syntax to describe.</summary>
    public static string DescribeInput(BoundExpr input) => input.Synthesized ? input.Spelling : DescribeInput(input.Syntax);

    // A conditional receiver keeps its parentheses, so the member reads as applied to the whole conditional.
    private static string DescribeReceiver(SyntaxView? receiver) =>
        UnwrapParens(receiver) is TernaryExpressionSyntax ? $"({DescribeInput(receiver)})" : DescribeInput(receiver);

    public string? InferLetType(
        LetStatementSyntax let, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (let.TypeAnnotation is { Name: { } annotated }) return annotated;
        if (let.Value is not { } value) return null;
        if (HoldsDivisionOrRounding(value))
        {
            var sites = SitesUnder(
                value, scope, new Dictionary<string, WrittenType>(StringComparer.Ordinal), null, analysis);
            return Synthesised(ArithmeticResult(value, leaf => BaseTypeOf(
                leaf, sites.TryGetValue(leaf, out var site) ? site.Scope : scope, analysis)), analysis);
        }
        return DeclaredName(value, scope, analysis);
    }

    /// <summary>The type <paramref name="let"/> gives its name: its annotation as written, or the type its value
    /// reads at.</summary>
    public ScopeType? InferLetScopeType(
        LetStatementSyntax let,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        if (let.TypeAnnotation is { } annotation) return ScopeType.Of(annotation);
        if (let.Value is not { } value) return null;
        var inferred = HoldsDivisionOrRounding(value)
            ? ArithmeticResult(value, BuiltInBaseOfParts(value, scope, types, boundTypes, analysis, null))
                is { } builtIn
                ? analysis.BuiltInType(builtIn, value.Location)
                : null
            : Read(value, scope, types, boundTypes, analysis);
        return inferred is null ? null : ScopeType.Of(inferred);
    }

    internal Func<SyntaxView, string?> BuiltInBaseOfParts(
        SyntaxView value,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, WrittenType> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        string? Outer(SyntaxView part) => BoundBuiltInBase(part, scope, types, boundTypes, analysis, binders);
        if (!BindsInArms(value))
            return Outer;
        var sites = SitesUnder(value, scope, types, boundTypes, analysis);
        return part => sites.TryGetValue(part, out var site) ? BoundBuiltInBase(part, site, analysis) : Outer(part);
    }

    private static bool BindsInArms(SyntaxView node) =>
        node is MatchExpressionSyntax or TableExpressionSyntax || SyntaxWalk.Children(node).Any(BindsInArms);

    internal static bool HoldsDivisionOrRounding(SyntaxView value) =>
        ResultFlow.Leaves(value).Any(HasDivisionOrRounding);

    private static bool HasDivisionOrRounding(SyntaxView node) => UnwrapParens(node) switch
    {
        ExpressionStatementSyntax { Expression: { } expr } => HasDivisionOrRounding(expr),
        RoundedExpressionSyntax
            or BinaryExpressionSyntax { Operator: "/" }
            or BinaryPatternSyntax { Operator: "/" } => true,
        BinaryExpressionSyntax { Operator: "+" or "-" or "*", Left: { } l, Right: { } r } =>
            HasDivisionOrRounding(l) || HasDivisionOrRounding(r),
        BinaryPatternSyntax { Operator: "+" or "-" or "*", Left: { } l, Right: { } r } =>
            HasDivisionOrRounding(l) || HasDivisionOrRounding(r),
        UnaryExpressionSyntax { Operator: "-", Operand: { } op } => HasDivisionOrRounding(op),
        UnaryPatternSyntax { Operator: "-", Operand: { } op } => HasDivisionOrRounding(op),
        _ => false,
    };

    private static string? ArithmeticResult(SyntaxView node, Func<SyntaxView, string?> baseOf)
    {
        switch (UnwrapParens(node))
        {
            case null:
                return null;
            case ExpressionStatementSyntax { Expression: { } expr }:
                return ArithmeticResult(expr, baseOf);
            case TernaryExpressionSyntax or MatchExpressionSyntax or TableExpressionSyntax or BlockSyntax:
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
            case RoundedExpressionSyntax { Operand: { } roundedOp }:
                return IsNumber(ArithmeticResult(roundedOp, baseOf)) ? "Rational" : null;
            case BinaryExpressionSyntax { Operator: "/", Left: { } divLeft, Right: { } divRight }:
                return IsNumber(ArithmeticResult(divLeft, baseOf))
                       && IsNumber(ArithmeticResult(divRight, baseOf))
                    ? "Rational"
                    : null;
            case BinaryPatternSyntax { Operator: "/", Left: { } divPatLeft, Right: { } divPatRight }:
                return IsNumber(ArithmeticResult(divPatLeft, baseOf))
                       && IsNumber(ArithmeticResult(divPatRight, baseOf))
                    ? "Rational"
                    : null;
            case BinaryExpressionSyntax { Operator: ("+" or "-" or "*") and var op, Left: { } binLeft, Right: { } binRight }:
            {
                var left = ArithmeticResult(binLeft, baseOf);
                var right = ArithmeticResult(binRight, baseOf);
                return left is null || right is null ? null : SumResult(op, left, right);
            }
            case BinaryPatternSyntax { Operator: ("+" or "-" or "*") and var patOp, Left: { } binPatLeft, Right: { } binPatRight }:
            {
                var left = ArithmeticResult(binPatLeft, baseOf);
                var right = ArithmeticResult(binPatRight, baseOf);
                return left is null || right is null ? null : SumResult(patOp, left, right);
            }
            case UnaryPatternSyntax { FoldedSignedLiteral: not null }:
                return baseOf(node);
            case UnaryExpressionSyntax { Operator: "-", Operand: { } negOp }:
                return ArithmeticResult(negOp, baseOf) is { } negated
                       && ConversionLattice.IsNumeric(negated)
                    ? NegatedBase(negated)
                    : null;
            case UnaryPatternSyntax { Operator: "-", Operand: { } negPatOp }:
                return ArithmeticResult(negPatOp, baseOf) is { } patNegated
                       && ConversionLattice.IsNumeric(patNegated)
                    ? NegatedBase(patNegated)
                    : null;
            default:
                return baseOf(node);
        }
    }

    private static bool IsNumber(string? type) =>
        type is not null && (ConversionLattice.IsNumeric(type) || Rounding.IsWholeNumberBase(type));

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

    public static Dictionary<string, string> ExtendWithArmBindings(
        RejectionHandling? handled, MatchArmSyntax arm, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis,
        string? subjectOwner, ScopeType? subjectType, BoundType? subjectUnion = null)
    {
        if (arm.Pattern is null)
            return CopyMap(scope);
        if (handled is not { } handling)
            return ExtendWithArmBindings(arm.Pattern, scope, analysis, subjectOwner, subjectType, subjectUnion);
        var armScope = CopyMap(scope);
        if (RejectionSites.ValueBinding(handling, arm.Pattern) is { } value)
        {
            armScope[value.Name] = ScopeName(handling.SuccessScopeType, analysis);
            return armScope;
        }
        foreach (var (name, type) in KindPayloadBindings(arm.Pattern, handling, analysis))
        {
            if (type is not null) armScope[name] = ScopeName(type, analysis);
            else armScope.Remove(name);
        }
        return armScope;
    }

    public static IEnumerable<(string Name, ScopeType Type)> ArmBindingTypes(
        RejectionHandling? handled, MatchArmSyntax arm, ScopeType? subjectType, string? subjectOwner, ModuleAnalysis? analysis,
        BoundType? subjectUnion = null)
    {
        if (arm.Pattern is null)
            return [];
        if (handled is not { } handling)
            return ArmBindingTypes(arm.Pattern, subjectType, subjectOwner, analysis, subjectUnion);
        if (RejectionSites.ValueBinding(handling, arm.Pattern) is { } value)
            return [(value.Name, handling.SuccessScopeType)];
        return analysis is null
            ? []
            : KindPayloadBindings(arm.Pattern, handling, analysis)
                .Where(binding => binding.Type is not null)
                .Select(binding => (binding.Name, ScopeType.Of(binding.Type!)));
    }

    internal static IEnumerable<(string Name, WrittenType? Type)> KindPayloadBindings(
        SyntaxView pattern, RejectionHandling handling, ModuleAnalysis analysis)
    {
        var variant = MatchArmSubsumption.VariantName(pattern);
        var payload = variant is null ? null : analysis.ErrorDomainOf(handling)?.PayloadOf(variant);
        foreach (var position in ArmBindingPositions(pattern))
        {
            if (position.Name == "_") continue;
            var field = payload is null ? null
                : position.Field is not null
                    ? payload.FirstOrDefault(f => string.Equals(f.Name, position.Field, StringComparison.Ordinal))
                    : position.Positional >= 0 && position.Positional < payload.Count
                        ? payload[position.Positional]
                        : null;
            yield return (position.Name, field?.Type);
        }
    }

    public static IEnumerable<string> ArmBoundNames(MatchExpressionSyntax match, MatchArmSyntax arm) =>
        arm.Pattern is null ? [] : ArmBoundNames(arm.Pattern);

    public static IEnumerable<PatternBinder> ArmBindingIdentifiers(MatchExpressionSyntax match, MatchArmSyntax arm) =>
        arm.Pattern is null ? [] : ArmBindingIdentifiers(arm.Pattern);

    public static Dictionary<string, string> ExtendWithArmBindings(
        SyntaxView pattern, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis,
        string? subjectOwner = null, ScopeType? subjectType = null, BoundType? subjectUnion = null)
    {
        var armScope = CopyMap(scope);
        var variant = MatchArmSubsumption.VariantName(pattern);
        var byType = new Dictionary<string, ScopeType>(StringComparer.Ordinal);
        foreach (var (name, type) in ArmBindingTypes(
                     pattern, subjectType, subjectOwner, analysis, subjectUnion))
            byType[name] = type;

        var spelledOwner = WrittenOwners.PatternOwnerSpelling(pattern, analysis);
        var owner = spelledOwner ?? subjectOwner;
        var readsSubjectUnion = spelledOwner is null && subjectUnion is not null;

        string? Positional(int i) =>
            variant is null || readsSubjectUnion ? null
            : (owner is not null ? analysis.VariantPayloadTypeName(owner, variant, i) : null)
              ?? (spelledOwner is null ? analysis.VariantPayloadTypeName(variant, i) : null);
        string? Named(string field) =>
            variant is null || readsSubjectUnion ? null
            : (owner is not null ? analysis.VariantNamedFieldTypeName(owner, variant, field) : null)
              ?? (spelledOwner is null ? analysis.VariantNamedFieldTypeName(variant, field) : null);

        // The declared type of a payload of a generic union names the type parameters, not what the instance holds.
        var namesParameters = GenericInstance(pattern, subjectType, subjectUnion, analysis) is not null;

        void Bind(string name, string? declaredType)
        {
            if (name == "_") return;
            if ((declaredType is null || namesParameters) && byType.TryGetValue(name, out var typed))
                declaredType = ScopeName(typed, analysis);
            if (declaredType is not null) armScope[name] = declaredType;
            else armScope.Remove(name);
        }

        foreach (var position in ArmBindingPositions(pattern))
        {
            Bind(position.Name,
                position.Field is not null ? Named(position.Field)
                : position.Positional >= 0 ? Positional(position.Positional)
                : null);
        }
        return armScope;
    }

    public static IEnumerable<(string Name, ScopeType Type)> ArmBindingTypes(
        SyntaxView pattern, ScopeType? subjectType,
        string? subjectOwner = null, ModuleAnalysis? analysis = null, BoundType? subjectUnion = null)
    {
        var unwrapped = UnwrapParens(pattern);
        if (unwrapped is null) yield break;
        if (subjectType is not null)
        {
            switch (unwrapped)
            {
                case NamePatternSyntax { Name: { } idName } id when IsBinder(id):
                    yield return (idName, subjectType);
                    yield break;
                case NameExpressionSyntax { Name: { } idName } id when IsBinder(id):
                    yield return (idName, subjectType);
                    yield break;
                case BoundCasePatternSyntax binding when !binding.HasPayload:
                    if (binding.Case is { } innerCase)
                    {
                        foreach (var inner in ArmBindingTypes(innerCase, subjectType, subjectOwner, analysis, subjectUnion))
                            yield return inner;
                        if (binding.Name is { } caseBinder
                            && UnwrapParens(innerCase) is TypeCasePatternSyntax or CasePatternSyntax
                            && CaseValueType(innerCase, subjectType, subjectUnion, analysis) is { } caseType)
                            yield return (caseBinder, ScopeType.Of(caseType));
                        if (binding.Name is { } boundName
                            && UnwrapParens(innerCase) is WildcardPatternSyntax or NameExpressionSyntax { Name: "_" }
                                or SomePatternSyntax or SomeExpressionSyntax
                                or NonePatternSyntax or NoneExpressionSyntax
                                or RecordPatternSyntax { Bare: true } or ConstructExpressionSyntax { Bare: true })
                            yield return (boundName, subjectType);
                    }
                    yield break;
                case BoundCasePatternSyntax { Arguments: { Count: 1 } boundArgs } binding
                    when SpelledArguments(subjectType, "Result", 2) is [var bOk, var bError]:
                {
                    var payload = MatchArmSubsumption.VariantName(binding) switch
                    {
                        "Ok" => bOk,
                        "Error" => bError,
                        _ => null,
                    };
                    if (payload is not null)
                    {
                        foreach (var inner in ArmBindingTypes(boundArgs[0], payload, payload.Head, analysis))
                            yield return inner;
                    }
                    yield break;
                }
                case SomePatternSyntax { Value: { } someVal } when SpelledArguments(subjectType, "Option", 1) is [var held]:
                    foreach (var inner in ArmBindingTypes(someVal, held, held.Head, analysis))
                        yield return inner;
                    yield break;
                case SomeExpressionSyntax { Value: { } someVal } when SpelledArguments(subjectType, "Option", 1) is [var held]:
                    foreach (var inner in ArmBindingTypes(someVal, held, held.Head, analysis))
                        yield return inner;
                    yield break;
                case CasePayloadPatternSyntax { Arguments.Count: 1 } call when SpelledArguments(subjectType, "Result", 2) is [var ok, var error]:
                {
                    var resultVariant = MatchArmSubsumption.VariantName(call);
                    var payload = resultVariant switch
                    {
                        "Ok" => ok,
                        "Error" => error,
                        _ => null,
                    };
                    if (payload is not null)
                    {
                        foreach (var inner in ArmBindingTypes(call.Arguments[0], payload, payload.Head, analysis))
                            yield return inner;
                    }
                    yield break;
                }
                case CallExpressionSyntax { Arguments.Count: 1 } call when SpelledArguments(subjectType, "Result", 2) is [var ok, var error]:
                {
                    var resultVariant = MatchArmSubsumption.VariantName(call);
                    var payload = resultVariant switch
                    {
                        "Ok" => ok,
                        "Error" => error,
                        _ => null,
                    };
                    if (payload is not null)
                    {
                        foreach (var inner in ArmBindingTypes(call.Arguments[0], payload, payload.Head, analysis))
                            yield return inner;
                    }
                    yield break;
                }
            }
        }

        var variant = MatchArmSubsumption.VariantName(unwrapped);
        var spelledOwner = WrittenOwners.PatternOwnerSpelling(unwrapped, analysis);
        var instance = GenericInstance(unwrapped, subjectType, subjectUnion, analysis);
        ScopeType Held(WrittenType declared) =>
            instance is not null
            && analysis!.BindTypeIn(declared, ((BoundTypeIdentity.Declared)instance.Identity).ModuleName) is { } bound
                ? ScopeType.Of(analysis.Instantiated(bound, instance))
                : ScopeType.Of(declared);
        if (spelledOwner is null && subjectUnion is not null)
        {
            if (SubjectUnionPayload(unwrapped, variant, subjectUnion, analysis) is not { } payload) yield break;
            foreach (var position in ArmBindingPositions(unwrapped))
            {
                if (position.Name == "_") continue;
                var field = position.Field is not null
                    ? payload.FirstOrDefault(f => string.Equals(f.Name, position.Field, StringComparison.Ordinal))
                    : position.Positional >= 0 && position.Positional < payload.Count ? payload[position.Positional] : null;
                if (field is not null) yield return (position.Name, Held(field.Type));
            }
            yield break;
        }
        var owner = spelledOwner ?? subjectOwner;
        if (variant is null || owner is null || analysis is null) yield break;
        foreach (var position in ArmBindingPositions(unwrapped))
        {
            if (position.Name == "_") continue;
            var type = position.Field is not null
                ? analysis.VariantNamedFieldTypeRef(owner, variant, position.Field)
                : position.Positional >= 0
                    ? analysis.VariantPayloadTypeRef(owner, variant, position.Positional)
                    : null;
            if (type is not null) yield return (position.Name, Held(type));
        }
    }

    /// <summary>The instance of a generic union that <paramref name="pattern"/> matches a case of; null when the
    /// subject is no such instance, or the pattern names a case of another declaration.</summary>
    private static BoundType? GenericInstance(
        SyntaxView pattern, ScopeType? subjectType, BoundType? subjectUnion, ModuleAnalysis? analysis) =>
        analysis is not null
        && (subjectUnion ?? subjectType?.Bind(analysis)) is { } subject
        && analysis.GenericUnionOf(subject) is not null
        && analysis.ResolveBaseType(subject)?.Base is { Identity: BoundTypeIdentity.Declared, TypeArguments.Count: > 0 } instance
        && (WrittenOwners.PatternOwnerSpelling(pattern, analysis) is not { } spelled
            || analysis.BindTypeNamed(spelled) is { } named
                && analysis.ResolveBaseType(named)?.Base.Identity == instance.Identity)
            ? instance
            : null;

    /// <summary>The type of the value that a binder on the case <paramref name="matched"/> holds: the case type that
    /// typing records for it.</summary>
    private static BoundType? CaseValueType(
        SyntaxView matched, ScopeType subjectType, BoundType? subjectUnion, ModuleAnalysis? analysis) =>
        analysis is not null && MatchArmSubsumption.VariantName(matched) is { } caseName
            && (subjectUnion ?? subjectType.Bind(analysis)) is { } union
            ? analysis.CaseTypeOf(union, caseName, analysis.VariantInjectionScope())
            : null;

    /// <summary>The type arguments of <paramref name="type"/> when it is spelled <paramref name="head"/> with
    /// <paramref name="arity"/> of them, each as the scope holds it; otherwise null.</summary>
    private static ScopeType[]? SpelledArguments(ScopeType type, string head, int arity) => type switch
    {
        ScopeType.Written { Type: var written }
            when written.Head == head && written.Arguments.Count == arity =>
            [.. written.Arguments.Select(ScopeType.Of)],
        ScopeType.Bound { Type: var bound }
            when bound.Name.Head == head && bound.Name.Arguments.Count == arity && bound.TypeArguments.Count == arity =>
            [.. bound.TypeArguments.Select(ScopeType.Of)],
        _ => null,
    };

    public readonly record struct ArmBindingPosition(string Name, int Positional, string? Field);

    private static string? BinderName(SyntaxView? pattern) => UnwrapParens(pattern) switch
    {
        NamePatternSyntax { Name: { } name and not "_" } when IsValueName(name) => name,
        NameExpressionSyntax { Name: { } name and not "_" } when IsValueName(name) => name,
        _ => null,
    };

    public static IEnumerable<ArmBindingPosition> ArmBindingPositions(SyntaxView? pattern)
    {
        switch (UnwrapParens(pattern))
        {
            case NamePatternSyntax { Name: { } bareName and not "_" } when IsValueName(bareName):
                yield return new ArmBindingPosition(bareName, -1, null);
                break;
            case NameExpressionSyntax { Name: { } bareExprName and not "_" } when IsValueName(bareExprName):
                yield return new ArmBindingPosition(bareExprName, -1, null);
                break;
            case BoundCasePatternSyntax binding:
                if (binding.Arguments is { } boundArgs)
                {
                    foreach (var pos in PositionalArgumentPositions(boundArgs))
                        yield return pos;
                }
                else if (binding.Fields is { } boundFields)
                {
                    foreach (var pos in RecordFieldPositions(boundFields))
                        yield return pos;
                }
                else if (binding.Case is { } innerCase)
                {
                    foreach (var inner in ArmBindingPositions(innerCase))
                        yield return inner;
                }
                if (binding.Name is { } bindingName)
                    yield return new ArmBindingPosition(bindingName, -1, null);
                break;
            case CasePayloadPatternSyntax payload:
                foreach (var pos in PositionalArgumentPositions(payload.Arguments))
                    yield return pos;
                break;
            case CallExpressionSyntax call:
                foreach (var pos in PositionalArgumentPositions(call.Arguments))
                    yield return pos;
                break;
            case SomePatternSyntax { Value: { } someVal }:
                if (BinderName(someVal) is { } someName)
                {
                    yield return new ArmBindingPosition(someName, 0, null);
                }
                else
                {
                    foreach (var nested in ArmBoundNames(someVal))
                        yield return new ArmBindingPosition(nested, -1, null);
                }
                break;
            case SomeExpressionSyntax { Value: { } someExprVal }:
                if (BinderName(someExprVal) is { } someExprName)
                {
                    yield return new ArmBindingPosition(someExprName, 0, null);
                }
                else
                {
                    foreach (var nested in ArmBoundNames(someExprVal))
                        yield return new ArmBindingPosition(nested, -1, null);
                }
                break;
            case RecordPatternSyntax record:
                foreach (var pos in RecordFieldPositions(record.Fields))
                    yield return pos;
                break;
            case ConstructExpressionSyntax ctor:
                foreach (var pos in RecordFieldPositions(ctor.Assignments))
                    yield return pos;
                break;
        }
    }

    public static IEnumerable<ArmBindingPosition> ArmBindingPositions(SyntaxNode? pattern) =>
        ArmBindingPositions(SyntaxView.Of(pattern));

    private static IEnumerable<ArmBindingPosition> PositionalArgumentPositions(IReadOnlyList<SyntaxView> arguments)
    {
        for (var i = 0; i < arguments.Count; i++)
        {
            if (BinderName(arguments[i]) is { } name)
            {
                yield return new ArmBindingPosition(name, i, null);
            }
            else
            {
                foreach (var nested in ArmBoundNames(arguments[i]))
                    yield return new ArmBindingPosition(nested, -1, null);
            }
        }
    }

    private static IEnumerable<ArmBindingPosition> RecordFieldPositions(IReadOnlyList<FieldAssignmentSyntax> fields)
    {
        foreach (var fa in fields)
        {
            if (fa.Path.Count == 1 && BinderName(fa.Value) is { } name)
            {
                yield return new ArmBindingPosition(name, -1, fa.Path[0]);
            }
            else if (fa.Value is { } nestedVal)
            {
                foreach (var nested in ArmBoundNames(nestedVal))
                    yield return new ArmBindingPosition(nested, -1, null);
            }
        }
    }

    public static IEnumerable<string> ArmBoundNames(SyntaxView? pattern) =>
        SyntaxPatternHelpers.BoundNames(pattern);

    public static IEnumerable<string> ArmBoundNames(SyntaxNode? pattern) =>
        ArmBoundNames(SyntaxView.Of(pattern));

    public static IEnumerable<PatternBinder> ArmBindingIdentifiers(SyntaxView? pattern)
    {
        if (pattern is null) yield break;
        foreach (var token in SyntaxPatternHelpers.BindingTokens(pattern))
            yield return new PatternBinder(token.Value, token.Location, token.EndLocation, token.Parent ?? pattern.Node);
    }

    public static IEnumerable<PatternBinder> ArmBindingIdentifiers(SyntaxNode? pattern) =>
        ArmBindingIdentifiers(SyntaxView.Of(pattern));

    public static bool IsValueName(string name) => SyntaxPatternHelpers.IsValueName(name);

    public static bool IsBinder(SyntaxView? pattern) => SyntaxPatternHelpers.IsBinder(pattern);

    public static SyntaxView? CaseOf(SyntaxView? pattern) => SyntaxPatternHelpers.CaseOf(pattern);

    public static PatternBinder? TopBinder(SyntaxView? pattern) =>
        pattern is not null && SyntaxPatternHelpers.TopBinderToken(pattern) is { } tok
            ? new PatternBinder(tok.Value, tok.Location, tok.EndLocation, tok.Parent ?? pattern.Node)
            : null;
}
