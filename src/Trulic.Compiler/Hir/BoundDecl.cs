using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections.Immutable;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Hir;

/// <summary>A top-level declaration. <see cref="Doc"/> is its doc comment as written.</summary>
internal abstract record BoundDecl(AstNode Syntax, string Name, Visibility Visibility, string? Doc) : BoundNode(Syntax);

/// <summary>A shape or an entity: fields, checks, transitions, examples, tags and trait implementations.</summary>
internal abstract record BoundRecordDecl(
    AstNode Syntax,
    string Name,
    Visibility Visibility,
    string? Doc,
    ImmutableArray<string> TypeParameters,
    ImmutableArray<BoundTypeRef> Traits,
    ImmutableArray<BoundField> Fields,
    ImmutableArray<BoundCheck> Checks,
    BoundTransitions? Transitions,
    ImmutableArray<BoundExample> Examples,
    ImmutableArray<BoundTag> Tags,
    ImmutableArray<BoundImplementation> Implementations) : BoundDecl(Syntax, Name, Visibility, Doc)
{
    /// <summary>The record as a checked type, or null when it declares no check.</summary>
    public CheckedType? Checked => CheckedType.OfRecord(this);
}

internal sealed record BoundShapeDecl(
    AstNode Syntax,
    string Name,
    Visibility Visibility,
    string? Doc,
    ImmutableArray<string> TypeParameters,
    ImmutableArray<BoundTypeRef> Traits,
    ImmutableArray<BoundField> Fields,
    ImmutableArray<BoundCheck> Checks,
    BoundTransitions? Transitions,
    ImmutableArray<BoundExample> Examples,
    ImmutableArray<BoundTag> Tags,
    ImmutableArray<BoundImplementation> Implementations)
    : BoundRecordDecl(Syntax, Name, Visibility, Doc, TypeParameters, Traits, Fields, Checks, Transitions, Examples, Tags, Implementations)
{
    public ShapeDecl Written => (ShapeDecl)Syntax;
}

/// <summary>An entity. <see cref="IdentityFields"/> are the identity fields as written, when stated; <see cref="Identity"/>
/// is the fields its identity is made of.</summary>
internal sealed record BoundEntityDecl(
    AstNode Syntax,
    string Name,
    Visibility Visibility,
    string? Doc,
    ImmutableArray<string> TypeParameters,
    ImmutableArray<BoundTypeRef> Traits,
    ImmutableArray<BoundField> Fields,
    ImmutableArray<BoundCheck> Checks,
    BoundTransitions? Transitions,
    ImmutableArray<BoundExample> Examples,
    ImmutableArray<BoundTag> Tags,
    ImmutableArray<BoundImplementation> Implementations,
    ImmutableArray<string>? IdentityFields,
    ImmutableArray<string> Identity)
    : BoundRecordDecl(Syntax, Name, Visibility, Doc, TypeParameters, Traits, Fields, Checks, Transitions, Examples, Tags, Implementations)
{
    public EntityDecl Written => (EntityDecl)Syntax;
}

internal sealed record BoundUnionDecl(
    AstNode Syntax,
    string Name,
    Visibility Visibility,
    string? Doc,
    ImmutableArray<string> TypeParameters,
    ImmutableArray<BoundVariant> Variants,
    ImmutableArray<BoundTypeRef> TypeCases,
    BoundTransitions? Transitions) : BoundDecl(Syntax, Name, Visibility, Doc)
{
    public UnionDecl Written => (UnionDecl)Syntax;

    /// <summary>Whether the union emits as a status column: a closed set of field-less cases that a <c>transitions</c>
    /// block moves, its own or, when <paramref name="governedByAShape"/>, a record's.</summary>
    public bool IsStatusColumn(bool governedByAShape) => TransitionOwnership.IsStatusColumn(Written, governedByAShape);

    /// <summary>The states a <c>transitions</c> block over the union moves between: its type cases, then its cases.</summary>
    public IReadOnlyList<string> States => TransitionFacts.StatesOf(Written);
}

internal sealed record BoundErrorDecl(AstNode Syntax, string Name, Visibility Visibility, string? Doc, ImmutableArray<BoundVariant> Variants)
    : BoundDecl(Syntax, Name, Visibility, Doc)
{
    public ErrorDecl Written => (ErrorDecl)Syntax;
}

internal sealed record BoundEnumDecl(AstNode Syntax, string Name, Visibility Visibility, string? Doc, ImmutableArray<BoundEnumMember> Members)
    : BoundDecl(Syntax, Name, Visibility, Doc)
{
    public EnumDecl Written => (EnumDecl)Syntax;
}

internal sealed record BoundTypeAliasDecl(
    AstNode Syntax,
    string Name,
    Visibility Visibility,
    string? Doc,
    BoundTypeRef Base,
    ImmutableArray<BoundCheck> Checks,
    ImmutableArray<BoundVerify> Verify) : BoundDecl(Syntax, Name, Visibility, Doc)
{
    public TypeAliasDecl Written => (TypeAliasDecl)Syntax;

    /// <summary>The alias as a checked type.</summary>
    public CheckedType Checked => CheckedType.Of(this);

    /// <summary>The identity of the kind <paramref name="expected"/>, a row of the alias's <c>verify</c> block, names in
    /// its <c>rejects</c>, read along the alias's chain; null when it names none of the chain's kinds.</summary>
    public string? RowRejectionIdentity(BoundExpectation expected, ModuleAnalysis analysis, RejectionScope scope) =>
        expected.Rejects is { } rejects
            ? Synthesized
                ? AliasRejectionKinds.RowIdentity(rejects, [(analysis.Module.Name, this)], scope)
                : AliasRejectionKinds.RowIdentity(rejects, AliasRejectionKinds.ChainOf(Written, analysis.Module, analysis), scope)
            : null;
}

internal sealed record BoundTraitDecl(AstNode Syntax, string Name, Visibility Visibility, string? Doc, ImmutableArray<BoundField> Fields)
    : BoundDecl(Syntax, Name, Visibility, Doc);

internal sealed record BoundTagDecl(
    AstNode Syntax, string Name, bool Propagates, ImmutableArray<string> Blocks, ImmutableArray<BoundField> Fields)
    : BoundDecl(Syntax, Name, Visibility.Public, null);

/// <summary>A function, including an <c>extern</c> one (<see cref="FunctionKind.Extern"/>, no body).
/// <see cref="Because"/> is its <c>because</c> clause and <see cref="Fulfills"/> the requirements it names.</summary>
internal sealed record BoundFunctionDecl(
    AstNode Syntax,
    string Name,
    Visibility Visibility,
    string? Doc,
    FunctionKind Kind,
    ImmutableArray<BoundParameter> Parameters,
    BoundTypeRef ReturnType,
    ImmutableArray<BoundTag> ReturnTags,
    ImmutableArray<BoundTypeRef> Rejects,
    ImmutableArray<string> Capabilities,
    ImmutableArray<BoundCheck> Checks,
    ImmutableArray<BoundVerify> Verify,
    ImmutableArray<BoundForall> Forall,
    BoundBlock? Body,
    ImmutableArray<string> Fulfills,
    string? Because) : BoundDecl(Syntax, Name, Visibility, Doc)
{
    public bool IsExtern => Kind == FunctionKind.Extern;

    public FunctionDecl Written => (FunctionDecl)Syntax;

    /// <summary>The rejection channels the function declares, resolved in <paramref name="domains"/>.</summary>
    public ChannelSet ChannelsIn(VariantDomainIndex domains) => RejectionChannels.Of(this, domains);

    /// <summary>The kinds the checks of a clause-free function throw, resolved in <paramref name="analysis"/>.</summary>
    public ChannelSet ThrowingCheckKindsIn(ModuleAnalysis analysis) => RejectionHeads.ThrowingCheckKinds(this, analysis);

    /// <summary>Where the function's <c>rejects</c> clause starts, or null when it declares none.</summary>
    public SourceLocation? RejectsClauseLocation => Synthesized ? null : Written.RejectsClauseLocation;

    /// <summary>The error a call of the function rejects with: the one it declares, or for an extern the error of the
    /// result it answers, else <c>ExternFault</c>; null for a function that rejects with nothing.</summary>
    public TypeName? EffectiveRejects => Synthesized
        ? Rejects.Length > 0 ? Rejects[0].TypeName : null
        : ExternContracts.GetEffectiveRejects(Written) is { } rejects ? TypeName.Of(rejects) : null;

    /// <summary>An extern that answers <c>Result&lt;T, E&gt;</c>, whose success a caller reads as a <c>T</c>.</summary>
    public bool WritesResult => !Synthesized && ExternContracts.WritesResult(Written);

    /// <summary>A call of the function answers a result: it declares a rejection, or it is an extern.</summary>
    public bool ReturnsResult => Synthesized
        ? Rejects.Length > 0 || IsExtern
        : ExternContracts.ReturnsResult(Written);

    /// <summary>The rejection the function declares, as written (<c>A | B</c> for two channels); null for none.</summary>
    public string? RejectsName => Synthesized
        ? Rejects.Length > 0 ? string.Join(" | ", Rejects.Select(channel => channel.Head)) : null
        : Written.Rejects?.Name;

    /// <summary>The type a call answers on success: the <c>T</c> of an extern that answers <c>Result&lt;T, E&gt;</c>,
    /// else the return type.</summary>
    public BoundTypeRef SuccessType =>
        WritesResult
            ? new BoundTypeRef(ExternContracts.GetSuccessType(Written), ReturnType.Type is { TypeArguments.Count: 2 } result ? result.TypeArguments[0] : null)
            : ReturnType;

    /// <summary>The error type a call rejects with: the one the function declares, or for an extern the <c>E</c> of
    /// the result it answers, else <c>ExternFault</c>; null for a function that rejects with nothing.</summary>
    public BoundTypeRef? EffectiveRejectsType => Synthesized
        ? Rejects.Length > 0 ? Rejects[0] : null
        : ExternContracts.GetEffectiveRejects(Written) is not { } rejects ? null
        : ReferenceEquals(rejects, Written.Rejects) && Rejects.Length == 1 ? Rejects[0]
        : new BoundTypeRef(rejects, WritesResult && ReturnType.Type is { TypeArguments.Count: 2 } result ? result.TypeArguments[1] : null);
}

internal sealed record BoundProjectionDecl(
    AstNode Syntax,
    string Name,
    BoundTypeRef EventUnion,
    BoundTypeRef? Rejects,
    BoundBlock Init,
    ImmutableArray<BoundWhenHandler> Handlers,
    ImmutableArray<BoundVerify> Verify) : BoundDecl(Syntax, Name, Visibility.Public, null);

internal sealed record BoundWhenHandler(AstNode Syntax, string Variant, string Binding, BoundBlock Body) : BoundNode(Syntax);

/// <summary>A declaration kind this binder does not model.</summary>
internal sealed record BoundUnknownDecl(AstNode Syntax) : BoundDecl(Syntax, "", Visibility.Public, null);

internal sealed record BoundField(
    AstNode Syntax, string Name, BoundTypeRef Type, ImmutableArray<BoundTag> Tags, string? Doc, BoundExpr? Default) : BoundNode(Syntax)
{
    public FieldDecl Written => (FieldDecl)Syntax;
}

internal sealed record BoundParameter(AstNode Syntax, string Name, BoundTypeRef Type, ImmutableArray<BoundTag> Tags) : BoundNode(Syntax)
{
    public ParamDecl Written => (ParamDecl)Syntax;
}

internal sealed record BoundVariant(AstNode Syntax, string Name, ImmutableArray<BoundField> Fields, string? Doc) : BoundNode(Syntax)
{
    public UnionVariant Written => (UnionVariant)Syntax;
}

internal sealed record BoundEnumMember(AstNode Syntax, string Name, long Value, string? Alias, string? Doc) : BoundNode(Syntax)
{
    /// <summary>The value written after <c>=</c>, or null when the member takes the next value.</summary>
    public long? Discriminant => Synthesized ? null : ((EnumMember)Syntax).Discriminant;

    /// <summary>The text the member reads and writes as: its alias, else its name.</summary>
    public string WireString => Alias ?? Name;
}

internal sealed record BoundImplementation(AstNode Syntax, string Trait, ImmutableArray<(string TraitField, ImmutableArray<string> Source)> Mappings)
    : BoundNode(Syntax);

/// <summary>A <c>check</c>: the <see cref="Condition"/> a value holds, else the rejection <see cref="Rejects"/> names,
/// with its label and <c>because</c> clause.</summary>
internal sealed record BoundCheck(AstNode Syntax, string? Label, BoundExpr Condition, BoundExpr Rejects, string? Because)
    : BoundNode(Syntax)
{
    public CheckClause Written => (CheckClause)Syntax;

    /// <summary>The rejection the check names, or null when its <c>rejects</c> names none.</summary>
    public RejectionForm? RejectionForm => RejectionForms.Resolve(Rejects);

    /// <summary>The rejection is written as a construction, <c>Owner.Kind { … }</c>.</summary>
    public bool RejectsConstruction => Synthesized
        ? HirBinder.Unwrap(Rejects) is BoundRecord or BoundMap
        : Written.RejectsExpr is ConstructExpr;

    /// <summary>The rejection is written as a call, <c>Owner.Kind("…")</c>.</summary>
    public bool RejectsCall => Synthesized
        ? HirBinder.Unwrap(Rejects) is BoundCall
        : Written.RejectsExpr is CallExpr;

    /// <summary>The kind the check rejects with: the last name its <c>rejects</c> names.</summary>
    public string Kind => Synthesized
        ? RejectionForm?.Variant ?? ""
        : TransitionGraph.ResolveVariantName(Written.RejectsExpr);

    /// <summary>The message the check states: its <c>because</c>, else the text its rejection is built with.</summary>
    public string? Message => AliasRejectionKinds.MessageOf(this);

    /// <summary>The identity of the kind the check rejects with, for the owner <paramref name="owner"/> of the module
    /// <paramref name="module"/>: an inline kind is the owner's own.</summary>
    public string? IdentityIn(string module, string owner, RejectionScope scope) =>
        AliasRejectionKinds.CheckIdentity(Rejects, module, owner, scope);

    /// <summary>The kind the check declares inline: a bare name that no owner qualifies, or null.</summary>
    public string? InlineVariant => RejectionForm is { Owner: null } form && !RejectsConstruction ? form.Variant : null;

    /// <summary>How a boundary parser reports the check's failure. <paramref name="subjectType"/> is the type the check
    /// reads, which lets a length check on a list infer <c>EmptyList</c>.</summary>
    public CheckFailureDescriptor Failure(
        string? aliasName, BoundTypeRef? subjectType, bool allowInference, Func<AstNode, string?>? rejectionIdentity = null) =>
        CheckFailureDescriptor.Of(this, aliasName, subjectType, allowInference, rejectionIdentity);

    /// <summary>The rejection the check names with the owner it resolves to in <paramref name="analysis"/>: an inline
    /// kind with an empty owner; null when the check rejects with a value or names an owner that does not resolve.</summary>
    public (RejectionForm Form, string Owner)? DeclaredOwnerIn(ModuleAnalysis analysis) => RejectionForms.DeclaredOwner(this, analysis);

    /// <summary>The rejection the check names for <paramref name="owner"/>, as a diagnostic writes it
    /// (<c>Owner.Kind</c>), or null when the check names none.</summary>
    public string? SpellingFor(string owner) => RejectionForms.Spelling(this, owner);

    /// <summary>The name written before the kind the check rejects with, such as <c>Errors</c> in
    /// <c>Errors.Bad("…")</c>; null for a bare kind.</summary>
    public string? WrittenErrorOwner => Synthesized ? RejectionForm?.OwnerType : ErrorOwnerOf(Written.RejectsExpr);

    private static string? ErrorOwnerOf(AstNode rejects) => rejects switch
    {
        CallExpr call => ErrorOwnerOf(call.Target),
        ConstructExpr construct => ErrorOwnerOf(new QualifiedIdentifierExpr(construct.Type.Name.Split('.'), construct.Location)),
        QualifiedIdentifierExpr { Parts.Count: >= 2 } path => path.Parts[^2],
        _ => null,
    };
}

/// <summary>The facts a list of checks gives together.</summary>
internal static class BoundChecks
{
    /// <summary>The kinds <paramref name="checks"/> declare inline, in the order they first appear.</summary>
    public static IReadOnlyList<string> InlineVariants(IEnumerable<BoundCheck> checks) =>
        checks.Select(check => check.InlineVariant).OfType<string>().Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The inline rejection union <paramref name="owner"/>'s checks declare, or null when they declare none.</summary>
    public static VariantDomain? InlineRejections(string owner, ImmutableArray<BoundCheck> checks) =>
        AliasRejectionKinds.DomainOf(string.Empty, owner, checks);
}

/// <summary>A named <c>example</c> value of a declaration.</summary>
internal sealed record BoundExample(AstNode Syntax, string Name, BoundTypeRef? Type, ImmutableArray<BoundFieldInit> Fields, string? Doc)
    : BoundNode(Syntax);

/// <summary>A <c>verify</c> block: its rows, the requirements it <c>fulfills</c>, and its doc comment.</summary>
internal sealed record BoundVerify(AstNode Syntax, string Name, ImmutableArray<BoundVerifyRow> Rows, ImmutableArray<string> Fulfills, string? Doc)
    : BoundNode(Syntax);

/// <summary>One row of a <c>verify</c> or <c>forall</c> block: the inputs, each with the slot it binds into, and the
/// expectation. <see cref="Slots"/> lists every slot the row fills in declaration order, including the arguments of a
/// transition row's call.</summary>
internal sealed record BoundVerifyRow(
    AstNode Syntax,
    ImmutableArray<BoundRowInput> Inputs,
    ImmutableArray<BoundRowSlot> Slots,
    BoundExpectation Expectation,
    bool SubjectExplicit,
    bool StartsFromState)
    : BoundNode(Syntax)
{
    public VerifyAssertion Written => (VerifyAssertion)Syntax;

    /// <summary>The transition a row of a <c>transitions</c> block calls, or null when its first input is no call of a
    /// name.</summary>
    public string? CalledTransition =>
        Written.Inputs.Count > 0 && Written.Inputs[0] is CallExpr { Target: IdentifierExpr { Name: var name } } ? name : null;

    /// <summary>For each argument of the transition the row calls, the capability a named argument states, or null for
    /// a positional argument; empty when the row calls none.</summary>
    public ImmutableArray<string?> CallArgumentNames =>
        Written.Inputs.Count > 0 && Written.Inputs[0] is CallExpr call
            ? [.. call.Arguments.Select(argument => argument is FieldAssignment named ? named.Path[0] : null)]
            : [];

    /// <summary>The row folds a list of facts.</summary>
    public bool IsFactSequence => TransitionFacts.SequenceOf(Written) is not null;

    /// <summary>A row of facts that states the state it starts from.</summary>
    public bool HasFromState => TransitionFacts.FromStateOf(Written) is not null;

    /// <summary>The slot of a written input, by the input's syntax or, for a positional input, its location.</summary>
    public BoundRowSlot? SlotOf(AstNode input)
    {
        foreach (var candidate in Inputs)
            if (ReferenceEquals(candidate.Syntax, input))
                return candidate.Slot;
        return null;
    }

    /// <summary>The written inputs that fill a slot, in the order the slots are declared.</summary>
    public IEnumerable<BoundRowInput> InputsBySlot()
    {
        int Order(BoundRowSlot slot)
        {
            for (var i = 0; i < Slots.Length; i++)
                if (Slots[i].Kind == slot.Kind && string.Equals(Slots[i].Name, slot.Name, StringComparison.Ordinal))
                    return i;
            return Slots.Length;
        }
        return Inputs.Where(input => input.Slot is not null).OrderBy(input => Order(input.Slot!));
    }
}

/// <summary>An input of a verify row. <see cref="Written"/> is the value as written, without the label of a named
/// input.</summary>
internal sealed record BoundRowInput(AstNode Syntax, BoundExpr Value, BoundRowSlot? Slot) : BoundNode(Syntax)
{
    public AstNode Written => Syntax is FieldAssignment named ? named.Value : Syntax;
}

internal enum BoundRowSlotKind
{
    Parameter,
    Receiver,
    Capability,
}

/// <summary>The parameter, receiver, or capability a row input binds into.</summary>
internal sealed record BoundRowSlot(string Name, BoundRowSlotKind Kind, TypeRef? Declared, BoundType? Type);

/// <summary>What a row expects: a value (<see cref="Comparison"/> with <see cref="Equality"/>), an <c>is { … }</c>
/// pattern, a rejection, emitted events, or tags.</summary>
internal sealed record BoundExpectation(
    AstNode Syntax,
    BoundExpr? Equality,
    string Comparison,
    ImmutableArray<BoundExpectationItem>? PatternItems,
    BoundExpr? Rejects,
    ImmutableArray<BoundExpr>? Emits,
    ImmutableArray<BoundTag>? TaggedWith,
    bool NotTagged) : BoundNode(Syntax)
{
    public VerifyExpectation Written => (VerifyExpectation)Syntax;

    /// <summary>The compared value is written with <c>is</c>.</summary>
    public bool SpelledIs => !Synthesized && Written.SpelledIs;

    /// <summary>The rejection a <c>rejects</c> expectation names, or null when it names none.</summary>
    public RejectionForm? RejectsForm => Rejects is { } rejects ? RejectionForms.Resolve(rejects) : null;

    /// <summary>The kind a <c>rejects</c> expectation names, resolved against the rejection channels
    /// <paramref name="channels"/>.</summary>
    public RejectionTarget RejectsTarget(ChannelSet channels, RejectionScope scope) =>
        RejectionForms.ResolveTarget(Rejects!, channels, scope);

    /// <summary>The kind a <c>rejects</c> expectation names, resolved against the error
    /// <paramref name="declaredChannel"/>.</summary>
    public RejectionTarget RejectsTarget(string? declaredChannel, RejectionScope scope) =>
        RejectionForms.ResolveTarget(Rejects!, declaredChannel, scope);

    /// <summary>The expected value as the formatter spells it, or null when the row expects no value.</summary>
    public string? EqualitySpelling => Equality is { } value ? TrulicExpressionFormatter.Format(value.Syntax) : null;

    /// <summary>The kind a <c>rejects</c> expectation names, or null when the row expects no rejection.</summary>
    public string? RejectsKind => Rejects is { } rejects ? TransitionGraph.ResolveVariantName(rejects.Syntax) : null;

    /// <summary>The row expects the transition to reject as not allowed from its state.</summary>
    public bool RejectsNotAllowed => Rejects is { } rejects && TransitionRejections.NamesNotAllowed(rejects.Syntax);
}

internal sealed record BoundExpectationItem(AstNode Syntax, BoundFieldInit? Field, BoundExpr? Predicate, ImmutableArray<string>? BoundPath)
    : BoundNode(Syntax)
{
    /// <summary>The value a field item expects, as the formatter spells it; null for a predicate.</summary>
    public string? ValueSpelling => ((VerifyPatternItem)Syntax).Field?.Value is { } value ? TrulicExpressionFormatter.Format(value) : null;

    /// <summary>The predicate item as the formatter spells it; null for a field item.</summary>
    public string? PredicateSpelling =>
        ((VerifyPatternItem)Syntax).Predicate is { } predicate ? TrulicExpressionFormatter.Format(predicate) : null;
}

/// <summary>A <c>forall</c> block: typed binders, the <c>where</c> filter, and the rows that hold for every binding.</summary>
internal sealed record BoundForall(
    AstNode Syntax,
    string Name,
    ImmutableArray<BoundForallBinding> Bindings,
    BoundExpr? Where,
    ImmutableArray<BoundVerifyRow> Rows,
    ImmutableArray<string> Fulfills) : BoundNode(Syntax);

/// <summary>A <c>forall</c> binder. <see cref="Declared"/> is its type as written or inherited from the parameter of the
/// same name; <see cref="Type"/> is that type bound, or the one type its uses give it. <see cref="UsedAtTwoTypes"/>
/// holds when its uses give it two types that are not one.</summary>
internal sealed record BoundForallBinding(AstNode Syntax, string Name, ScopeType? Declared, BoundType? Type, bool UsedAtTwoTypes)
    : BoundNode(Syntax)
{
    public ForallBinding Written => (ForallBinding)Syntax;

    /// <summary>The type written for the binder, or null when it states none.</summary>
    public BoundTypeRef? WrittenType => !Synthesized && Written.Type is { } written
        ? new BoundTypeRef(written, Type)
        : null;

    /// <summary>The type written for the binder, or null when it states none.</summary>
    public string? TypeSpelling => WrittenType?.Spelling;

    /// <summary>The declared type of the binder, or its written type when unanalysed; null when neither is set.</summary>
    public ScopeType? DeclaredOrWritten => Declared ?? WrittenType?.AsScopeType;
}

/// <summary>A <c>transitions</c> block of a shape, an entity, or a union.</summary>
internal sealed record BoundTransitions(
    AstNode Syntax,
    string? TargetField,
    ImmutableArray<string> Capabilities,
    string? InitState,
    ImmutableArray<BoundFieldInit>? InitRecord,
    ImmutableArray<BoundTransitionEntry> Entries,
    ImmutableArray<BoundNeverTransition> Never,
    ImmutableArray<BoundHandlesGroup> Handles,
    ImmutableArray<BoundVerify> Verify,
    ImmutableArray<BoundForall> Forall,
    bool WholeRecord,
    bool Decorated,
    bool Decorating) : BoundNode(Syntax)
{
    public TransitionsBlock Written => (TransitionsBlock)Syntax;

    /// <summary>The folded block the binder typed this block from: <see cref="Written"/> for a non-decorating block,
    /// or the expanded block for a decorating block bound from written syntax.</summary>
    internal TransitionsBlock Folded { get; init; } = (TransitionsBlock)Syntax;

    /// <summary>Whether the module the binder was given has the decorations of this union's block folded in. Generated
    /// C# makes the transitions of such a block <c>internal</c>, so a decorating record owns the public entry. A module
    /// given as written, as the standalone emitter takes it, keeps them <c>public</c>. <see cref="Decorated"/> holds the
    /// fold either way.</summary>
    public bool DecorationsFoldedIn => Written.Decorated;

    /// <summary>Whether the block lowers to an <c>Initial</c> record its <c>init</c> seeds, for an owner with
    /// <paramref name="typeParams"/>.</summary>
    public bool GeneratesInitial(IReadOnlyList<string> typeParams) => TransitionOwnership.GeneratesInitial(Folded, typeParams);

    /// <summary>The capabilities the block's rows may supply: its own and, for a decorating block, those of the block
    /// it decorates. <see cref="Capabilities"/> holds only the ones written.</summary>
    public ImmutableArray<string> CapabilitiesInForce { get; init; } = [];

    /// <summary>For a decorating block, each transition of the union's block that is not a creation, in the union's
    /// order, as the block takes it over; empty for any other block.</summary>
    public ImmutableArray<BoundLentTransition> Lent { get; init; } = [];

    /// <summary>The state the block starts in: its own <c>init</c>, or for a decorating block the union's.</summary>
    public string? StartState { get; init; }

    /// <summary>The target the branch table and the call record of <paramref name="entry"/>, a transition of this block,
    /// are keyed by, under the owner <paramref name="host"/> (<c>Module.Owner</c>).</summary>
    public string CommandTarget(string host, BoundTransitionEntry entry) =>
        TransitionOwners.CommandTarget(host, Folded, (TransitionEntry)entry.Syntax);

    /// <summary>The target the branch table and the call record of <paramref name="group"/>, a <c>handles</c> group of
    /// this block, are keyed by, under the owner <paramref name="host"/>.</summary>
    public static string FactTarget(string host, BoundHandlesGroup group) =>
        TransitionOwners.FactTarget(host, (HandlesGroup)group.Syntax);

    /// <summary>Where <paramref name="arrow"/>, an arrow of <paramref name="entry"/>, is recorded: as written, or for an
    /// arrow a decorating block took over, where the decoration projects the transition's first arrow.</summary>
    public (SourceLocation Location, SourceLocation? End) ArrowSite(BoundTransitionEntry entry, BoundTransitionArrow arrow)
    {
        var written = (TransitionEntry)entry.Syntax;
        var site = arrow.Syntax is TransitionArrow { Inherited: true }
            ? TransitionOwners.ProjectedArrow(Folded, written, written.Arrows[0])
            : (TransitionArrow)arrow.Syntax;
        return (site.Location, site.End);
    }

    /// <summary>The author's error a transition's check or <c>otherwise</c> rejects with, read in
    /// <paramref name="analysis"/>.</summary>
    public VariantDomain? ErrorIn(ModuleAnalysis analysis) => TransitionRejections.BlockError(Folded, analysis);

    /// <summary>For a decorating block, the error of the union transitions it takes over, read in
    /// <paramref name="analysis"/>; null when they reject with none.</summary>
    public VariantDomain? LentErrorIn(ModuleAnalysis analysis) => TransitionRejections.LentError(Folded, analysis);

    /// <summary>Whether the block's owner, with the type parameters <paramref name="typeParams"/>, gets a command
    /// union.</summary>
    public bool GeneratesCommands(IReadOnlyList<string> typeParams) => TransitionOwnership.GeneratesCommands(Folded, typeParams);

    /// <summary>The slot the positional argument <paramref name="position"/> of the transition call <paramref name="row"/>
    /// makes fills, under the owner <paramref name="host"/>: the transition the call names, else one of that name.</summary>
    public (string Name, RowSlotKind Kind)? PositionalCallSlot(string host, BoundVerifyRow row, int position) =>
        HirTyping.PositionalRowSlot(host, FoldedEntryCalledBy(row), Folded, position) is { } slot ? (slot.Name, slot.Kind) : null;

    /// <summary>The operation index in <see cref="Folded"/> (and <see cref="CoreIr.CoreStateMachine.Operations"/>)
    /// that <paramref name="row"/> calls, or -1 when the row calls no transition of this block.</summary>
    public int IndexCalledBy(BoundVerifyRow row)
    {
        if (row.CalledTransition is null || FoldedEntryCalledBy(row) is not { } folded)
            return -1;
        for (var i = 0; i < Folded.Entries.Count; i++)
            if (ReferenceEquals(Folded.Entries[i], folded))
                return i;
        return -1;
    }

    /// <summary>The transition of this block the call <paramref name="row"/> makes names: the transition the call names,
    /// else one of that name; null when the row calls none.</summary>
    public BoundTransitionEntry? EntryCalledBy(BoundVerifyRow row) =>
        row.CalledTransition is not null && FoldedEntryCalledBy(row) is { } written
            ? Entries.FirstOrDefault(entry => ReferenceEquals(entry.Syntax, written))
            : null;

    private TransitionEntry? FoldedEntryCalledBy(BoundVerifyRow row) =>
        Folded.EntryCalledBy((CallExpr)row.Written.Inputs[0])
        ?? Folded.Entries.FirstOrDefault(candidate => candidate.Name == row.CalledTransition);

    /// <summary>The <c>handles</c> group whose facts the fact-sequence row <paramref name="row"/> folds, with unions read
    /// from <paramref name="module"/> and <paramref name="modules"/>.</summary>
    public BoundHandlesGroup? FactGroupOf(
        BoundVerifyRow row, ModuleAnalysis analysis, ModuleDecl module, IReadOnlyList<ModuleDecl> modules) =>
        TransitionFacts.SequenceOf(row.Written) is { } sequence
        && TransitionFacts.GroupOf(Folded, sequence, analysis, TransitionFacts.UnionsIn(module, modules)) is { } group
            ? Handles.FirstOrDefault(candidate => ReferenceEquals(candidate.Syntax, group))
            : null;

    /// <summary>The states of <paramref name="union"/>, the union the block moves, that no transition leaves.</summary>
    public IReadOnlyList<string> FinalStatesOf(BoundTypeDeclaration union, ModuleAnalysis analysis) =>
        TransitionGraph.Of(Folded, (UnionDecl)union.Declaration, TransitionTargets.EnteredCasesOf(analysis)).FinalStates;

    /// <summary>The block holds the transitions it takes over from the union it decorates.</summary>
    public bool HoldsLent => Decorating;

    /// <summary>The states of <paramref name="union"/>, the union the block moves, that the block starts in.</summary>
    public IReadOnlyList<string> StartStatesOf(BoundTypeDeclaration union, ModuleAnalysis analysis) =>
        TransitionGraph.Of(Folded, (UnionDecl)union.Declaration, TransitionTargets.EnteredCasesOf(analysis)).StartStates;

    /// <summary>Where the block's <c>init</c> is written, or null when it states none.</summary>
    public SourceLocation? InitLocation => Synthesized ? null : Written.InitLocation;

    /// <summary>Where the block's <c>init</c> is written, else where the block is.</summary>
    public SourceLocation InitSite => InitLocation ?? Location;

    /// <summary>Where a link of <paramref name="arrow"/>, an arrow of <paramref name="entry"/>, is reported: the arrow
    /// as written, or for an arrow a decorating block took over, the entry that adds its clauses, else the block.</summary>
    public SourceLocation SiteOf(BoundTransitionEntry entry, BoundTransitionArrow arrow) =>
        TransitionDecoration.SiteOf(Folded, (TransitionEntry)entry.Syntax, (TransitionArrow)arrow.Syntax);

    /// <summary>The name <paramref name="entry"/> is told apart by among the block's transitions of its name: the
    /// name, with its position in the block when another transition shares it.</summary>
    public string OverloadName(BoundTransitionEntry entry) => TransitionChains.OverloadName(Folded, (TransitionEntry)entry.Syntax);

    /// <summary>The owner an arrow of <paramref name="entry"/> is keyed by under the owner <paramref name="host"/>: for
    /// a transition the block takes over from <paramref name="governed"/>, the union's own transition under the union's
    /// target.</summary>
    public string ChainOwnerOf(string host, BoundTransitionEntry entry, (BoundUnionDecl Union, string Target)? governed) =>
        governed is { Union.Written.Transitions: { } own } union
        && TransitionDecoration.LentEntry((TransitionEntry)entry.Syntax, union.Union.Written) is { } lent
            ? TransitionChains.ChainOwner(union.Target, own, lent)
            : TransitionChains.ChainOwner(host, Folded, (TransitionEntry)entry.Syntax);

    /// <summary>The block as a page shows it: for a decorating block over <paramref name="stateUnion"/>, each
    /// transition of the union it takes over, with the union's arrows and the checks, updates and links the block adds
    /// to them, and with <paramref name="creation"/> the union's creations too; this block for any other.</summary>
    public BoundTransitions Displayed(BoundUnionDecl? stateUnion, bool creation = false)
    {
        var shown = TransitionDecoration.Displayed(Folded, stateUnion?.Written, creation);
        if (ReferenceEquals(shown, Folded) || stateUnion?.Transitions is not { } own)
            return this;
        var mineByAt = new Dictionary<int, BoundLentTransition>(Lent.Length);
        foreach (var lent in Lent)
            if (lent.LentFrom >= 0)
                mineByAt[lent.LentFrom] = lent;
        BoundTransitionEntry Shown(TransitionEntry written)
        {
            if (own.Entries.FirstOrDefault(entry => ReferenceEquals(entry.Syntax, written)) is { } declared)
                return declared;
            var at = written.LentFrom!.Value;
            var lent = mineByAt[at];
            var union = own.Entries[at];
            var addedChecks = lent.Clauses?.Checks ?? [];
            var addedUpdates = lent.Clauses?.Updates ?? [];
            var addedFulfills = lent.Clauses?.Fulfills ?? [];
            var arrows = written.Arrows.Select((arrow, index) =>
                index < union.Arrows.Length && union.Arrows[index] is var from
                    ? new BoundTransitionArrow(
                        arrow, from.Sources, from.SourcePatterns, from.Target, from.Guard,
                        [.. from.Checks, .. addedChecks],
                        addedUpdates,
                        [.. from.Fulfills, .. addedFulfills],
                        from.Rationale, from.FromInit, from.FromAny)
                    {
                        Inherited = from.Inherited,
                        ClauseCopy = from.ClauseCopy,
                    }
                    : union.Arrows[index]);
            return new BoundTransitionEntry(
                written, lent.Name, lent.BoundParameters, [.. arrows], null,
                lent.Doc, lent.Rationale, union.OtherwiseRejects, null, null);
        }
        return this with { Syntax = shown, Folded = shown, Entries = [.. shown.Entries.Select(Shown)] };
    }

    /// <summary>Where the <c>otherwise</c> of <paramref name="entry"/> is written, or null when it has none.</summary>
    public static (SourceLocation Location, SourceLocation? End)? OtherwiseSite(BoundTransitionEntry entry) =>
        entry.Syntax is TransitionEntry { OtherwiseRejects: { } otherwise } written
            ? (written.OtherwiseLocation ?? otherwise.Location, otherwise.End)
            : null;
}

/// <summary>A transition of a union's block that a decorating block takes over. <see cref="Parameters"/> holds the
/// union's parameters at the type the governed field holds, then the block's own; <see cref="Clauses"/> holds the
/// checks and updates the block adds to every arrow. <see cref="Moves"/> is false for a transition with no arrow.</summary>
internal sealed record BoundLentTransition(
    string Name,
    SourceLocation Location,
    SourceLocation? End,
    int LentParameters,
    ImmutableArray<BoundLentParameter> Parameters,
    BoundTransitionArrow? Clauses,
    bool Moves)
{
    public int LentFrom { get; init; } = -1;

    public string OverloadName { get; init; } = Name;

    public SourceLocation ArrowSiteLocation { get; init; } = Location;

    public SourceLocation? ArrowSiteEnd { get; init; } = End;

    public string? Doc { get; init; }

    public string? Rationale { get; init; }

    public ImmutableArray<BoundParameter> BoundParameters { get; init; } = [];
}

/// <summary>A parameter of a <see cref="BoundLentTransition"/>: its name and type, and for one the decorating block
/// writes, its bound node.</summary>
internal sealed record BoundLentParameter(string Name, BoundType? Type, BoundParameter? Own);

/// <summary>A transition or a fact: its parameters and its arrows, with the stated rationale. <see cref="Clauses"/> holds
/// the checks and updates a decorating block adds to every arrow of the transition.</summary>
internal sealed record BoundTransitionEntry(
    AstNode Syntax,
    string Name,
    ImmutableArray<BoundParameter> Parameters,
    ImmutableArray<BoundTransitionArrow> Arrows,
    BoundTransitionArrow? Clauses,
    string? Doc,
    string? Rationale,
    BoundExpr? OtherwiseRejects,
    BoundPattern? HeadPattern,
    string? Binding) : BoundNode(Syntax)
{
    public bool IsCreation => ((TransitionEntry)Syntax).IsCreation;

    /// <summary>Whether an earlier arrow of the transition already takes every state <paramref name="arrow"/> takes from
    /// <paramref name="source"/>.</summary>
    public bool ArmShadowed(BoundTransitionArrow arrow, string source) =>
        TransitionChains.ArmShadowed((TransitionEntry)Syntax, (TransitionArrow)arrow.Syntax, source);

    /// <summary>The sources the transition's <c>otherwise</c> rejects: each state no arrow takes whole.</summary>
    public IReadOnlyList<string> OpenSources => TransitionChains.OpenSources((TransitionEntry)Syntax);

    /// <summary>The arrows of the transition that leave <paramref name="source"/>, in order.</summary>
    public IReadOnlyList<BoundTransitionArrow> Chain(string source) =>
        [.. TransitionChains.Chain((TransitionEntry)Syntax, source)
            .Select(written => Arrows.First(arrow => ReferenceEquals(arrow.Syntax, written)))];

    /// <summary>Whether earlier arrows of the transition take every source <paramref name="arrow"/> takes.</summary>
    public bool Shadowed(BoundTransitionArrow arrow) => TransitionChains.Shadowed((TransitionEntry)Syntax, (TransitionArrow)arrow.Syntax);

    /// <summary>The transition is one a decorating block takes over from the union it decorates.</summary>
    public bool IsLent => ((TransitionEntry)Syntax).LentFrom is not null;

    /// <summary>The head pattern of a fact binds a name.</summary>
    public bool HeadBinds => TransitionPatterns.Binds(((TransitionEntry)Syntax).HeadPattern);
}

/// <summary>One arrow <c>Sources =&gt; Target</c>: its guard, checks, field updates, rationale and <c>fulfills</c> links.</summary>
internal sealed record BoundTransitionArrow(
    AstNode Syntax,
    ImmutableArray<string> Sources,
    ImmutableArray<BoundPattern> SourcePatterns,
    BoundExpr? Target,
    BoundExpr? Guard,
    ImmutableArray<BoundCheck> Checks,
    ImmutableArray<BoundFieldInit> Updates,
    ImmutableArray<string> Fulfills,
    string? Rationale,
    bool FromInit,
    bool FromAny) : BoundNode(Syntax)
{
    public bool IsUnchanged => Target is null;

    /// <summary>The arrow is one of a union's that a decorating block took over, in a module bound after its
    /// decorations were folded in.</summary>
    public bool Inherited { get; init; }

    /// <summary>The arrow holds a copy of a decorating block's clauses, not the clauses as written.</summary>
    public bool ClauseCopy { get; init; }

    private TransitionArrow Written => (TransitionArrow)Syntax;

    /// <summary>The sources a chain of the arrow's transition keys it by: <c>init</c>, <c>_</c>, or each state it leaves.</summary>
    public IEnumerable<string> ChainSources => TransitionChains.SourcesOf(Written);

    /// <summary>The state the arrow's target names as written, or null for an arrow that leaves the state unchanged.</summary>
    public string? TargetState => Written.TargetVariant is { } target ? TransitionGraph.ResolveVariantName(target) : null;

    /// <summary>The pattern the arrow takes <paramref name="state"/> with, as the formatter spells it; null when it
    /// writes none for that state.</summary>
    public string? SourceSpelling(string state) =>
        TransitionPatterns.SourceFor(Written, state) is { } pattern ? TrulicExpressionFormatter.Format(pattern) : null;

    /// <summary>As <see cref="SourceSpelling"/>, for a pattern that binds a name; null for any other.</summary>
    public string? BindingSourceSpelling(string state) =>
        TransitionPatterns.SourceFor(Written, state) is { } pattern && TransitionPatterns.Binds(pattern)
            ? TrulicExpressionFormatter.Format(pattern)
            : null;

    /// <summary>The arrow only moves the state: no guard, check or update, and a target that names a state
    /// <paramref name="entered"/> does not read as a type case.</summary>
    public bool IsPlain(TransitionTargets.EnteredCases entered) => TransitionChains.IsPlain(Written, cases: entered);
}

/// <summary>A <c>never</c> entry, with its <c>because</c> clause.</summary>
internal sealed record BoundNeverTransition(
    AstNode Syntax, ImmutableArray<string> Sources, string Target, string? Because, bool Ever, bool FromInit) : BoundNode(Syntax);

/// <summary>A <c>handles</c> group of facts. <see cref="ChannelType"/> is the declared type of the error its facts reject
/// with, when they name one.</summary>
internal sealed record BoundHandlesGroup(AstNode Syntax, BoundTypeRef Union, ImmutableArray<BoundTransitionEntry> Facts, BoundType? ChannelType)
    : BoundNode(Syntax)
{
    /// <summary>Whether an earlier arrow of any fact of the case <paramref name="fact"/> already takes every state
    /// <paramref name="arrow"/> takes from <paramref name="state"/>, or from any state when it is null.</summary>
    public bool FactArmShadowed(string fact, BoundTransitionArrow arrow, string? state) =>
        TransitionChains.FactArmShadowed((HandlesGroup)Syntax, fact, (TransitionArrow)arrow.Syntax, state);

    /// <summary>The error the group's facts reject with, read in <paramref name="analysis"/>; null when they reject with
    /// none.</summary>
    public VariantDomain? ErrorIn(ModuleAnalysis analysis) => TransitionRejections.FactError((HandlesGroup)Syntax, analysis);

    /// <summary>The cases the group's facts name, each once, in order.</summary>
    public IReadOnlyList<string> VariantsNamed => TransitionFacts.VariantsNamed((HandlesGroup)Syntax);

    /// <summary>The states <paramref name="arrow"/>, an arrow of the fact <paramref name="fact"/>, takes that no earlier
    /// arrow of the case takes, among <paramref name="states"/> for an arrow from any state.</summary>
    public IReadOnlyList<string> FactArmSources(string fact, BoundTransitionArrow arrow, IReadOnlyList<string>? states) =>
        TransitionChains.FactArmSources((HandlesGroup)Syntax, fact, (TransitionArrow)arrow.Syntax, states);

    /// <summary>The owner the arrows of the fact <paramref name="fact"/> are keyed by under the owner
    /// <paramref name="host"/>.</summary>
    public string FactChainOwner(string host, string fact) => TransitionChains.FactChainOwner(host, (HandlesGroup)Syntax, fact);
}

internal sealed record BoundImport(AstNode Syntax, string Module, string? Alias, ImmutableArray<string> Types) : BoundNode(Syntax)
{
    /// <summary>The spellings a qualified name of the imported module starts with: its path, its alias and its last
    /// segment, each once.</summary>
    public IReadOnlyList<string> Qualifiers => ImportBindings.QualifiersOf((ImportDecl)Syntax);
}
