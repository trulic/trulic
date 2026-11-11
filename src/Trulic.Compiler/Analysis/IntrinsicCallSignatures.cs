using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Policy = Trulic.Compiler.Analysis.IntrinsicCallPolicy;

namespace Trulic.Compiler.Analysis;

internal enum IntrinsicReceiverKind
{
    Numeric,
    Exact,
    List,
    StringList,
    NestedList,
    Map,
}

internal enum IntrinsicArgumentKind
{
    Exact,
    MapKey,
    MapValue,
    Element,
}

internal enum IntrinsicResultKind
{
    Exact,
    Receiver,
    OptionOfElement,
    OptionOfMapValue,
    ListOfNestedElement,
}

internal enum IntrinsicMutationKind
{
    ReplaceMember,
    ReplaceWithReceiver,
    ReplaceWithHead,
    ReverseResult,
    ReverseReceiver,
    ReplaceWithEquality,
}

internal enum CollectionReceiverKind
{
    List,
    Map,
    String,
    ListOrMap,
    ListOrString,
    Sequence,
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
    Walk,
    LambdaList,
    StringList,
    MapKeys,
    MapValues,
    FoldSeed,
    ReduceElement,
    Boolean,
    Integer,
    NumericSelector,
    ElementOption,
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
    public static bool IsCollatedSort(string name, int arity) =>
        Policy.IntrinsicCallPolicyFunctions.IsCollatedSort(name, arity);

    public static bool Accepts(CollectionOperationContract contract, int arity) =>
        contract.Arity == arity || IsCollatedSort(contract.Name, arity);
    public static IReadOnlyList<IntrinsicCallSignature> Named(string name) =>
        Policy.IntrinsicCallPolicyFunctions.Lookup(name) is Policy.SignatureLookup.Variants.Found found
            ? [FromPolicy(name, found.Value)]
            : [];

    public static IReadOnlyList<IntrinsicCallSignature> ForReceiver(
        BoundType receiver, ModuleAnalysis analysis) =>
        IntrinsicMemberCalls.All
            .SelectMany(Named)
            .Where(signature => ResolveReceiver(signature, receiver, analysis) is { } resolved
                                && (!signature.RequiresDeclaredEquality
                                    || resolved.Element is { } element
                                    && analysis.HasDeclaredEquality(element)))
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
            IntrinsicResultKind.OptionOfMapValue when receiver.MapValue is { } value =>
                analysis.BuiltInType("Option", [value], location),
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
            IntrinsicReceiverKind.Numeric
                when baseReceiver.Identity is BoundTypeIdentity.BuiltIn numeric
                     && Binding.ConversionLattice.IsNumeric(numeric.Name) =>
                new ResolvedBoundIntrinsicReceiver(receiver, baseReceiver, resolved.AliasHops),
            IntrinsicReceiverKind.Exact
                when baseReceiver.Identity is BoundTypeIdentity.BuiltIn exact
                     && string.Equals(exact.Name, signature.ReceiverType, StringComparison.Ordinal) =>
                new ResolvedBoundIntrinsicReceiver(receiver, baseReceiver, resolved.AliasHops),
            IntrinsicReceiverKind.List when BuiltInArguments(baseReceiver, "List", 1) is { } list =>
                new ResolvedBoundIntrinsicReceiver(
                    receiver, baseReceiver, resolved.AliasHops, list[0]),
            IntrinsicReceiverKind.StringList
                when BuiltInArguments(baseReceiver, "List", 1) is { } texts
                     && analysis.ResolveBaseType(texts[0]) is
                         { Base.Identity: BoundTypeIdentity.BuiltIn { Name: "String" } } text =>
                new ResolvedBoundIntrinsicReceiver(
                    receiver, baseReceiver, resolved.AliasHops, texts[0],
                    ElementAliasHops: text.AliasHops),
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
        signature.Arguments.Select(argument => ArgumentSlot(
            argument, receiver?.Element, receiver?.MapKey, receiver?.MapValue,
            analysis, new SourceLocation(0, 0))).ToList();

    /// <summary>
    /// Whether a constant argument takes the type of its slot (§3): an integer
    /// literal at a <c>Decimal</c> element, or a string literal at a slot of a
    /// scalar that a string literal spells (§3.1, #1115). The shape rule is
    /// <see cref="NumericNarrowingAnalyzer.ConstantSpellsSlot"/>'s, the same
    /// rule a <c>let</c> reads. A string literal must also name a value of the
    /// slot's scalar (<see cref="ScalarLiteralTextRules.Check"/>). The answer
    /// is the one for TRULIC2132 and for the lowering.
    /// </summary>
    public static bool ConstantSpellsSlot(AstNode argument, BoundType slot, ModuleAnalysis analysis) =>
        SpelledScalar(argument, slot, analysis) is not null
        && LiteralTextRefusal(argument, slot, analysis, "the slot") is null;

    /// <summary>
    /// The built-in scalar a constant argument spells at its slot, or null
    /// when the shape does not spell the slot.
    /// </summary>
    private static string? SpelledScalar(AstNode argument, BoundType slot, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(slot)?.Base is { Identity: BoundTypeIdentity.BuiltIn slotBase }
        && NumericNarrowingAnalyzer.ConstantSpellsSlot(argument, slotBase.Name)
            ? slotBase.Name
            : null;

    /// <summary>
    /// The refusal for a string literal whose shape spells the slot and whose
    /// text names no value of it, such as <c>"P1M"</c> at a <c>Duration</c>
    /// slot. Null for every other argument.
    /// </summary>
    public static Diagnostic? LiteralTextRefusal(
        AstNode argument, BoundType slot, ModuleAnalysis analysis, string position) =>
        argument is LiteralExpr { Kind: LiteralKind.String } literal
        && SpelledScalar(argument, slot, analysis) is { } scalar
            ? ScalarLiteralTextRules.Check(scalar, literal.RawValue, position, literal.Location)
            : null;

    /// <summary>
    /// The scalar a string-literal argument lowers to, or null when the
    /// lowering keeps the literal a <c>String</c>. The emitter parses the
    /// literal there, as it does at a <c>let</c>.
    /// </summary>
    public static string? StringLiteralScalarAt(AstNode argument, BoundType slot, ModuleAnalysis analysis) =>
        argument is LiteralExpr { Kind: LiteralKind.String }
        && ConstantSpellsSlot(argument, slot, analysis)
        && SpelledScalar(argument, slot, analysis) is { } scalar
        && !string.Equals(scalar, "String", StringComparison.Ordinal)
            ? scalar
            : null;

    /// <summary>
    /// The type an argument slot takes on a receiver whose element, key and
    /// value are given: the one answer for the lowering and for TRULIC2132.
    /// Null when the receiver does not give the type the slot reads.
    /// </summary>
    public static BoundType? ArgumentSlot(
        IntrinsicArgument argument,
        BoundType? element,
        BoundType? mapKey,
        BoundType? mapValue,
        ModuleAnalysis analysis,
        SourceLocation location) => argument.Kind switch
        {
            IntrinsicArgumentKind.Exact => analysis.BuiltInType(argument.Type!, location),
            IntrinsicArgumentKind.MapKey => mapKey,
            IntrinsicArgumentKind.MapValue => mapValue,
            IntrinsicArgumentKind.Element => element,
            _ => null,
        };

    private static IReadOnlyList<BoundType>? BuiltInArguments(
        BoundType type, string name, int arity) =>
        type.Identity is BoundTypeIdentity.BuiltIn builtIn
        && string.Equals(builtIn.Name, name, StringComparison.Ordinal)
        && type.TypeArguments.Count == arity
            ? type.TypeArguments
            : null;

    /// <summary>
    /// The argument types <paramref name="member"/> takes on a receiver of
    /// <paramref name="kind"/>, from the policy keyed by both, or null when the
    /// member takes no argument there or a callback.
    /// </summary>
    public static IReadOnlyList<IntrinsicArgument>? ArgumentsOf(string kind, string member) =>
        Policy.IntrinsicCallPolicyFunctions.ArgumentsOf(kind, member) is
            Policy.ArgumentLookup.Variants.Found found
                ? found.Value.Select(FromPolicy).ToList()
                : null;

    /// <summary>
    /// The result of calling <paramref name="member"/> with
    /// <paramref name="arity"/> arguments on <paramref name="receiver"/>, from
    /// the policy keyed by receiver kind and member (<c>ResultOf</c>), or null
    /// when the policy states none there or the argument count is not the one
    /// it states.
    /// </summary>
    public static BoundType? KeyedResult(
        BoundType receiver, string member, int arity, SourceLocation location, ModuleAnalysis analysis)
    {
        if (analysis.ResolveBaseType(receiver)?.Base is not { Identity: BoundTypeIdentity.BuiltIn kind } baseType
            || Policy.IntrinsicCallPolicyFunctions.ResultOf(kind.Name, member) is not
                Policy.ResultLookup.Variants.Found found
            || ArgumentsOf(kind.Name, member)?.Count != arity)
            return null;
        var list = BuiltInArguments(baseType, "List", 1);
        var map = BuiltInArguments(baseType, "Map", 2);
        return found.Value switch
        {
            Policy.ResultContract.Variants.Exact exact => analysis.BuiltInType(exact.TypeName, location),
            Policy.ResultContract.Variants.OptionOfElement when list is not null =>
                analysis.BuiltInType("Option", [list[0]], location),
            Policy.ResultContract.Variants.OptionOfMapValue when map is not null =>
                analysis.BuiltInType("Option", [map[1]], location),
            _ => null,
        };
    }

    /// <summary>Whether the keyed results state a result for
    /// <paramref name="member"/> on some receiver kind.</summary>
    public static bool HasKeyedResult(string member) =>
        IntrinsicReceivers.JudgedKinds.Any(kind =>
            Policy.IntrinsicCallPolicyFunctions.ResultOf(kind, member) is Policy.ResultLookup.Variants.Found);

    private static IntrinsicArgument FromPolicy(Policy.ArgumentContract argument) => argument switch
    {
        Policy.ArgumentContract.Variants.Exact exact => new IntrinsicArgument(IntrinsicArgumentKind.Exact, exact.TypeName),
        Policy.ArgumentContract.Variants.MapKey => new IntrinsicArgument(IntrinsicArgumentKind.MapKey),
        Policy.ArgumentContract.Variants.MapValue => new IntrinsicArgument(IntrinsicArgumentKind.MapValue),
        Policy.ArgumentContract.Variants.Element => new IntrinsicArgument(IntrinsicArgumentKind.Element),
        _ => throw new InvalidOperationException("Unknown intrinsic argument contract."),
    };

    public static CollectionOperationContract? CollectionOperation(string name) =>
        Policy.IntrinsicCallPolicyFunctions.CollectionOperationOf(name) is
            Policy.CollectionOperationLookup.Variants.Found found
                ? CollectionOperationFromPolicy(name, found.Value)
                : null;

    public static ResolvedBoundCollectionReceiver? ResolveCollectionReceiver(
        CollectionOperationContract contract,
        BoundType receiver,
        ModuleAnalysis analysis)
    {
        var resolved = analysis.ResolveBaseType(receiver);
        if (resolved is null) return null;
        var list = BuiltInArguments(resolved.Base, "List", 1);
        var map = BuiltInArguments(resolved.Base, "Map", 2);
        var text = BuiltInArguments(resolved.Base, "String", 0) is not null;
        var matches = contract.ReceiverKind switch
        {
            CollectionReceiverKind.List => list is not null,
            CollectionReceiverKind.Map => map is not null,
            CollectionReceiverKind.String => text,
            CollectionReceiverKind.ListOrMap => list is not null || map is not null,
            CollectionReceiverKind.ListOrString => list is not null || text,
            CollectionReceiverKind.Sequence => list is not null || map is not null || text,
            _ => false,
        };
        if (!matches) return null;
        // The element each receiver walks as (#1103): a list's element, a map's
        // entry, and a string's code point as a one-code-point `String`.
        var element = list?[0]
            ?? (map is not null ? MapEntry.Of(map[0], map[1], receiver.Type.Location, analysis) : null)
            ?? (text ? analysis.BuiltInType("String", receiver.Type.Location) : null);
        return new ResolvedBoundCollectionReceiver(
            receiver, resolved.Base, resolved.AliasHops,
            element, map?[0], map?[1]);
    }

    /// <summary>
    /// The type a walk that gives its receiver back has: the receiver's base
    /// for a <c>List</c> and a <c>String</c>, and a <c>List</c> of its entries
    /// for a <c>Map</c>, which the runtime builds (<c>TrulicSequence</c>,
    /// <c>TrulicList.From</c>).
    /// </summary>
    public static BoundType WalkResult(
        ResolvedBoundCollectionReceiver receiver, SourceLocation location, ModuleAnalysis analysis) =>
        receiver.MapKey is not null && receiver.Element is { } entry
            ? analysis.BuiltInType("List", [entry], location)
            : analysis.Relocate(receiver.Base, location);

    private static IntrinsicCallSignature FromPolicy(string name, Policy.IntrinsicSignature policy)
    {
        var (receiverKind, receiverType) = policy.Receiver switch
        {
            Policy.ReceiverContract.Variants.NumericReceiver => (IntrinsicReceiverKind.Numeric, "numeric"),
            Policy.ReceiverContract.Variants.Exact exact => (IntrinsicReceiverKind.Exact, exact.TypeName),
            Policy.ReceiverContract.Variants.ListReceiver => (IntrinsicReceiverKind.List, "List<T>"),
            Policy.ReceiverContract.Variants.StringListReceiver => (IntrinsicReceiverKind.StringList, "List<String>"),
            Policy.ReceiverContract.Variants.NestedListReceiver => (IntrinsicReceiverKind.NestedList, "List<List<T>>"),
            Policy.ReceiverContract.Variants.MapReceiver => (IntrinsicReceiverKind.Map, "Map<K, V>"),
            _ => throw new InvalidOperationException("Unknown intrinsic receiver contract."),
        };
        var arguments = policy.Arguments.Select(FromPolicy).ToList();
        var (resultKind, resultType) = policy.Returns switch
        {
            Policy.ResultContract.Variants.Exact exact => (IntrinsicResultKind.Exact, exact.TypeName),
            Policy.ResultContract.Variants.ReceiverResult => (IntrinsicResultKind.Receiver, (string?)null),
            Policy.ResultContract.Variants.OptionOfElement => (IntrinsicResultKind.OptionOfElement, (string?)null),
            Policy.ResultContract.Variants.OptionOfMapValue => (IntrinsicResultKind.OptionOfMapValue, (string?)null),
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
            Policy.MutationContract.Variants.ReverseReceiver =>
                (IntrinsicMutationKind.ReverseReceiver, (string?)null),
            Policy.MutationContract.Variants.ReplaceWithEquality =>
                (IntrinsicMutationKind.ReplaceWithEquality, (string?)null),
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
            Policy.CollectionReceiverContract.Variants.ListOrStringReceiver => CollectionReceiverKind.ListOrString,
            Policy.CollectionReceiverContract.Variants.SequenceReceiver => CollectionReceiverKind.Sequence,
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
            Policy.CollectionResultContract.Variants.WalkResult =>
                (CollectionResultKind.Walk, -1),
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
            Policy.CollectionResultContract.Variants.IntegerResult =>
                (CollectionResultKind.Integer, -1),
            Policy.CollectionResultContract.Variants.NumericSelector selector =>
                (CollectionResultKind.NumericSelector, checked((int)selector.ArgumentIndex)),
            Policy.CollectionResultContract.Variants.ElementOption =>
                (CollectionResultKind.ElementOption, -1),
            _ => throw new InvalidOperationException("Unknown collection result contract."),
        };
        return new CollectionOperationContract(
            name, receiver, checked((int)policy.Arity), callback, callbackIndex,
            seedIndex, result, resultIndex, policy.AllowsProperty);
    }
}
