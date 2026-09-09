using Trulic.Compiler.Ast;
using Policy = Trulic.Compiler.Analysis.IntrinsicCallPolicy;

namespace Trulic.Compiler.Analysis;

internal enum IntrinsicReceiverKind
{
    Exact,
    List,
    NestedList,
    Map,
}

internal enum IntrinsicArgumentKind
{
    Exact,
    MapKey,
}

internal enum IntrinsicResultKind
{
    Exact,
    Receiver,
    OptionOfElement,
    ListOfNestedElement,
}

internal enum IntrinsicMutationKind
{
    ReplaceMember,
    ReplaceWithReceiver,
    ReplaceWithHead,
    ReverseResult,
}

internal enum CollectionReceiverKind
{
    List,
    Map,
    String,
    ListOrMap,
}

internal enum CollectionCallbackKind
{
    None,
    Element,
    Fold,
    Reduce,
}

internal enum CollectionResultKind
{
    Receiver,
    LambdaList,
    StringList,
    MapKeys,
    MapValues,
    FoldSeed,
    ReduceElement,
    Boolean,
}

internal sealed record CollectionOperationContract(
    string Name,
    CollectionReceiverKind ReceiverKind,
    int Arity,
    CollectionCallbackKind CallbackKind,
    int CallbackArgumentIndex,
    int SeedArgumentIndex,
    CollectionResultKind ResultKind,
    int ResultArgumentIndex,
    bool AllowsProperty);

internal sealed record ResolvedCollectionReceiver(
    TypeRef Declared,
    TypeRef Base,
    TypeRef? Element = null,
    TypeRef? MapKey = null,
    TypeRef? MapValue = null);

internal sealed record ResolvedBoundCollectionReceiver(
    BoundType Declared,
    BoundType Base,
    int AliasHops,
    BoundType? Element = null,
    BoundType? MapKey = null,
    BoundType? MapValue = null);

internal sealed record IntrinsicArgument(IntrinsicArgumentKind Kind, string? Type = null);

internal sealed record IntrinsicCallSignature(
    string Name,
    IntrinsicReceiverKind ReceiverKind,
    string ReceiverType,
    IReadOnlyList<IntrinsicArgument> Arguments,
    IntrinsicResultKind ResultKind,
    string? ResultType,
    bool AllowsProperty,
    bool RequiresDeclaredEquality,
    IntrinsicMutationKind MutationKind,
    string? MutationMember)
{
    public int Arity => Arguments.Count;
}

internal sealed record ResolvedIntrinsicReceiver(
    TypeRef Declared,
    TypeRef Base,
    int AliasHops,
    TypeRef? Element = null,
    TypeRef? NestedElement = null,
    int ElementAliasHops = 0,
    TypeRef? MapKey = null,
    TypeRef? MapValue = null);

internal sealed record ResolvedBoundIntrinsicReceiver(
    BoundType Declared,
    BoundType Base,
    int AliasHops,
    BoundType? Element = null,
    BoundType? NestedElement = null,
    int ElementAliasHops = 0,
    BoundType? MapKey = null,
    BoundType? MapValue = null);

internal static class IntrinsicCallSignatures
{
    public static IReadOnlyList<IntrinsicCallSignature> Named(string name) =>
        Policy.IntrinsicCallPolicyFunctions.Lookup(name) is Policy.SignatureLookup.Variants.Found found
            ? [FromPolicy(name, found.Value)]
            : [];

    public static IReadOnlyList<IntrinsicCallSignature> ForReceiver(
        TypeRef receiver, ModuleAnalysis analysis) =>
        IntrinsicMemberCalls.All
            .SelectMany(Named)
            .Where(signature => ResolveReceiver(signature, receiver, analysis) is not null)
            .ToList();

    public static IReadOnlyList<IntrinsicCallSignature> ForReceiver(
        BoundType receiver, ModuleAnalysis analysis) =>
        IntrinsicMemberCalls.All
            .SelectMany(Named)
            .Where(signature => ResolveReceiver(signature, receiver, analysis) is not null)
            .ToList();

    public static BoundType? ResultOf(
        IntrinsicCallSignature signature,
        ResolvedBoundIntrinsicReceiver? receiver,
        SourceLocation location,
        ModuleAnalysis analysis)
    {
        if (receiver is null) return null;
        return signature.ResultKind switch
        {
            IntrinsicResultKind.Exact => analysis.BuiltInType(signature.ResultType!, location),
            IntrinsicResultKind.Receiver => analysis.Relocate(receiver.Base, location),
            IntrinsicResultKind.OptionOfElement when receiver.Element is { } element =>
                analysis.BuiltInType("Option", [element], location),
            IntrinsicResultKind.ListOfNestedElement when receiver.NestedElement is { } element =>
                analysis.BuiltInType("List", [element], location),
            _ => null,
        };
    }

    public static ResolvedBoundIntrinsicReceiver? ResolveReceiver(
        IntrinsicCallSignature signature,
        BoundType receiver,
        ModuleAnalysis analysis)
    {
        var resolved = analysis.ResolveBaseType(receiver);
        if (resolved is null) return null;
        var baseReceiver = resolved.Base;
        return signature.ReceiverKind switch
        {
            IntrinsicReceiverKind.Exact
                when baseReceiver.Identity is BoundTypeIdentity.BuiltIn exact
                     && string.Equals(exact.Name, signature.ReceiverType, StringComparison.Ordinal) =>
                new ResolvedBoundIntrinsicReceiver(receiver, baseReceiver, resolved.AliasHops),
            IntrinsicReceiverKind.List when BuiltInArguments(baseReceiver, "List", 1) is { } list =>
                new ResolvedBoundIntrinsicReceiver(
                    receiver, baseReceiver, resolved.AliasHops, list[0]),
            IntrinsicReceiverKind.NestedList
                when BuiltInArguments(baseReceiver, "List", 1) is { } outer
                     && analysis.ResolveBaseType(outer[0]) is { Base: var innerBase } inner
                     && BuiltInArguments(innerBase, "List", 1) is { } nested =>
                new ResolvedBoundIntrinsicReceiver(
                    receiver, baseReceiver, resolved.AliasHops,
                    outer[0], nested[0], inner.AliasHops),
            IntrinsicReceiverKind.Map when BuiltInArguments(baseReceiver, "Map", 2) is { } map =>
                new ResolvedBoundIntrinsicReceiver(
                    receiver, baseReceiver, resolved.AliasHops,
                    MapKey: map[0], MapValue: map[1]),
            _ => null,
        };
    }

    public static IReadOnlyList<BoundType?> ArgumentSlots(
        IntrinsicCallSignature signature,
        ResolvedBoundIntrinsicReceiver? receiver,
        ModuleAnalysis analysis) =>
        signature.Arguments.Select(argument => argument.Kind switch
        {
            IntrinsicArgumentKind.Exact => analysis.BuiltInType(argument.Type!, new SourceLocation(0, 0)),
            IntrinsicArgumentKind.MapKey => receiver?.MapKey,
            _ => null,
        }).ToList();

    private static IReadOnlyList<BoundType>? BuiltInArguments(
        BoundType type, string name, int arity) =>
        type.Identity is BoundTypeIdentity.BuiltIn builtIn
        && string.Equals(builtIn.Name, name, StringComparison.Ordinal)
        && type.TypeArguments.Count == arity
            ? type.TypeArguments
            : null;

    public static CollectionOperationContract? CollectionOperation(string name) =>
        Policy.IntrinsicCallPolicyFunctions.CollectionOperationOf(name) is
            Policy.CollectionOperationLookup.Variants.Found found
                ? CollectionOperationFromPolicy(name, found.Value)
                : null;

    public static TypeRef? ResultOf(
        IntrinsicCallSignature signature,
        ResolvedIntrinsicReceiver? receiver,
        SourceLocation location)
    {
        if (receiver is null) return null;

        return signature.ResultKind switch
        {
            IntrinsicResultKind.Exact => TypeRef.Simple(signature.ResultType!, location),
            IntrinsicResultKind.Receiver => receiver.Base with { Location = location },
            IntrinsicResultKind.OptionOfElement when receiver.Element is { } element =>
                new TypeRef("Option", [element], location),
            IntrinsicResultKind.ListOfNestedElement when receiver.NestedElement is { } element =>
                new TypeRef("List", [element], location),
            _ => null,
        };
    }

    public static ResolvedIntrinsicReceiver? ResolveReceiver(
        IntrinsicCallSignature signature,
        TypeRef receiver,
        ModuleAnalysis analysis)
    {
        var resolved = analysis.ResolveBaseTypeRefWithDepth(receiver);
        if (resolved is null) return null;
        return ResolveReceiver(
            signature,
            receiver,
            _ => resolved.Value,
            type => analysis.ResolveBaseTypeRefWithDepth(type));
    }

    public static ResolvedIntrinsicReceiver? ResolveLiteralReceiver(
        IntrinsicCallSignature signature, AstNode receiver)
    {
        if (receiver is not LiteralExpr { Kind: LiteralKind.String }
            || signature.ReceiverKind != IntrinsicReceiverKind.Exact
            || signature.ReceiverType != "String")
        {
            return null;
        }
        var type = TypeRef.Simple("String", receiver.Location);
        return new ResolvedIntrinsicReceiver(type, type, 0);
    }

    public static ResolvedCollectionReceiver? ResolveCollectionReceiver(
        CollectionOperationContract contract,
        TypeRef receiver,
        ModuleAnalysis analysis)
    {
        var resolved = analysis.ResolveBaseTypeRef(receiver);
        if (resolved is null) return null;
        var element = ListElement(resolved);
        var map = MapParts(resolved);
        var matches = contract.ReceiverKind switch
        {
            CollectionReceiverKind.List => element is not null,
            CollectionReceiverKind.Map => map is not null,
            CollectionReceiverKind.String => resolved.Name == "String" && resolved.TypeArgs.Count == 0,
            CollectionReceiverKind.ListOrMap => element is not null || map is not null,
            _ => false,
        };
        return matches
            ? new ResolvedCollectionReceiver(receiver, resolved, element,
                map?.Key, map?.Value)
            : null;
    }

    public static ResolvedBoundCollectionReceiver? ResolveCollectionReceiver(
        CollectionOperationContract contract,
        BoundType receiver,
        ModuleAnalysis analysis)
    {
        var resolved = analysis.ResolveBaseType(receiver);
        if (resolved is null) return null;
        var list = BuiltInArguments(resolved.Base, "List", 1);
        var map = BuiltInArguments(resolved.Base, "Map", 2);
        var matches = contract.ReceiverKind switch
        {
            CollectionReceiverKind.List => list is not null,
            CollectionReceiverKind.Map => map is not null,
            CollectionReceiverKind.String => BuiltInArguments(resolved.Base, "String", 0) is not null,
            CollectionReceiverKind.ListOrMap => list is not null || map is not null,
            _ => false,
        };
        return matches
            ? new ResolvedBoundCollectionReceiver(
                receiver, resolved.Base, resolved.AliasHops,
                list?[0], map?[0], map?[1])
            : null;
    }

    public static ResolvedIntrinsicReceiver? ResolveReceiver(
        IntrinsicCallSignature signature,
        TypeRef receiver,
        Func<TypeRef, TypeRef?> resolveBase)
    {
        ResolvedTypeRef? Resolve(TypeRef type) =>
            resolveBase(type) is { } resolved ? new ResolvedTypeRef(resolved, 0) : null;
        return ResolveReceiver(signature, receiver, Resolve, Resolve);
    }

    private static ResolvedIntrinsicReceiver? ResolveReceiver(
        IntrinsicCallSignature signature,
        TypeRef receiver,
        Func<TypeRef, ResolvedTypeRef?> resolveReceiver,
        Func<TypeRef, ResolvedTypeRef?> resolveNested)
    {
        var resolved = resolveReceiver(receiver);
        if (resolved is null) return null;
        var baseReceiver = resolved.Value.Base;
        return signature.ReceiverKind switch
        {
        IntrinsicReceiverKind.Exact =>
                string.Equals(baseReceiver.Name, signature.ReceiverType, StringComparison.Ordinal)
                    ? new ResolvedIntrinsicReceiver(receiver, baseReceiver, resolved.Value.AliasHops)
                    : null,
            IntrinsicReceiverKind.List when ListElement(baseReceiver) is { } element =>
                new ResolvedIntrinsicReceiver(receiver, baseReceiver, resolved.Value.AliasHops, element),
            IntrinsicReceiverKind.NestedList when ListElement(baseReceiver) is { } inner
                && resolveNested(inner) is { } innerResolved
                && ListElement(innerResolved.Base) is { } nestedElement =>
                new ResolvedIntrinsicReceiver(receiver, baseReceiver, resolved.Value.AliasHops,
                    inner, nestedElement, innerResolved.AliasHops),
            IntrinsicReceiverKind.Map when MapParts(baseReceiver) is { } map =>
                new ResolvedIntrinsicReceiver(receiver, baseReceiver, resolved.Value.AliasHops,
                    MapKey: map.Key, MapValue: map.Value),
            _ => null,
        };
    }

    public static TypeRef? ListElement(TypeRef type) =>
        type.Name == "List" && type.TypeArgs.Count == 1 ? type.TypeArgs[0] : null;

    public static (TypeRef Key, TypeRef Value)? MapParts(TypeRef type) =>
        type.Name == "Map" && type.TypeArgs.Count == 2 ? (type.TypeArgs[0], type.TypeArgs[1]) : null;

    public static IReadOnlyList<TypeRef?> ArgumentSlots(
        IntrinsicCallSignature signature, ResolvedIntrinsicReceiver? receiver) =>
        signature.Arguments.Select(argument => argument.Kind switch
        {
            IntrinsicArgumentKind.Exact => TypeRef.Simple(argument.Type!),
            IntrinsicArgumentKind.MapKey => receiver?.MapKey,
            _ => null,
        }).ToList();

    private static IntrinsicCallSignature FromPolicy(string name, Policy.IntrinsicSignature policy)
    {
        var (receiverKind, receiverType) = policy.Receiver switch
        {
            Policy.ReceiverContract.Variants.Exact exact => (IntrinsicReceiverKind.Exact, exact.TypeName),
            Policy.ReceiverContract.Variants.ListReceiver => (IntrinsicReceiverKind.List, "List<T>"),
            Policy.ReceiverContract.Variants.NestedListReceiver => (IntrinsicReceiverKind.NestedList, "List<List<T>>"),
            Policy.ReceiverContract.Variants.MapReceiver => (IntrinsicReceiverKind.Map, "Map<K, V>"),
            _ => throw new InvalidOperationException("Unknown intrinsic receiver contract."),
        };
        var arguments = policy.Arguments.Select(argument => argument switch
        {
            Policy.ArgumentContract.Variants.Exact exact => new IntrinsicArgument(IntrinsicArgumentKind.Exact, exact.TypeName),
            Policy.ArgumentContract.Variants.MapKey => new IntrinsicArgument(IntrinsicArgumentKind.MapKey),
            _ => throw new InvalidOperationException("Unknown intrinsic argument contract."),
        }).ToList();
        var (resultKind, resultType) = policy.Returns switch
        {
            Policy.ResultContract.Variants.Exact exact => (IntrinsicResultKind.Exact, exact.TypeName),
            Policy.ResultContract.Variants.ReceiverResult => (IntrinsicResultKind.Receiver, (string?)null),
            Policy.ResultContract.Variants.OptionOfElement => (IntrinsicResultKind.OptionOfElement, (string?)null),
            Policy.ResultContract.Variants.ListOfNestedElement => (IntrinsicResultKind.ListOfNestedElement, (string?)null),
            _ => throw new InvalidOperationException("Unknown intrinsic result contract."),
        };
        var (mutationKind, mutationMember) = policy.Mutation switch
        {
            Policy.MutationContract.Variants.ReplaceMember replace =>
                (IntrinsicMutationKind.ReplaceMember, replace.Name),
            Policy.MutationContract.Variants.ReplaceWithReceiver =>
                (IntrinsicMutationKind.ReplaceWithReceiver, (string?)null),
            Policy.MutationContract.Variants.ReplaceWithHead =>
                (IntrinsicMutationKind.ReplaceWithHead, (string?)null),
            Policy.MutationContract.Variants.ReverseResult =>
                (IntrinsicMutationKind.ReverseResult, (string?)null),
            _ => throw new InvalidOperationException("Unknown intrinsic mutation contract."),
        };
        return new IntrinsicCallSignature(
            name,
            receiverKind,
            receiverType,
            arguments,
            resultKind,
            resultType,
            policy.AllowsProperty,
            policy.RequiresDeclaredEquality,
            mutationKind,
            mutationMember);
    }

    private static CollectionOperationContract CollectionOperationFromPolicy(
        string name, Policy.CollectionOperationContract policy)
    {
        var receiver = policy.Receiver switch
        {
            Policy.CollectionReceiverContract.Variants.ListReceiver => CollectionReceiverKind.List,
            Policy.CollectionReceiverContract.Variants.MapReceiver => CollectionReceiverKind.Map,
            Policy.CollectionReceiverContract.Variants.StringReceiver => CollectionReceiverKind.String,
            Policy.CollectionReceiverContract.Variants.ListOrMapReceiver => CollectionReceiverKind.ListOrMap,
            _ => throw new InvalidOperationException("Unknown collection receiver contract."),
        };
        var (callback, callbackIndex, seedIndex) = policy.Callback switch
        {
            Policy.CallbackContract.Variants.NoCallback =>
                (CollectionCallbackKind.None, -1, -1),
            Policy.CallbackContract.Variants.Element element =>
                (CollectionCallbackKind.Element, checked((int)element.ArgumentIndex), -1),
            Policy.CallbackContract.Variants.Fold fold =>
                (CollectionCallbackKind.Fold, checked((int)fold.ArgumentIndex), checked((int)fold.SeedIndex)),
            Policy.CallbackContract.Variants.Reduce reduce =>
                (CollectionCallbackKind.Reduce, checked((int)reduce.ArgumentIndex), -1),
            _ => throw new InvalidOperationException("Unknown collection callback contract."),
        };
        var (result, resultIndex) = policy.Returns switch
        {
            Policy.CollectionResultContract.Variants.ReceiverResult =>
                (CollectionResultKind.Receiver, -1),
            Policy.CollectionResultContract.Variants.LambdaList list =>
                (CollectionResultKind.LambdaList, checked((int)list.ArgumentIndex)),
            Policy.CollectionResultContract.Variants.StringList =>
                (CollectionResultKind.StringList, -1),
            Policy.CollectionResultContract.Variants.MapKeys =>
                (CollectionResultKind.MapKeys, -1),
            Policy.CollectionResultContract.Variants.MapValues =>
                (CollectionResultKind.MapValues, -1),
            Policy.CollectionResultContract.Variants.FoldSeed fold =>
                (CollectionResultKind.FoldSeed, checked((int)fold.ArgumentIndex)),
            Policy.CollectionResultContract.Variants.ReduceElement =>
                (CollectionResultKind.ReduceElement, -1),
            Policy.CollectionResultContract.Variants.BooleanResult =>
                (CollectionResultKind.Boolean, -1),
            _ => throw new InvalidOperationException("Unknown collection result contract."),
        };
        return new CollectionOperationContract(
            name, receiver, checked((int)policy.Arity), callback, callbackIndex,
            seedIndex, result, resultIndex, policy.AllowsProperty);
    }
}
