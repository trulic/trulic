using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax;
using ArithmeticPolicy = Trulic.Compiler.Analysis.ScalarArithmeticPolicy;

namespace Trulic.Compiler.Hir;

internal sealed partial class HirReader
{
    private bool IfResultTypes(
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

    public static bool IsWildcard(AstNode pattern) => PatternSyntax.IsWildcard(pattern);

    internal BoundType? Read(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null)
    {
        // The typing pass takes `self.Field` as written, and records no type for it; a reader after it reads the
        // field by its name.
        if (!TypingOf(analysis) && SelfFieldPath(node, scope) is { } selfField)
            return ReadSelfField(selfField, node, scope, types, boundTypes, analysis, binders);
        if (TypingOf(analysis))
            return Synthesize(node, scope, types, boundTypes, analysis, binders);
        var typed = analysis.Facts;
        if (typed.TryGetType(node, out var type)) return type;
        return Synthesize(node, scope, types, boundTypes, analysis, binders, typed.TypeOf);
    }

    internal BoundType? Synthesize(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null,
        Func<AstNode, BoundType?>? knownTypes = null)
    {
        if (!TypingOf(analysis) && SelfFieldPath(node, scope) is { } selfField)
            return ReadSelfField(selfField, node, scope, types, boundTypes, analysis, binders);
        var lookupKnown = knownTypes ?? KnownTo(analysis);
        if (lookupKnown?.Invoke(node) is { } known)
            return known;
        if (node is LiteralExpr literal)
            return LiteralShapes.DefaultLiteralTypeName(literal.Kind) is { } name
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
            return SynthesizeLastSegmentAsMember(
                examplePath.Parts, examplePath.Location, scope, types, boundTypes, analysis, binders);
        }

        if (node is ExprStatement wrapped)
            return Read(wrapped.Expression, scope, types, boundTypes, analysis, binders);

        if (node is MatchExpr or TableExpr)
        {
            var branchSites = BranchResults(node, scope, types, boundTypes, analysis);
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
            return ConversionLattice.CommonType(candidates, analysis) is { } common ? analysis.Relocate(common, node.Location) : null;
        }

        if (node is IfExpr conditional)
        {
            var results = new List<BoundType>();
            return IfResultTypes(conditional, scope, types, boundTypes, analysis, binders, results)
                   && ConversionLattice.CommonType(results, analysis) is { } join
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
                or "&&" or "||")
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

        if (node is ConstructExpr construct)
            return analysis.ConstructType(construct.Type)
                   ?? (construct.Type.Name.Split('.') is { Length: >= 3 } constructParts
                       && !scope.ContainsKey(constructParts[0])
                       && binders?.Contains(constructParts[0]) != true
                           ? VariantValueBoundType(constructParts, analysis, node.Location)
                           : null);

        if (node is SomeExpr some
            && !NumericNarrowingAnalyzer.IsConstant(some.Value)
            && Read(some.Value, scope, types, boundTypes, analysis, binders) is { } payload)
        {
            return analysis.BuiltInType("Option", [payload], some.Location);
        }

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
                    declaredObject, member.MemberName, analysis);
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
                && BytesMembers.NamesAByteString(TypeNameOf(calledMember.Object, scope, analysis), analysis)
                && BytesMembers.ResultTypeOf(calledMember.MemberName, call.Location, analysis) is { } bytesResult)
                return bytesResult;

            if (CollectionIntrinsicBoundResult(
                    call, calledMember, call.Arguments, called: true,
                    scope, types, boundTypes, analysis, binders) is { } collectionResult)
                return collectionResult;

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

        if (node is CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: >= 2 } construction }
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
        return node is QualifiedIdentifierExpr longer
            ? SynthesizeLastSegmentAsMember(longer.Parts, longer.Location, scope, types, boundTypes, analysis, binders)
            : null;
    }

    internal static BoundType? SynthesizeIdentifier(
        string name,
        SourceLocation location,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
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
        IReadOnlyDictionary<string, TypeRef> types,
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
            var memberName = parts[^1];
            BoundType? ReadPrefix() => parts.Count == 2
                ? SynthesizeIdentifier(parts[0], location, scope, types, boundTypes, analysis)
                : SynthesizePath([.. parts.Take(parts.Count - 1)], location, scope, types, boundTypes, analysis, binders);

            var signature = IntrinsicCallSignatures.Named(memberName)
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
                    null, location, ReadPrefix(), memberName, Array.Empty<AstNode>(), called: false,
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

    internal BoundType? SynthesizeMember(
        BoundType receiver,
        string memberName,
        SourceLocation location,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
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
        IReadOnlyList<AstNode> arguments,
        SourceLocation location,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders = null)
    {
        var signature = IntrinsicCallSignatures.Named(memberName)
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
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        if (parts.Count < 2 || !parts.Skip(1).Any(IntrinsicMemberCalls.IsReserved))
            return null;
        var objectType = parts.Count == 2
            ? SynthesizeIdentifier(parts[0], location, scope, types, boundTypes, analysis)
            : SynthesizePath([.. parts.Take(parts.Count - 1)], location, scope, types, boundTypes, analysis, binders);
        var declaredObject = DeclaredPathName(parts, parts.Count - 1, location, scope, analysis);
        var objectTypeName = declaredObject
            ?? (scope is TypedScope && objectType is not null ? NameHereAt(objectType, location, analysis) : null);
        return SynthesizeMemberCore(
            objectType, declaredObject, objectTypeName, parts[^1], location,
            scope, types, boundTypes, analysis, binders);
    }

    private BoundType? SynthesizeMemberCore(
        BoundType? objectType,
        string? declaredObject,
        string? objectTypeName,
        string memberName,
        SourceLocation location,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        if (memberName == "Length"
            && objectType is not null
            && analysis.ResolveBaseType(objectType)?.Base.Identity is
                BoundTypeIdentity.BuiltIn { Name: "String" or "Bytes" or "List" or "Map" })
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

        var signature = IntrinsicCallSignatures.Named(memberName)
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
                null, location, objectType, memberName, Array.Empty<AstNode>(), called: false,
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
    internal static IReadOnlyList<string>? SelfFieldPath(AstNode node, IReadOnlyDictionary<string, string> scope) =>
        scope.ContainsKey("self") ? null : SelfFieldReads.PathOf(node);

    /// <summary>The type of <paramref name="node"/>, the read of the field path <paramref name="path"/> by its name:
    /// the value a presence test narrows the read to, where one does, and otherwise the type the scope gives the
    /// field, and the members it reads off it.</summary>
    private BoundType? ReadSelfField(
        IReadOnlyList<string> path,
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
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
        IReadOnlyDictionary<string, TypeRef> types,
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
        QualifiedIdentifierExpr path,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis) =>
        BoundValuePath(path.Parts, types, boundTypes, analysis);

    private static BoundType? BoundValuePath(
        IReadOnlyList<string> parts,
        IReadOnlyDictionary<string, TypeRef> types,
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
        AstNode operand, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        BaseTypeOf(operand, scope, analysis)
        ?? (BoundTypeOf(operand, scope, analysis) is { } bound ? AggregateName(bound, analysis) : null);

    internal string? ArithmeticOperand(AstNode operand, BoundSite site, ModuleAnalysis analysis) =>
        AggregateOperand(operand, site, analysis) ?? BaseTypeOf(operand, site.Scope, analysis);

    internal (string? Left, string? Right) ArithmeticOperands(
        BinaryExpr node, BoundSite site, ModuleAnalysis analysis)
    {
        var (left, right) = OperandBaseTypes(node, site.Scope, analysis);
        return (AggregateOperand(node.Left, site, analysis) ?? left,
            AggregateOperand(node.Right, site, analysis) ?? right);
    }

    internal string? BoundBuiltInBase(AstNode node, BoundSite site, ModuleAnalysis analysis) =>
        BoundBuiltInBase(node, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders);

    internal string? BoundBuiltInBase(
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

    private string? AggregateOperand(AstNode operand, BoundSite site, ModuleAnalysis analysis) =>
        Read(operand, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders) is { } bound
            ? AggregateName(bound, analysis)
            : null;

    internal static string ScopeName(BoundType type) =>
        type.Identity is BoundTypeIdentity.BuiltIn { Name: var name }
        && !SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true)
            ? string.Empty
            : type.Name.Head;

    internal static string ScopeName(TypeRef type, ModuleAnalysis analysis) =>
        analysis.BindType(type) is { } bound ? ScopeName(bound) : type.Name;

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
        return CollectionIntrinsicBoundResult(
            node, node.Location, receiver, member.MemberName, arguments, called,
            scope, types, boundTypes, analysis, binders);
    }

    private BoundType? CollectionIntrinsicBoundResult(
        AstNode? callNode,
        SourceLocation location,
        BoundType? receiver,
        string memberName,
        IReadOnlyList<AstNode> arguments,
        bool called,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis,
        ISet<string>? binders)
    {
        var contract = IntrinsicCallSignatures.CollectionOperation(memberName);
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
            CollectionResultKind.LambdaList
                when resolved.Element is { } element
                     && contract.ResultArgumentIndex >= 0
                     && contract.ResultArgumentIndex < arguments.Count
                     && arguments[contract.ResultArgumentIndex] is LambdaExpr lambda
                     && LambdaBoundResult(lambda, element, scope, types, boundTypes, analysis, binders) is { } result =>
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
                     && arguments[contract.ResultArgumentIndex] is LambdaExpr selector
                     && LambdaBoundResult(selector, element, scope, types, boundTypes, analysis, binders) is { } selected
                     && SumWidth(selected, analysis) is { } width =>
                analysis.BuiltInType(width, location),
            CollectionResultKind.ElementOption when resolved.Element is { } element =>
                analysis.BuiltInType("Option", [element], location),
            _ => null,
        };
    }

    internal static string? SumWidth(BoundType selected, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(selected)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: var name }
        && ConversionLattice.IsNumeric(name)
            ? SumResult("+", name, name)
            : null;

    private BoundType? LambdaBoundResult(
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
        lambdaTypes.Remove(lambda.Parameter);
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

    internal BoundType? FoldAccumulator(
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
        outerTypes.Remove(outer.Parameter);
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

    internal (BoundType Accumulator, FoldCallbackBody Step)? FoldStep(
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
            || LiteralShapes.IsIntegerLiteralSeed(call.Arguments[contract.SeedArgumentIndex])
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
            callbackTypes.Remove(name);
            callbackBound[name] = type;
        }
        var callbackBinders = binders is null
            ? null
            : new HashSet<string>(binders, StringComparer.Ordinal) { outer.Parameter, inner.Parameter };
        return new FoldCallbackBody(inner.Body, callbackScope, callbackTypes, callbackBound, callbackBinders);
    }

    internal sealed record FoldCallbackBody(
        AstNode Body,
        IReadOnlyDictionary<string, string> Scope,
        IReadOnlyDictionary<string, TypeRef> Types,
        IReadOnlyDictionary<string, BoundType> BoundTypes,
        ISet<string>? Binders);

    public IReadOnlyList<BoundType?> CollectionLambdaParameterBoundTypes(
        CallExpr call,
        int argumentIndex,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        var member = ResolveMemberPath(call.Target, scope, types, boundTypes, analysis);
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

    internal BoundType? CollectionLambdaResult(
        LambdaExpr lambda,
        BoundType parameterType,
        BoundSite site,
        ModuleAnalysis analysis) =>
        LambdaBoundResult(
            lambda, parameterType, site.Scope, site.Types, site.BoundTypes,
            analysis, site.Binders);

    public MemberAccessExpr? ResolveMemberPath(
        AstNode node,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        if (node is MemberAccessExpr member) return member;
        if (node is not QualifiedIdentifierExpr { Parts.Count: >= 2 } path) return null;
        AstNode receiver = path.Parts.Count == 2
            ? new IdentifierExpr(path.Parts[0], path.Location)
            : path.Prefix(path.Parts.Count - 1);
        return Read(receiver, scope, types, boundTypes, analysis) is null
            ? null
            : new MemberAccessExpr(receiver, path.Parts[^1], path.Location)
            {
                End = path.End, MemberSpan = path.PartSpan(path.Parts.Count - 1),
            };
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
                    : SynthesizePath([.. parts.Take(count - 1)], location, typed.Names, typed.Types, typed.BoundTypes, analysis, typed.Binders);
                if (bound is not null) prefixName = NameHereAt(bound, location, analysis);
            }
            if (BytesMembers.NamesAByteString(prefixName, analysis))
                return Synthesised(zeroResult, analysis);
        }
        if (parts[count - 1] == "Text" && !ReadsDeclaredText(parts, count, location, scope, analysis))
            return Synthesised("String", analysis);
        if (!scope.TryGetValue(parts[0], out var cur))
        {
            IReadOnlyList<string> slice = count == parts.Count ? parts : [.. parts.Take(count)];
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
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (!TypingOf(analysis) && SelfFieldPath(node, scope) is { } selfField)
            return DeclaredSelfField(selfField, scope, analysis);
        switch (node)
        {
            case IdentifierExpr id:
                return scope.TryGetValue(id.Name, out var t) && t.Length > 0 ? t : null;
            case MemberAccessExpr { MemberName: "Text" } rendering
                when DeclaredName(rendering.Object, scope, analysis) is not { } renderedType
                     || ResolveMember(renderedType, "Text", analysis) is null:
                return Synthesised("String", analysis);
            case MemberAccessExpr or QualifiedIdentifierExpr
                when BytesMembers.AsMemberPath(node, scope) is { } bytesMember
                     && BytesMembers.Of(bytesMember.MemberName) is { Arity: 0 }
                     && BytesMembers.ScalarResultOf(bytesMember.MemberName) is { } zeroResult
                     && BytesMembers.NamesAByteString(TypeNameOf(bytesMember.Object, scope, analysis), analysis):
                return Synthesised(zeroResult, analysis);
            case MemberAccessExpr m:
            {
                var objType = DeclaredName(m.Object, scope, analysis);
                return objType is null ? null : ResolveMember(objType, m.MemberName, analysis);
            }
            case QualifiedIdentifierExpr q when q.Parts.Count >= 1:
                return DeclaredPathName(q.Parts, q.Parts.Count, q.Location, scope, analysis);
            case CallExpr { Target: QualifiedIdentifierExpr ctor } ctorCall
                when !scope.ContainsKey(ctor.Parts[0])
                     && IntrinsicConstructed(ctor.Parts, ctorCall.Arguments.Count, analysis)
                         is { } constructed:
                return constructed;
            case CallExpr { Target: QualifiedIdentifierExpr ct }
                when !scope.ContainsKey(ct.Parts[0]) && !IsMemberCallOnAPath(ct, scope, analysis):
            {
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
                return TemporalArithmetic.IsTemporalBase(operandBase) || IsGovernedNonNumeric(operandBase)
                    ? null
                    : Synthesised(NegatedBase(operandBase), analysis);
            }
            case BinaryExpr { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" or "&&" or "||" }:
            case UnaryExpr { Operator: "!" }:
                return Synthesised("Boolean", analysis);
            case CallExpr spelling when ScalarLiteralConstructors.Classify(spelling, analysis) is { } hit:
                return Synthesised(hit.TypeName, analysis);
            case CallExpr call
                when BytesMembers.AsMemberPath(call.Target, scope) is { } projection
                     && TemporalMembers.Of(
                         BaseTypeOf(projection.Object, scope, analysis),
                         projection.MemberName) is { } member
                     && member.Arity == call.Arguments.Count:
                return Synthesised(member.Result, analysis);
            case CallExpr bytesMemberCall
                when BytesMembers.AsMemberPath(bytesMemberCall.Target, scope) is { } bytesCall
                     && BytesMembers.Of(bytesCall.MemberName) is { } bytesMember
                     && bytesMember.Arity == bytesMemberCall.Arguments.Count
                     && BytesMembers.ScalarResultOf(bytesCall.MemberName) is { } bytesResult
                     && BytesMembers.NamesAByteString(TypeNameOf(bytesCall.Object, scope, analysis), analysis):
                return Synthesised(bytesResult, analysis);
            case CallExpr keyedCall
                when BytesMembers.AsMemberPath(keyedCall.Target, scope) is { } keyedMember
                     && KeyedResultName(keyedCall, keyedMember, scope, analysis) is { } keyedResult:
                return keyedResult;
            case CallExpr call:
                return call.Target is QualifiedIdentifierExpr
                    ? null
                    : analysis.CallReturnTypeName(call.Target);
            case ConstructExpr ctor:
                return analysis.AggregateEqualityFor(ctor.Type.Name) is not null
                       && !analysis.IsAmbiguousAggregate(ctor.Type.Name)
                    ? ctor.Type.Name
                    : null;
            case LiteralExpr lit:
                return Synthesised(LiteralShapes.DefaultLiteralTypeName(lit.Kind), analysis);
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
        if (analysis.Module.Imports.Any(import => ImportBindings.QualifiersOf(import).Contains(head)))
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

    private static string? VariantValueUnion(IReadOnlyList<string> parts, ModuleAnalysis analysis)
    {
        return VariantValueBoundType(parts, analysis, new SourceLocation(0, 0))?.Name.Head;
    }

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
            : [.. parts.Take(index), parts[index], parts[^1]];
        return VariantValueBoundType(qualified, analysis, location);
    }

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
            || WrittenOwners.PatternUnionOwner(value, analysis) is not { } owner
            || value is CallExpr { Target: QualifiedIdentifierExpr callee } && analysis.CallReturnTypeName(callee) is not null)
        {
            return null;
        }
        // A module prefix (`Right.Box.Full`) binds the owner in its module.
        return VariantValueBoundType(
            WrittenOwners.PatternOwnerPrefix(value, analysis) is { } prefix ? [.. prefix.Split('.'), owner, variant] : [owner, variant],
            analysis, value.Location);
    }

    private static BoundType? VariantValueBoundType(
        IReadOnlyList<string> parts,
        ModuleAnalysis analysis,
        SourceLocation location) =>
        WrittenVariantValueBoundType(parts, analysis, location)
        ?? (parts.Count >= 3 && parts[^2] == "Variants"
            && WrittenVariantValueBoundType([.. parts.Take(parts.Count - 2), parts[^1]], analysis, location) is { } held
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
        QualifiedIdentifierExpr target, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        target.Parts.Count >= 3
        && DeclaredPathName(target.Parts, target.Parts.Count - 1, target.Location, scope, analysis) is not null;

    private string? KeyedResultName(
        CallExpr call, MemberAccessExpr member, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (call.Arguments.Count == 0 && IntrinsicMemberCalls.ZeroArgument(member.MemberName))
            return DeclaredName(member, scope, analysis);
        if (BaseTypeOf(member.Object, scope, analysis) is not { } kind
            || analysis.BindTypeNamed(kind, call.Location) is not { } receiver)
            return null;
        return IntrinsicCallSignatures.KeyedResult(
                receiver, member.MemberName, call.Arguments.Count, call.Location, analysis)
            is { Identity: BoundTypeIdentity.BuiltIn { Name: var name }, TypeArguments.Count: 0 }
            ? Synthesised(name, analysis)
            : null;
    }

    public string? BaseTypeOf(
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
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

    internal BoundType? SubjectUnionTheNameMisses(
        AstNode subject, string? owner, IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types, IReadOnlyDictionary<string, BoundType>? boundTypes,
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

    private static IReadOnlyList<FieldDecl>? SubjectUnionPayload(
        AstNode pattern, string? variant, BoundType? subjectUnion, ModuleAnalysis? analysis) =>
        subjectUnion is null || variant is null || analysis is null || WrittenOwners.PatternOwnerSpelling(pattern, analysis) is not null
            ? null
            : analysis.VariantDomainOf(subjectUnion, analysis.VariantInjectionScope())?.PayloadOf(variant);

    internal string? TypeNameOf(
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        Tabled(node, scope, analysis, out var tabled)
            ? tabled is null ? DeclaredName(node, scope, analysis) : NameHere(tabled, node, analysis)
            : DeclaredName(node, scope, analysis)
              ?? (BoundTypeOf(node, scope, analysis) is { } bound ? NameHere(bound, node, analysis) : null);

    // A read of a field through `self` is read by the field's name, not from what typing recorded for it.
    private bool Tabled(
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis, out BoundType? type)
    {
        type = null;
        return !TypingOf(analysis) && SelfFieldPath(node, scope) is null && analysis.Facts.TryGetType(node, out type);
    }

    internal BoundType? BoundTypeOf(
        AstNode node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis) =>
        scope is TypedScope typed
            ? Read(node, typed.Names, typed.Types, typed.BoundTypes, analysis, typed.Binders)
            : null;

    internal static string? NameHere(BoundType type, AstNode node, ModuleAnalysis analysis) =>
        NameHereAt(type, node.Location, analysis);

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

    internal readonly record struct SiteTypes(
        IReadOnlyDictionary<string, TypeRef> Types,
        IReadOnlyDictionary<string, BoundType>? BoundTypes,
        ISet<string>? Binders)
    {
        public static SiteTypes Of(BoundSite site) => new(site.Types, site.BoundTypes, site.Binders);
    }

    private readonly record struct OptionPayload(
        LiteralExpr Literal,
        AstNode Payload,
        int Depth,
        BoundType Compared,
        BoundType Element,
        string ElementBase,
        bool Spells,
        bool OnLeft);

    internal (BoundType Element, string ElementBase)? SpelledOptionPayloadElement(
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

    internal (AstNode Payload, int Depth, string Compared, string Element, string ElementBase)?
        OptionPayloadConstant(
            BinaryExpr node,
            IReadOnlyDictionary<string, string> scope,
            SiteTypes site,
            ModuleAnalysis analysis) =>
        OptionPayloadLiteral(node, scope, site.Types, site.BoundTypes, analysis, site.Binders)
            is { } payload
        && payload.Literal.Kind != LiteralKind.String
            ? (payload.Payload, payload.Depth, payload.Compared.Name.Format(),
               payload.Element.Name.Head, payload.ElementBase)
            : null;

    private OptionPayload? OptionPayloadLiteral(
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

    private static (LiteralExpr Literal, AstNode Payload, int Depth)? SomePayload(AstNode node)
    {
        if (node is not SomeExpr some) return null;
        if (some.Value is SomeExpr)
            return SomePayload(some.Value) is { } inner
                ? (inner.Literal, inner.Payload, inner.Depth + 1)
                : null;
        var literal = LiteralShapes.AsNumericLiteral(some.Value)
            ?? AsStringLiteral(some.Value)
            ?? (some.Value switch
            {
                LiteralExpr { Kind: LiteralKind.HexByte } hex => hex,
                UnaryExpr { Operator: "-", Operand: LiteralExpr { Kind: LiteralKind.HexByte } hex } => hex,
                _ => null,
            });
        return literal is null ? null : (literal, some.Value, 1);
    }

    private static string OwnBase(LiteralExpr literal) => LiteralShapes.DefaultLiteralTypeName(literal.Kind) ?? "";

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

    private static bool SideHostsLiteral(AstNode side, LiteralExpr literal) =>
        ReferenceEquals(side, literal)
        || (side is UnaryExpr { Operator: "-", Operand: var inner }
            && ReferenceEquals(inner, literal));

    private ScalarLiteralOperands.TargetTypedLiteral? TargetTypedString(
        LiteralExpr literal, AstNode other,
        IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        var baseType = BaseTypeOf(other, scope, analysis);
        return baseType is not null && ScalarLiteralConstructors.Names.Contains(baseType)
            ? new ScalarLiteralOperands.TargetTypedLiteral(literal, baseType)
            : null;
    }

    private ScalarLiteralOperands.TargetTypedLiteral? TargetTypedNumeric(
        LiteralExpr literal, AstNode other,
        IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        var baseType = BaseTypeOf(other, scope, analysis);
        return baseType is not null && ConversionLattice.IsNumeric(baseType)
               && ConversionLattice.NumericJoin(OwnBase(literal), baseType) is { } common
            ? new ScalarLiteralOperands.TargetTypedLiteral(literal, common)
            : null;
    }

    public (string? Left, string? Right) OperandBaseTypes(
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

    public (string? Left, string? Right) OperandBaseTypes(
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
        if (declared is not null) return analysis.IsTypeParameter(declared) ? null : declared.Name;
        if (analysis.BindTypeNamed(objType) is { } owner
            && (analysis.MemberTypeOf(owner, member) ?? AliasValue(owner, member, analysis)) is { } held)
            return NameHereAt(held, held.Location, analysis);
        var component = TemporalMembers.Of(analysis.BaseTypeName(objType), member);
        return component is null ? null : Synthesised(component.Value.Result, analysis);
    }

    private static TypeRef? ResolveMemberTypeRef(
        string objType, string member, ModuleAnalysis analysis)
    {
        var parts = objType.Split('.');
        if (parts.Length >= 3 && parts[parts.Length - 2] == "Variants")
            return analysis.VariantNamedFieldTypeRef(
                parts[parts.Length - 3], parts[parts.Length - 1], member);
        return analysis.MemberDeclaredTypeRef(objType, member);
    }

    public AstNode PeelValueAccess(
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
                node = m.Object; // an alias's `.Value` reads its base value
            else
                break; // a real `.Value` field (or unresolvable) — keep it
        }
        return node;
    }

    public static string DescribeInput(AstNode input) => input switch
    {
        IdentifierExpr id => id.Name,
        LiteralExpr literal => Syntax.TrulicExpressionFormatter.Format(literal),
        QualifiedIdentifierExpr q => string.Join(".", q.Parts),
        MemberAccessExpr m => $"{DescribeInput(m.Object)}.{m.MemberName}",
        IndexExpr i => $"{DescribeInput(i.Collection)}[{Syntax.TrulicExpressionFormatter.Format(i.Index)}]",
        // A call result as written, with its arguments elided (#1110).
        CallExpr c => $"{DescribeInput(c.Target)}({(c.Arguments.Count == 0 ? "" : "…")})",
        IfExpr => "if (…)",
        MatchExpr => "match …",
        TableExpr => "table (…)",
        _ => "column",
    };

    public string? InferLetType(
        LetStatement let, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis)
    {
        if (let.TypeAnnotation is not null) return let.TypeAnnotation.Name;
        if (HoldsDivisionOrRounding(let.Value))
        {
            var sites = SitesUnder(
                let.Value, scope, new Dictionary<string, TypeRef>(StringComparer.Ordinal), null, analysis);
            return Synthesised(ArithmeticResult(let.Value, leaf => BaseTypeOf(
                leaf, sites.TryGetValue(leaf, out var site) ? site.Scope : scope, analysis)), analysis);
        }
        return DeclaredName(PeelValueAccess(let.Value, scope, analysis), scope, analysis);
    }

    /// <summary>The type <paramref name="let"/> gives its name: its annotation as written, or the type its value
    /// reads at.</summary>
    public ScopeType? InferLetScopeType(
        LetStatement let,
        IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types,
        IReadOnlyDictionary<string, BoundType>? boundTypes,
        ModuleAnalysis analysis)
    {
        if (let.TypeAnnotation is not null) return ScopeType.Of(let.TypeAnnotation);
        var inferred = HoldsDivisionOrRounding(let.Value)
            ? ArithmeticResult(let.Value, BuiltInBaseOfParts(let.Value, scope, types, boundTypes, analysis, null))
                is { } builtIn
                ? analysis.BuiltInType(builtIn, let.Value.Location)
                : null
            : Read(PeelValueAccess(let.Value, scope, analysis), scope, types, boundTypes, analysis);
        return inferred is null ? null : ScopeType.Of(inferred);
    }

    internal Func<AstNode, string?> BuiltInBaseOfParts(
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
        var sites = SitesUnder(value, scope, types, boundTypes, analysis);
        return part => sites.TryGetValue(part, out var site) ? BoundBuiltInBase(part, site, analysis) : Outer(part);
    }

    private static bool BindsInArms(AstNode node) =>
        node is MatchExpr or TableExpr || AstWalk.Children(node).Any(BindsInArms);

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
        RejectionHandling? handled, MatchArm arm, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis,
        string? subjectOwner, ScopeType? subjectType, BoundType? subjectUnion = null)
    {
        if (handled is not { } handling)
            return ExtendWithArmBindings(arm.Pattern, scope, analysis, subjectOwner, subjectType, subjectUnion);
        var armScope = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var kv in scope) armScope[kv.Key] = kv.Value;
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
        RejectionHandling? handled, MatchArm arm, ScopeType? subjectType, string? subjectOwner, ModuleAnalysis? analysis,
        BoundType? subjectUnion = null)
    {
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

    public static IEnumerable<string> ArmBoundNames(MatchExpr match, MatchArm arm) =>
        ArmBoundNames(arm.Pattern);

    public static IEnumerable<IdentifierExpr> ArmBindingIdentifiers(MatchExpr match, MatchArm arm) =>
        ArmBindingIdentifiers(arm.Pattern);

    public static Dictionary<string, string> ExtendWithArmBindings(
        AstNode pattern, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis,
        string? subjectOwner = null, ScopeType? subjectType = null, BoundType? subjectUnion = null)
    {
        var armScope = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var kv in scope) armScope[kv.Key] = kv.Value;
        var variant = MatchArmSubsumption.VariantName(pattern);
        var byType = new Dictionary<string, ScopeType>(System.StringComparer.Ordinal);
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

        void Bind(string name, string? declaredType)
        {
            if (name == "_") return;
            if (declaredType is null && byType.TryGetValue(name, out var typed))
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
        AstNode pattern, ScopeType? subjectType,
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
                    foreach (var inner in ArmBindingTypes(binding.Case, subjectType, subjectOwner, analysis, subjectUnion))
                        yield return inner;
                    if (binding.Case is IdentifierExpr { Name: "_" } or SomeExpr or NoneExpr
                        or ConstructExpr { Bare: true })
                        yield return (binding.Name.Name, subjectType);
                    yield break;
                case SomeExpr some when SpelledArguments(subjectType, "Option", 1) is [var held]:
                    foreach (var inner in ArmBindingTypes(some.Value, held, held.Head, analysis))
                        yield return inner;
                    yield break;
                case CallExpr call when SpelledArguments(subjectType, "Result", 2) is [var ok, var error]:
                {
                    var resultVariant = MatchArmSubsumption.VariantName(call);
                    var payload = resultVariant switch
                    {
                        "Ok" => ok,
                        "Error" => error,
                        _ => null,
                    };
                    if (payload is not null && call.Arguments.Count == 1)
                    {
                        foreach (var inner in ArmBindingTypes(call.Arguments[0], payload, payload.Head, analysis))
                            yield return inner;
                    }
                    yield break;
                }
            }
        }

        var variant = MatchArmSubsumption.VariantName(pattern);
        var spelledOwner = WrittenOwners.PatternOwnerSpelling(pattern, analysis);
        if (spelledOwner is null && subjectUnion is not null)
        {
            if (SubjectUnionPayload(pattern, variant, subjectUnion, analysis) is not { } payload) yield break;
            foreach (var position in ArmBindingPositions(pattern))
            {
                if (position.Name == "_") continue;
                var field = position.Field is not null
                    ? payload.FirstOrDefault(f => string.Equals(f.Name, position.Field, System.StringComparison.Ordinal))
                    : position.Positional >= 0 && position.Positional < payload.Count ? payload[position.Positional] : null;
                if (field is not null) yield return (position.Name, ScopeType.Of(field.Type));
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
            if (type is not null) yield return (position.Name, ScopeType.Of(type));
        }
    }

    /// <summary>The type arguments of <paramref name="type"/> when it is spelled <paramref name="head"/> with
    /// <paramref name="arity"/> of them, each as the scope holds it; otherwise null.</summary>
    private static ScopeType[]? SpelledArguments(ScopeType type, string head, int arity) => type switch
    {
        ScopeType.Written { Type: var written }
            when written.Name == head && written.TypeArgs.Count == arity =>
            [.. written.TypeArgs.Select(ScopeType.Of)],
        ScopeType.Bound { Type: var bound }
            when bound.Name.Head == head && bound.Name.Arguments.Count == arity && bound.TypeArguments.Count == arity =>
            [.. bound.TypeArguments.Select(ScopeType.Of)],
        _ => null,
    };

    public readonly record struct ArmBindingPosition(string Name, int Positional, string? Field);

    public static IEnumerable<ArmBindingPosition> ArmBindingPositions(AstNode pattern)
    {
        switch (pattern)
        {
            case BindingPattern binding:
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

    public static IEnumerable<string> ArmBoundNames(AstNode pattern) =>
        PatternSyntax.BoundNames(pattern);

    public static IEnumerable<IdentifierExpr> ArmBindingIdentifiers(AstNode pattern) =>
        PatternSyntax.BindingIdentifiers(pattern);

    public static bool IsValueName(string name) => PatternSyntax.IsValueName(name);

    public static bool IsBinder(AstNode pattern) => PatternSyntax.IsBinder(pattern);

    public static AstNode CaseOf(AstNode pattern) => PatternSyntax.CaseOf(pattern);

    public static IdentifierExpr? TopBinder(AstNode pattern) => PatternSyntax.TopBinder(pattern);
}
