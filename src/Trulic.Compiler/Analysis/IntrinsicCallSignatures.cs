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

internal static class IntrinsicCallSignatures
{
    public static IReadOnlyList<IntrinsicCallSignature> Named(string name) =>
        Policy.IntrinsicCallPolicyFunctions.Lookup(name) is Policy.SignatureLookup.Variants.Found found
            ? [FromPolicy(name, found.Value)]
            : [];

    public static TypeRef? ResultOf(
        IntrinsicCallSignature signature,
        TypeRef? receiver,
        SourceLocation location)
    {
        if (receiver is null) return null;

        return signature.ResultKind switch
        {
            IntrinsicResultKind.Exact => TypeRef.Simple(signature.ResultType!, location),
            IntrinsicResultKind.Receiver => receiver with { Location = location },
            IntrinsicResultKind.OptionOfElement when ListElement(receiver) is { } element =>
                new TypeRef("Option", [element], location),
            IntrinsicResultKind.ListOfNestedElement when ListElement(receiver) is { } inner
                && ListElement(inner) is { } element => new TypeRef("List", [element], location),
            _ => null,
        };
    }

    public static bool ReceiverMatches(
        IntrinsicCallSignature signature,
        TypeRef receiver,
        ModuleAnalysis analysis)
    {
        receiver = analysis.ResolveBaseTypeRef(receiver) ?? receiver;
        return signature.ReceiverKind switch
        {
        IntrinsicReceiverKind.Exact =>
            string.Equals(analysis.ResolveBaseTypeName(receiver.Name), signature.ReceiverType, StringComparison.Ordinal),
        IntrinsicReceiverKind.List => ListElement(receiver) is not null,
        IntrinsicReceiverKind.NestedList => ListElement(receiver) is { } inner && ListElement(inner) is not null,
        IntrinsicReceiverKind.Map => MapParts(receiver) is not null,
        _ => false,
        };
    }

    public static TypeRef? ListElement(TypeRef type) =>
        type.Name == "List" && type.TypeArgs.Count == 1 ? type.TypeArgs[0] : null;

    public static (TypeRef Key, TypeRef Value)? MapParts(TypeRef type) =>
        type.Name == "Map" && type.TypeArgs.Count == 2 ? (type.TypeArgs[0], type.TypeArgs[1]) : null;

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
