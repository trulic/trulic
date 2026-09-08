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
}
