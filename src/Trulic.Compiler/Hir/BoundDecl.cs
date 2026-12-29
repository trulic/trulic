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

/// <summary>A top-level declaration. <see cref="Doc"/> is its doc comment as written.</summary>
internal abstract record BoundDecl(SyntaxNode Syntax, string Name, Visibility Visibility, string? Doc) : BoundNode(Syntax)
{
    internal IEnumerable<BoundVerifyRow> VerificationRows()
    {
        (ImmutableArray<BoundVerify> examples, ImmutableArray<BoundForall> claims) = this switch
        {
            BoundFunctionDecl function => (function.Verify, function.Forall),
            BoundTypeAliasDecl alias => (alias.Verify, []),
            BoundRecordDecl { Transitions: { } block } => (block.Verify, block.Forall),
            BoundUnionDecl { Transitions: { } block } => (block.Verify, block.Forall),
            _ => ([], []),
        };
        foreach (var example in examples)
            foreach (var row in example.Rows)
                yield return row;
        foreach (var claim in claims)
            foreach (var row in claim.Rows)
                yield return row;
    }
}

/// <summary>A shape or an entity: fields, checks, transitions, examples, tags and trait implementations.</summary>
internal abstract record BoundRecordDecl(
    SyntaxNode Syntax,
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

    /// <summary>The fields for a reader that hides the value of a tagged field. A tag of the record protects the value
    /// of each field, so each field carries it here.</summary>
    public ImmutableArray<BoundField> ProtectedFields() =>
        Tags.IsEmpty ? Fields : [.. Fields.Select(held => held with { Tags = held.Tags.AddRange(Tags) })];

    /// <summary><see cref="ProtectedFields()"/> for a page of <paramref name="declaring"/>, the module of the record. A
    /// field also carries the tags of each trait field that it gives the value of.</summary>
    public ImmutableArray<BoundField> ProtectedFields(BoundModule declaring)
    {
        var fields = ProtectedFields();
        foreach (var (_, trait) in TraitsIn(declaring))
            foreach (var given in trait.Fields.Where(field => !field.Tags.IsEmpty))
                fields = [.. fields.Select(held => held.Name == SourceOf(trait, given.Name)[0]
                    ? held with { Tags = held.Tags.AddRange(given.Tags) } : held)];
        return fields;
    }

    /// <summary>The traits that this record of <paramref name="declaring"/> lists, each with its module.</summary>
    public IEnumerable<(BoundModule Module, BoundTraitDecl Trait)> TraitsIn(BoundModule declaring)
    {
        foreach (var listed in Traits)
            if (listed.Type is { } named && declaring.Analysis.ResolvedDeclarationOf(named) is { } found
                && declaring.Declaring(found.Module) is var module && module.Declaration<BoundTraitDecl>(found.Name) is { } trait)
                yield return (module, trait);
    }

    /// <summary>The path in this record that gives the field <paramref name="field"/> of <paramref name="trait"/>.</summary>
    public ImmutableArray<string> SourceOf(BoundTraitDecl trait, string field) =>
        Implementations.Where(block => block.Trait == trait.Name).SelectMany(block => block.Mappings)
            .FirstOrDefault(mapping => mapping.TraitField == field).Source is { IsDefaultOrEmpty: false } source ? source : [field];
}

internal sealed record BoundShapeDecl(
    SyntaxNode Syntax,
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
    public ShapeDeclarationSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as ShapeDeclarationSyntax;
}

/// <summary>An entity. <see cref="IdentityFields"/> are the identity fields as written, when stated; <see cref="Identity"/>
/// is the fields its identity is made of.</summary>
internal sealed record BoundEntityDecl(
    SyntaxNode Syntax,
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
    public EntityDeclarationSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as EntityDeclarationSyntax;
}

internal sealed record BoundUnionDecl(
    SyntaxNode Syntax,
    string Name,
    Visibility Visibility,
    string? Doc,
    ImmutableArray<string> TypeParameters,
    ImmutableArray<BoundVariant> Variants,
    ImmutableArray<BoundTypeRef> TypeCases,
    BoundTransitions? Transitions) : BoundDecl(Syntax, Name, Visibility, Doc)
{
    public UnionDeclarationSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as UnionDeclarationSyntax;

    /// <summary>Whether the union emits as a status column: a closed set of field-less cases that a <c>transitions</c>
    /// block moves, its own or, when <paramref name="governedByAShape"/>, a record's.</summary>
    public bool IsStatusColumn(bool governedByAShape) => TransitionOwnership.IsStatusColumn(this, governedByAShape);

    /// <summary>The states a <c>transitions</c> block over the union moves between: its type cases, then its cases.</summary>
    public IReadOnlyList<string> States => TransitionFacts.StatesOf(this);
}

internal sealed record BoundErrorDecl(SyntaxNode Syntax, string Name, Visibility Visibility, string? Doc, ImmutableArray<BoundVariant> Variants)
    : BoundDecl(Syntax, Name, Visibility, Doc)
{
    public ErrorDeclarationSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as ErrorDeclarationSyntax;

    /// <summary>The union with this error's name and the cases <paramref name="effective"/>: the boundary reads and writes
    /// an error as it does a union.</summary>
    public BoundUnionDecl AsUnion(ImmutableArray<BoundVariant> effective) =>
        new(Syntax, Name, Visibility, Doc, [], effective, [], null);
}

internal sealed record BoundEnumDecl(SyntaxNode Syntax, string Name, Visibility Visibility, string? Doc, ImmutableArray<BoundEnumMember> Members)
    : BoundDecl(Syntax, Name, Visibility, Doc)
{
    public EnumDeclarationSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as EnumDeclarationSyntax;
}

internal sealed record BoundTypeAliasDecl(
    SyntaxNode Syntax,
    string Name,
    Visibility Visibility,
    string? Doc,
    BoundTypeRef Base,
    ImmutableArray<BoundCheck> Checks,
    ImmutableArray<BoundVerify> Verify) : BoundDecl(Syntax, Name, Visibility, Doc)
{
    public TypeAliasDeclarationSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as TypeAliasDeclarationSyntax;

    /// <summary>The alias as a checked type.</summary>
    public CheckedType Checked => CheckedType.Of(this);

    /// <summary>The identity of the kind <paramref name="expected"/>, a row of the alias's <c>verify</c> block, names in
    /// its <c>rejects</c>, read along the alias's chain; null when it names none of the chain's kinds.</summary>
    public string? RowRejectionIdentity(BoundExpectation expected, ModuleAnalysis analysis, RejectionScope scope) =>
        expected.Rejects is { } rejects
            ? WrittenSyntax is { } written
                ? AliasRejectionKinds.RowIdentity(rejects, AliasRejectionKinds.ChainOf(written, analysis.Module, analysis), scope)
                : AliasRejectionKinds.RowIdentity(rejects, [(analysis.Module.Name, this)], scope)
            : null;
}

internal sealed record BoundTraitDecl(SyntaxNode Syntax, string Name, Visibility Visibility, string? Doc, ImmutableArray<BoundField> Fields)
    : BoundDecl(Syntax, Name, Visibility, Doc);

internal sealed record BoundTagDecl(
    SyntaxNode Syntax, string Name, bool Propagates, bool Redacts, ImmutableArray<BoundField> Fields, string? Doc)
    : BoundDecl(Syntax, Name, Visibility.Public, Doc);

/// <summary>A function, including an <c>extern</c> one (<see cref="FunctionKind.Extern"/>, no body).
/// <see cref="Because"/> is its <c>because</c> clause and <see cref="Fulfills"/> the requirements it names.</summary>
internal sealed record BoundFunctionDecl(
    SyntaxNode Syntax,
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
    public ImmutableArray<BoundTag> Tags { get; init; } = [];

    public bool SamplesDecoratedCommand { get; init; }

    /// <summary>A command claim takes the first matching arm, including an arm with no events.</summary>
    public ImmutableArray<(BoundExpr When, ImmutableArray<BoundExpr> Events)> CommandEvents { get; init; } = [];

    private static readonly BoundTypeRef ExternFaultRef = new(
        Synthesis.NoSyntax,
        BoundType.Made("ExternFault", new BoundTypeIdentity.BuiltIn("ExternFault"), [], new SourceLocation(0, 0)))
    {
        Synthesized = true,
        SynthesizedAt = new SourceLocation(0, 0),
    };

    public bool IsExtern => Kind == FunctionKind.Extern;

    public FunctionDeclarationSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as FunctionDeclarationSyntax;

    /// <summary>The rejection channels the function declares, resolved in <paramref name="domains"/>.</summary>
    public ChannelSet ChannelsIn(VariantDomainIndex domains) => RejectionChannels.Of(this, domains);

    /// <summary>Where the function's <c>rejects</c> clause starts, or null when it declares none.</summary>
    public SourceLocation? RejectsClauseLocation => WrittenSyntax?.RejectsClauseLocation;

    /// <summary>The error a call of the function rejects with: the one it declares, or for an extern the error of the
    /// result it answers, else <c>ExternFault</c>; null for a function that rejects with nothing.</summary>
    public TypeName? EffectiveRejects => Synthesized
        ? Rejects.Length > 0 ? Rejects[0].TypeName : null
        : !IsExtern
            ? Rejects.Length > 0 ? Rejects[0].TypeName : null
            : WritesResult ? ReturnType.Arguments[1].TypeName : TypeName.Simple("ExternFault");

    /// <summary>An extern that answers <c>Result&lt;T, E&gt;</c>, whose success a caller reads as a <c>T</c>.</summary>
    public bool WritesResult => !Synthesized && IsExtern && ReturnType is { Head: "Result", Arity: 2 };

    /// <summary>A call of the function answers a result: it declares a rejection, or it is an extern.</summary>
    public bool ReturnsResult => Rejects.Length > 0 || IsExtern;

    /// <summary>The rejection the function declares, as written (<c>A | B</c> for two channels); null for none.</summary>
    public string? RejectsName => Synthesized
        ? Rejects.Length > 0 ? string.Join(" | ", Rejects.Select(channel => channel.Head)) : null
        : WrittenSyntax?.Rejects?.Name;

    /// <summary>The type a call answers on success: the <c>T</c> of an extern that answers <c>Result&lt;T, E&gt;</c>,
    /// else the return type.</summary>
    public BoundTypeRef SuccessType => WritesResult ? ReturnType.Arguments[0] : ReturnType;

    /// <summary>The error type a call rejects with: the one the function declares, or for an extern the <c>E</c> of
    /// the result it answers, else <c>ExternFault</c>; null for a function that rejects with nothing.</summary>
    public BoundTypeRef? EffectiveRejectsType => Synthesized
        ? Rejects.Length > 0 ? Rejects[0] : null
        : !IsExtern
            ? Rejects.Length == 0 ? null
            : Rejects.Length == 1 ? Rejects[0]
            : new BoundTypeRef(Rejects[0].Syntax, null)
        : WritesResult ? ReturnType.Arguments[1]
        : ExternFaultRef;
}

internal sealed record BoundProjectionDecl(
    SyntaxNode Syntax,
    string Name,
    BoundTypeRef EventUnion,
    BoundTypeRef? Rejects,
    BoundBlock Init,
    ImmutableArray<BoundWhenHandler> Handlers,
    ImmutableArray<BoundVerify> Verify) : BoundDecl(Syntax, Name, Visibility.Public, null);

internal sealed record BoundWhenHandler(SyntaxNode Syntax, string Variant, string Binding, BoundBlock Body) : BoundNode(Syntax);

/// <summary>A module constant: <c>const Name: Type = value</c>. <see cref="Tags"/> are the tags written before it.</summary>
internal sealed record BoundConstDecl(
    SyntaxNode Syntax,
    string Name,
    Visibility Visibility,
    string? Doc,
    BoundTypeRef Type,
    ImmutableArray<BoundTag> Tags,
    BoundExpr Value) : BoundDecl(Syntax, Name, Visibility, Doc)
{
    /// <summary>A function of no parameters that returns the constant's value. It has every capability, because
    /// <c>TRULIC2211</c> reports the read of one.</summary>
    public BoundFunctionDecl AsFunction() => new(
        Synthesis.NoSyntax, Name, Visibility, null, FunctionKind.Contextual, [], Type, Tags, [],
        [.. Analysis.Capabilities.Declared], [], [], [],
        new BoundBlock(
            Synthesis.NoSyntax,
            null,
            [new BoundReturn(Synthesis.NoSyntax, Value) { Synthesized = true, SynthesizedAt = Value.Location, SynthesizedEnd = Value.End }],
            null)
        {
            Synthesized = true,
            SynthesizedAt = Value.Location,
            SynthesizedEnd = Value.End,
        },
        [],
        null)
    {
        Synthesized = true,
        SynthesizedAt = Location,
        SynthesizedEnd = End,
    };
}

/// <summary>A declaration kind this binder does not model.</summary>
internal sealed record BoundUnknownDecl(SyntaxNode Syntax) : BoundDecl(Syntax, "", Visibility.Public, null);

internal sealed record BoundField(
    SyntaxNode Syntax, string Name, BoundTypeRef Type, ImmutableArray<BoundTag> Tags, string? Doc, BoundExpr? Default) : BoundNode(Syntax)
{
    public FieldDeclarationSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as FieldDeclarationSyntax;
}

internal sealed record BoundParameter(SyntaxNode Syntax, string Name, BoundTypeRef Type, ImmutableArray<BoundTag> Tags) : BoundNode(Syntax)
{
    public ParameterSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as ParameterSyntax;
}

internal sealed record BoundVariant(SyntaxNode Syntax, string Name, ImmutableArray<BoundField> Fields, string? Doc) : BoundNode(Syntax)
{
    public UnionVariantSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as UnionVariantSyntax;
}

internal sealed record BoundEnumMember(SyntaxNode Syntax, string Name, long Value, string? Alias, string? Doc) : BoundNode(Syntax)
{
    /// <summary>The value written after <c>=</c>, or null when the member takes the next value.</summary>
    public long? Discriminant => Synthesized ? null : (SyntaxView.Of(Syntax) as EnumMemberSyntax)?.Discriminant;

    /// <summary>The text the member reads and writes as: its alias, else its name.</summary>
    public string WireString => Alias ?? Name;
}

internal sealed record BoundImplementation(SyntaxNode Syntax, string Trait, ImmutableArray<(string TraitField, ImmutableArray<string> Source)> Mappings)
    : BoundNode(Syntax);

/// <summary>A <c>check</c>: the <see cref="Condition"/> a value holds, else the rejection <see cref="Rejects"/> names,
/// with its label and <c>because</c> clause.</summary>
internal sealed record BoundCheck(SyntaxNode Syntax, string? Label, BoundExpr Condition, BoundExpr Rejects, string? Because)
    : BoundNode(Syntax)
{
    public CheckClauseSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as CheckClauseSyntax;

    /// <summary>The rejection the check names, or null when its <c>rejects</c> names none.</summary>
    public RejectionForm? RejectionForm => RejectionForms.Resolve(Rejects);

    /// <summary>The rejection is written as a construction, <c>Owner.Kind { … }</c>.</summary>
    public bool RejectsConstruction => Synthesized
        ? HirBinder.Unwrap(Rejects) is BoundRecord or BoundMap
        : WrittenSyntax?.RejectsExpr is ConstructExpressionSyntax;

    /// <summary>The rejection is written as a call, <c>Owner.Kind("…")</c>.</summary>
    public bool RejectsCall => Synthesized
        ? HirBinder.Unwrap(Rejects) is BoundCall
        : WrittenSyntax?.RejectsExpr is CallExpressionSyntax;

    /// <summary>The kind the check rejects with: the last name its <c>rejects</c> names.</summary>
    public string Kind => Synthesized
        ? RejectionForm?.Variant ?? ""
        : TransitionGraph.ResolveVariantName(WrittenSyntax?.RejectsExpr);

    /// <summary>The message the check states: its <c>because</c>, else the text its rejection is built with.</summary>
    public string? Message => AliasRejectionKinds.MessageOf(this);

    /// <summary>The identity of the kind the check rejects with, for the owner <paramref name="owner"/> of the module
    /// <paramref name="module"/>: an inline kind is the owner's own.</summary>
    public string? IdentityIn(string module, string owner, RejectionScope scope) =>
        AliasRejectionKinds.CheckIdentity(Rejects, module, owner, scope);

    /// <summary>The kind the check declares inline: a bare name that no owner qualifies, or null.</summary>
    public string? InlineVariant => RejectionForm is { Owner: null } form && !RejectsConstruction ? form.Variant : null;

    /// <inheritdoc cref="CheckFailureDescriptor.OfAlias"/>
    public CheckFailureDescriptor AliasFailure(CoreIr.CoreCheck core, string name, string? rejectionIdentity = null) =>
        CheckFailureDescriptor.OfAlias(this, core, name, rejectionIdentity);

    /// <inheritdoc cref="CheckFailureDescriptor.OfRecord"/>
    public CheckFailureDescriptor RecordFailure(CoreIr.CoreCheck core, string? rejectionIdentity = null) =>
        CheckFailureDescriptor.OfRecord(this, core, rejectionIdentity);

    /// <summary>The rejection the check names with the owner it resolves to in <paramref name="analysis"/>: an inline
    /// kind with an empty owner; null when the check rejects with a value or names an owner that does not resolve.</summary>
    public (RejectionForm Form, string Owner)? DeclaredOwnerIn(ModuleAnalysis analysis) => RejectionForms.DeclaredOwner(this, analysis);

    /// <summary>The rejection the check names for <paramref name="owner"/>, as a diagnostic writes it
    /// (<c>Owner.Kind</c>), or null when the check names none.</summary>
    public string? SpellingFor(string owner) => RejectionForms.Spelling(this, owner);

    /// <summary>The name written before the kind the check rejects with, such as <c>Errors</c> in
    /// <c>Errors.Bad("…")</c>; null for a bare kind.</summary>
    public string? WrittenErrorOwner => Synthesized ? RejectionForm?.OwnerType : ErrorOwnerOf(WrittenSyntax?.RejectsExpr);

    private static string? ErrorOwnerOf(SyntaxView? rejects) => rejects switch
    {
        CallExpressionSyntax call => ErrorOwnerOf(call.Target),
        ConstructExpressionSyntax { Type.Name: { } name } when name.Split('.') is { Length: >= 2 } parts => parts[parts.Length - 2],
        QualifiedNameExpressionSyntax { Parts.Count: >= 2 } path => path.Parts[path.Parts.Count - 2],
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
internal sealed record BoundExample(SyntaxNode Syntax, string Name, BoundTypeRef? Type, ImmutableArray<BoundFieldInit> Fields, string? Doc)
    : BoundNode(Syntax);

/// <summary>A <c>verify</c> block: its rows, the requirements it <c>fulfills</c>, and its doc comment.</summary>
internal sealed record BoundVerify(SyntaxNode Syntax, string Name, ImmutableArray<BoundVerifyRow> Rows, ImmutableArray<string> Fulfills, string? Doc, string? Because = null)
    : BoundNode(Syntax)
{
    public static string UnexpectedOutcome(BoundVerifyRow row, int step) =>
        $"Step {step} (line {row.Location.Line}) " + (row.Expectation.Rejects is not null
            ? "expected a rejection but succeeded."
            : "rejected, so the next step has no state.");

    /// <summary>Independent entries reconstruct their state without replaying observations or expectations.</summary>
    public IEnumerable<(BoundVerifyRow Row, int Step)> StateStepsBefore(int index)
    {
        var start = index;
        while (start > 0 && Rows[start].ContinuesHistory) start--;
        for (var i = start; i < index; i++)
            if (Rows[i].Query is null)
                yield return (Rows[i], i - start + 1);
    }
}

/// <summary>One row of a <c>verify</c> or <c>forall</c> block: the inputs, each with the slot it binds into, and the
/// expectation; an <c>assert</c> law has no inputs and keeps its condition in <see cref="BoundExpectation.Law"/>. <see cref="Slots"/> lists every slot the row fills in declaration order, including the arguments of a
/// transition row's call.</summary>
internal sealed record BoundVerifyRow(
    SyntaxNode Syntax,
    ImmutableArray<BoundRowInput> Inputs,
    ImmutableArray<BoundRowSlot> Slots,
    BoundExpectation Expectation,
    bool SubjectExplicit,
    bool StartsFromState)
    : BoundNode(Syntax)
{
    public ImmutableArray<BoundExpr> Participants { get; init; } = [];
    public int? GivenCount => WrittenSyntax?.Given?.Count;
    public bool ContinuesHistory => WrittenSyntax?.ContinuesHistory == true;

    public string? Query => WrittenSyntax?.Query;

    public BoundFunctionDecl? ObservationIn(BoundModule module) => Query is { } name
        ? module.DeclarationsOf<BoundFunctionDecl>().FirstOrDefault(f => f.Name == name)
        : null;

    public VerifyRowSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as VerifyRowSyntax;

    /// <summary>The row is an <c>assert</c> law.</summary>
    public bool IsLaw => Expectation.Law is not null;

    /// <summary>The transition a row of a <c>transitions</c> block calls, or null when its first input is no call of a
    /// name.</summary>
    public string? CalledTransition =>
        WrittenSyntax?.TransitionHead()?.Target is NameExpressionSyntax { Name: { } name } ? name : null;

    /// <summary>For each argument of the transition the row calls, the capability a named argument states, or null for
    /// a positional argument; empty when the row calls none.</summary>
    public ImmutableArray<string?> CallArgumentNames =>
        WrittenSyntax is { Inputs.Count: > 0 } row && row.Inputs[0] is CallExpressionSyntax call
            ? [.. call.Arguments.Select(argument => argument is FieldAssignmentSyntax { Path.Count: > 0 } named ? named.Path[0] : null)]
            : [];

    /// <summary>The row folds a list of facts.</summary>
    public bool IsFactSequence =>
        WrittenSyntax is { } row
            ? TransitionFacts.SequenceOf(row) is not null
            : TransitionFacts.SequenceOf(this) is not null;

    /// <summary>A row of facts that states the state it starts from.</summary>
    public bool HasFromState =>
        WrittenSyntax is { } row
            ? TransitionFacts.FromStateOf(row) is not null
            : TransitionFacts.FromStateOf(this) is not null;

    /// <summary>Each expression that the row evaluates. The state that a row of facts starts from is none in a block
    /// that governs the whole record, where the row cannot name one.</summary>
    public IEnumerable<BoundNode> Roots(bool wholeRecord)
    {
        var skipFromState = wholeRecord && HasFromState;
        for (var i = 0; i < Inputs.Length; i++)
            if (!skipFromState || i != 1)
                yield return Inputs[i].Value;
        foreach (var participant in Participants)
            yield return participant;
        if (Expectation.Equality is { } equality) yield return equality;
        if (Expectation.Law is { } law) yield return law;
        if (Expectation.Rejects is { } rejects) yield return rejects;
        foreach (var emitted in Expectation.Emits ?? [])
            yield return emitted;
        foreach (var item in Expectation.PatternItems ?? [])
        {
            if (item.Field is { } field) yield return field;
            if (item.Predicate is { } predicate) yield return predicate;
        }
    }

    /// <summary>The slot of a written input, by the input's syntax.</summary>
    public BoundRowSlot? SlotOf(SyntaxNode input)
    {
        foreach (var candidate in Inputs)
            if (ReferenceEquals(candidate.Syntax, input))
                return candidate.Slot;
        return null;
    }

    /// <summary>The slot of a written input, by the input's syntax view.</summary>
    public BoundRowSlot? SlotOf(SyntaxView input) => SlotOf(input.Node);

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

/// <summary>An input of a verify row. <see cref="WrittenValue"/> is the value's syntax without the label of a named
/// input.</summary>
internal sealed record BoundRowInput(SyntaxNode Syntax, BoundExpr Value, BoundRowSlot? Slot) : BoundNode(Syntax)
{
    public SyntaxNode WrittenValue =>
        !Synthesized && SyntaxView.Of(Syntax) is FieldAssignmentSyntax { Value: { } value } ? value.Node : Syntax;
}

internal enum BoundRowSlotKind
{
    Parameter,
    Receiver,
    Capability,
}

/// <summary>The parameter, receiver, or capability a row input binds into.</summary>
internal sealed record BoundRowSlot(string Name, BoundRowSlotKind Kind, WrittenType? Declared, BoundType? Type);

/// <summary>What a row expects: a value (<see cref="Comparison"/> with <see cref="Equality"/>), an <c>is { … }</c>
/// pattern or a rejection; a success expectation may also state the emitted events.</summary>
internal sealed record BoundExpectation(
    SyntaxNode Syntax,
    BoundExpr? Equality,
    string Comparison,
    ImmutableArray<BoundExpectationItem>? PatternItems,
    BoundExpr? Rejects,
    ImmutableArray<BoundExpr>? Emits) : BoundNode(Syntax)
{
    public bool NeverRejects { get; init; }
    public bool ObservesRejection => NeverRejects || Rejects is not null;
    public VerifyExpectationSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as VerifyExpectationSyntax;

    /// <summary>The Boolean condition of an <c>assert</c> law, which applies the subject itself; null for every other
    /// row. A law has no inputs and no compared value.</summary>
    public BoundExpr? Law { get; init; }

    /// <summary>The expected rejection and events whose braces hold <c>is { … }</c> items.</summary>
    public IEnumerable<BoundRecord> ExpectedPayloads =>
        (Rejects is { } rejects ? [rejects] : Enumerable.Empty<BoundExpr>())
            .Concat(Emits ?? [])
            .Select(HirBinder.Unwrap)
            .OfType<BoundRecord>()
            .Where(record => !record.Items.IsEmpty);

    /// <summary>The items of the pattern the row expects and of each payload it expects.</summary>
    public IEnumerable<BoundExpectationItem> ExpectedItems =>
        (PatternItems ?? []).Concat(ExpectedPayloads.SelectMany(payload => payload.Items));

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

    /// <summary>The expected value as the canonical CST printer spells it, or null when the row expects no value.</summary>
    public string? EqualitySpelling => Equality is { } value
        ? (value.Synthesized ? value.Spelling : SyntaxSpelling.Spell(value.Syntax))
        : null;

    /// <summary>The kind a <c>rejects</c> expectation names, or null when the row expects no rejection.</summary>
    public string? RejectsKind => Rejects is { } rejects
        ? (rejects.Synthesized ? TransitionGraph.ResolveVariantName(rejects) : TransitionGraph.ResolveVariantName(SyntaxView.Of(rejects.Syntax)))
        : null;

    /// <summary>The row expects the transition to reject as not allowed from its state.</summary>
    public bool RejectsNotAllowed => Rejects is { } rejects && TransitionRejections.NamesNotAllowed(rejects);
}

internal sealed record BoundExpectationItem(SyntaxNode Syntax, BoundFieldInit? Field, BoundExpr? Predicate, ImmutableArray<string>? BoundPath)
    : BoundNode(Syntax)
{
    public FieldExpectationSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as FieldExpectationSyntax;

    /// <summary>The value a field item expects, as the canonical CST printer spells it; null for a predicate.</summary>
    public string? ValueSpelling => WrittenSyntax is { } written
        ? (written.Value is { } value ? SyntaxSpelling.Spell(value) : null)
        : Field?.Value.Spelling;

    /// <summary>The predicate item as the canonical CST printer spells it; null for a field item.</summary>
    public string? PredicateSpelling => WrittenSyntax is { } written
        ? (written.Predicate is { } predicate ? SyntaxSpelling.Spell(predicate) : null)
        : Predicate?.Spelling;
}

/// <summary>A <c>forall</c> block: typed binders, the <c>where</c> filter, and the rows that hold for every binding.</summary>
internal sealed record BoundForall(
    SyntaxNode Syntax,
    string Name,
    ImmutableArray<BoundForallBinding> Bindings,
    BoundExpr? Where,
    ImmutableArray<BoundVerifyRow> Rows,
    ImmutableArray<string> Fulfills,
    string? Doc, string? Because = null) : BoundNode(Syntax);

/// <summary>A <c>forall</c> binder. <see cref="Declared"/> is its type as written or inherited from the parameter of the
/// same name; <see cref="Type"/> is that type bound, or the one type its uses give it. <see cref="UsedAtTwoTypes"/>
/// holds when its uses give it two types that are not one.</summary>
internal sealed record BoundForallBinding(SyntaxNode Syntax, string Name, ScopeType? Declared, BoundType? Type, bool UsedAtTwoTypes)
    : BoundNode(Syntax)
{
    public ForallBindingSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as ForallBindingSyntax;

    /// <summary>The type written for the binder, or null when it states none.</summary>
    public BoundTypeRef? WrittenType => WrittenSyntax?.Type is { } written
        ? new BoundTypeRef(written.Node, Type)
        : null;

    /// <summary>The type written for the binder, or null when it states none.</summary>
    public string? TypeSpelling => WrittenType?.Spelling;

    /// <summary>The declared type of the binder, or its written type when unanalysed; null when neither is set.</summary>
    public ScopeType? DeclaredOrWritten => Declared ?? WrittenType?.AsScopeType;
}

/// <summary>A <c>transitions</c> block of a shape, an entity, or a union.</summary>
internal sealed record BoundTransitions(
    SyntaxNode Syntax,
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
    public TransitionsBlockSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as TransitionsBlockSyntax;

    /// <summary>Whether this block is a decorating block that was refused by <see cref="TransitionDecoration.Check"/>.</summary>
    public bool RefusedDecoration { get; init; }

    /// <summary>Whether the union's block that this decorating block takes over rejects with an error channel.</summary>
    public bool HasLentError { get; init; }

    /// <summary>The name of the error union lent by the decorated union, or empty string when unresolved, or null when none.</summary>
    public string? LentErrorUnion { get; init; }

    /// <summary>The declaring module of <see cref="LentErrorUnion"/>, if resolved.</summary>
    public string? LentErrorModule { get; init; }

    /// <summary>Whether the block lowers to an <c>Initial</c> record its <c>init</c> seeds, for an owner with
    /// <paramref name="typeParams"/>.</summary>
    public bool GeneratesInitial(IReadOnlyList<string> typeParams) => TransitionOwnership.GeneratesInitial(this, typeParams);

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
        TransitionOwners.CommandTarget(host, this, entry);

    /// <summary>The target the branch table and the call record of <paramref name="group"/>, a <c>handles</c> group of
    /// this block, are keyed by, under the owner <paramref name="host"/>.</summary>
    public static string FactTarget(string host, BoundHandlesGroup group) =>
        TransitionOwners.FactTarget(host, group);

    /// <summary>Where <paramref name="arrow"/>, an arrow of <paramref name="entry"/>, is recorded.</summary>
    public (SourceLocation Location, SourceLocation? End) ArrowSite(BoundTransitionEntry entry, BoundTransitionArrow arrow)
    {
        if (!arrow.Inherited)
            return (arrow.Location, arrow.End);
        var hasClauses = entry.Arrows.Any(a => a.HasClausesOrLinks);
        var isPlain = arrow.Checks.IsEmpty && arrow.Updates.IsEmpty && arrow.Events.IsEmpty;
        return (hasClauses ? entry.Location : Location, isPlain ? null : entry.End);
    }

    /// <summary>The author's error a transition's check or <c>otherwise</c> rejects with, read in
    /// <paramref name="analysis"/>.</summary>
    public VariantDomain? ErrorIn(ModuleAnalysis analysis) => TransitionRejections.BlockError(this, analysis);

    /// <summary>For a decorating block, the error of the union transitions it takes over, read in
    /// <paramref name="analysis"/>; null when they reject with none.</summary>
    public VariantDomain? LentErrorIn(ModuleAnalysis analysis) => TransitionRejections.LentError(this, analysis);

    /// <summary>Whether the block's owner, with the type parameters <paramref name="typeParams"/>, gets a command
    /// union.</summary>
    public bool GeneratesCommands(IReadOnlyList<string> typeParams) => TransitionOwnership.GeneratesCommands(this, typeParams);

    /// <summary>The slot the positional argument <paramref name="position"/> of the transition call <paramref name="row"/>
    /// makes fills, under the owner <paramref name="host"/>: the transition the call names, else one of that name.</summary>
    public (string Name, RowSlotKind Kind)? PositionalCallSlot(string host, BoundVerifyRow row, int position)
    {
        var caps = CapabilitiesInForce.IsDefaultOrEmpty ? Capabilities : CapabilitiesInForce;
        if (Decorating)
        {
            var idx = IndexCalledBy(row);
            var lent = idx >= 0 && idx < Lent.Length ? Lent[idx] : null;
            return HirTyping.PositionalRowSlot(
                host, isCreation: false, lent is null ? null : [.. lent.Parameters.Select(p => p.Name)], caps, position);
        }
        var entry = EntryCalledBy(row);
        return HirTyping.PositionalRowSlot(
            host, entry is { IsCreation: true }, entry is null ? null : [.. entry.Parameters.Select(p => p.Name)], caps, position);
    }

    /// <summary>The operation index in this block (and <see cref="CoreIr.CoreStateMachine.Operations"/>)
    /// that <paramref name="row"/> calls, or -1 when the row calls no transition of this block.</summary>
    public int IndexCalledBy(BoundVerifyRow row) => IndexCalledBy(row, fallback: true);

    internal int IndexCalledBy(BoundVerifyRow row, bool fallback)
    {
        if (row.CalledTransition is null)
            return -1;
        var positional = PositionalArgCount(row);
        var caps = CapabilitiesInForce.IsDefaultOrEmpty ? Capabilities : CapabilitiesInForce;
        if (Decorating)
        {
            var idx = MatchIndex(
                Lent.Length,
                i => Lent[i].Name,
                i => 1 + Lent[i].Parameters.Length,
                row.CalledTransition,
                positional,
                caps.Length);
            return idx >= 0 || !fallback ? idx : FirstIndexNamed(Lent.Length, i => Lent[i].Name, row.CalledTransition);
        }
        var entryIdx = MatchIndex(
            Entries.Length,
            i => Entries[i].Name,
            i => (Entries[i].IsCreation ? 0 : 1) + Entries[i].Parameters.Length,
            row.CalledTransition,
            positional,
            caps.Length);
        return entryIdx >= 0 || !fallback ? entryIdx : FirstIndexNamed(Entries.Length, i => Entries[i].Name, row.CalledTransition);
    }

    /// <summary>The transition that <paramref name="row"/> calls with parameter labels, which a row does not take: the one
    /// of that name that has a label. Of more than one, the one that has each label, then the one that takes this count
    /// of values, then the first. -1 when the labels name none.</summary>
    internal int IndexLabelledBy(BoundVerifyRow row)
    {
        var capabilities = CapabilitiesInForce.IsDefaultOrEmpty ? Capabilities : CapabilitiesInForce;
        var names = row.CallArgumentNames;
        var labels = names.Where(name => name is not null && !capabilities.Contains(name, StringComparer.Ordinal)).ToList();
        if (labels.Count == 0)
            return -1;
        var passed = names.Length - names.Count(name => name is not null && capabilities.Contains(name, StringComparer.Ordinal));
        List<string> ParametersAt(int i) =>
            [.. Decorating ? Lent[i].Parameters.Select(p => p.Name) : Entries[i].Parameters.Select(p => p.Name)];
        var found = Enumerable.Range(0, Decorating ? Lent.Length : Entries.Length)
            .Where(i => string.Equals(Decorating ? Lent[i].Name : Entries[i].Name, row.CalledTransition, StringComparison.Ordinal)
                && labels.Exists(label => ParametersAt(i).Contains(label!)))
            .OrderByDescending(i => labels.TrueForAll(label => ParametersAt(i).Contains(label!)))
            .ThenByDescending(i => (Decorating || !Entries[i].IsCreation ? 1 : 0) + ParametersAt(i).Count == passed)
            .ToList();
        return found.Count > 0 ? found[0] : -1;
    }

    /// <summary>The lent transition called by <paramref name="call"/> in a verify or forall row.</summary>
    internal BoundLentTransition? LentCalledBy(CallExpressionSyntax call)
    {
        if (!Decorating || call.Target is not NameExpressionSyntax { Name: { } name })
            return null;
        var positional = 0;
        foreach (var argument in call.Arguments)
            if (argument is not FieldAssignmentSyntax)
                positional++;
        var caps = CapabilitiesInForce.IsDefaultOrEmpty ? Capabilities : CapabilitiesInForce;
        var idx = MatchIndex(
            Lent.Length,
            i => Lent[i].Name,
            i => 1 + Lent[i].Parameters.Length,
            name,
            positional,
            caps.Length);
        return idx >= 0 ? Lent[idx] : null;
    }

    private static int PositionalArgCount(BoundVerifyRow row)
    {
        if (row.Inputs.Length == 0 || HirBinder.Unwrap(row.Inputs[0].Value) is not BoundCall call)
            return 0;
        var count = 0;
        foreach (var arg in call.Arguments)
            if (HirBinder.Unwrap(arg) is not BoundFieldInit)
                count++;
        return count;
    }

    private static int MatchIndex(
        int count, Func<int, string> nameOf, Func<int, int> leastOf, string name, int positional, int capabilityCount)
    {
        var named = new List<int>();
        for (var i = 0; i < count; i++)
            if (string.Equals(nameOf(i), name, StringComparison.Ordinal))
                named.Add(i);
        if (named.Count <= 1)
            return named.Count == 1 ? named[0] : -1;

        var exact = named.FindAll(i => leastOf(i) == positional);
        if (exact.Count > 0)
            return exact.Count == 1 ? exact[0] : -1;
        var withCapabilities = named.FindAll(i =>
            positional > leastOf(i) && positional <= leastOf(i) + capabilityCount);
        return withCapabilities.Count == 1 ? withCapabilities[0] : -1;
    }

    private static int FirstIndexNamed(int count, Func<int, string> nameOf, string name)
    {
        for (var i = 0; i < count; i++)
            if (string.Equals(nameOf(i), name, StringComparison.Ordinal))
                return i;
        return -1;
    }

    public bool EmitsFor(BoundVerifyRow row)
    {
        var index = IndexCalledBy(row);
        return index >= 0 && (Decorating ? Lent[index].Emits : Entries[index].Emits);
    }

    /// <summary>The transition of this block the call <paramref name="row"/> makes names: the transition the call names,
    /// else one of that name; null when the row calls none.</summary>
    public BoundTransitionEntry? EntryCalledBy(BoundVerifyRow row)
    {
        if (Decorating || row.CalledTransition is null)
            return null;
        var idx = IndexCalledBy(row);
        return idx >= 0 && idx < Entries.Length ? Entries[idx] : null;
    }

    /// <summary>The parameter that argument <paramref name="argument"/> of the call <paramref name="row"/> makes binds,
    /// or null for the from-state, a capability, or a call of no transition. The from-state comes first unless the
    /// transition creates.</summary>
    public BoundParameter? ParameterPassedBy(BoundVerifyRow row, int argument)
    {
        if (row.Inputs.Length == 0 || HirBinder.Unwrap(row.Inputs[0].Value) is not BoundCall call
            || argument < 0 || argument >= call.Arguments.Length)
            return null;
        var index = IndexCalledBy(row, fallback: false);
        if (index < 0)
            return null;
        var (parameters, fromState) = Decorating
            ? (Lent[index].BoundParameters, 1)
            : (Entries[index].Parameters, Entries[index].IsCreation ? 0 : 1);
        if (HirBinder.Unwrap(call.Arguments[argument]) is BoundFieldInit { IsMapEntry: false, Path.Length: 1 } named)
            return parameters.FirstOrDefault(parameter => parameter.Name == named.Path[0]);
        var at = argument - fromState;
        return at >= 0 && at < parameters.Length ? parameters[at] : null;
    }

    /// <summary>The <c>handles</c> group whose facts the fact-sequence row <paramref name="row"/> folds, with unions read
    /// from <paramref name="module"/> and <paramref name="modules"/>.</summary>
    public BoundHandlesGroup? FactGroupOf(
        BoundVerifyRow row, ModuleAnalysis analysis, Syntax.ParsedModule module, IReadOnlyList<Syntax.ParsedModule> modules) =>
        TransitionFacts.SequenceOf(row) is { } sequence
            ? TransitionFacts.GroupOf(this, sequence, analysis, TransitionFacts.UnionsIn(module, modules))
            : null;

    /// <summary>The states of <paramref name="union"/>, the union the block moves, that no transition leaves.</summary>
    public IReadOnlyList<string> FinalStatesOf(BoundTypeDeclaration union, ModuleAnalysis analysis) =>
        TransitionGraph.Of(this, (UnionDeclarationSyntax)union.Declaration, TransitionTargets.EnteredCasesOf(analysis)).FinalStates;

    /// <summary>The block holds the transitions it takes over from the union it decorates.</summary>
    public bool HoldsLent => Decorating;

    /// <summary>The states of <paramref name="union"/>, the union the block moves, that the block starts in.</summary>
    public IReadOnlyList<string> StartStatesOf(BoundTypeDeclaration union, ModuleAnalysis analysis) =>
        TransitionGraph.Of(this, (UnionDeclarationSyntax)union.Declaration, TransitionTargets.EnteredCasesOf(analysis)).StartStates;

    /// <summary>Where the block's <c>init</c> is written, or null when it states none.</summary>
    public SourceLocation? InitLocation => WrittenSyntax?.InitLocation;

    /// <summary>Where the block's <c>init</c> is written, else where the block is.</summary>
    public SourceLocation InitSite => InitLocation ?? Location;

    /// <summary>Where a link of <paramref name="arrow"/>, an arrow of <paramref name="entry"/>, is reported: the arrow
    /// as written, or for an arrow a decorating block took over, the entry that adds its clauses, else the block.</summary>
    public SourceLocation SiteOf(BoundTransitionEntry entry, BoundTransitionArrow arrow) =>
        !arrow.Inherited ? arrow.Location
        : entry.Arrows.Any(a => a.HasClausesOrLinks) ? entry.Location
        : Location;

    /// <summary>The name <paramref name="entry"/> is told apart by among the block's transitions of its name: the
    /// name, with its position in the block when another transition shares it.</summary>
    public string OverloadName(BoundTransitionEntry entry) => TransitionChains.OverloadName(this, entry);

    /// <summary>The owner an arrow of <paramref name="entry"/> is keyed by under the owner <paramref name="host"/>: for
    /// a transition the block takes over from <paramref name="governed"/>, the union's own transition under the union's
    /// target.</summary>
    public string ChainOwnerOf(string host, BoundTransitionEntry entry, (BoundUnionDecl Union, string Target)? governed)
    {
        if (Decorating && governed is { Union.Transitions: { } own })
        {
            var matched = Lent.FirstOrDefault(lent =>
                lent.LentFrom >= 0 && lent.LentFrom < own.Entries.Length
                && ReferenceEquals(own.Entries[lent.LentFrom].Syntax, entry.Syntax));
            if (matched is not null)
                return TransitionChains.ChainOwner(governed.Value.Target, own, own.Entries[matched.LentFrom]);
        }
        return TransitionChains.ChainOwner(host, this, entry);
    }

    /// <summary>The block as a page shows it: for a decorating block over <paramref name="stateUnion"/>, each
    /// transition of the union it takes over, with the union's arrows and the checks, updates and links the block adds
    /// to them, and with <paramref name="creation"/> the union's creations too; this block for any other.</summary>
    public BoundTransitions Displayed(BoundUnionDecl? stateUnion, bool creation = false)
    {
        if (!Decorating || stateUnion?.Transitions is not { } own || ReferenceEquals(own, this))
            return this;
        var mineByAt = new Dictionary<int, BoundLentTransition>(Lent.Length);
        foreach (var lent in Lent)
            if (lent.LentFrom >= 0)
                mineByAt[lent.LentFrom] = lent;
        var entries = ImmutableArray.CreateBuilder<BoundTransitionEntry>();
        for (var at = 0; at < own.Entries.Length; at++)
        {
            var union = own.Entries[at];
            if (union.IsCreation)
            {
                if (creation)
                    entries.Add(union);
                continue;
            }
            if (!mineByAt.TryGetValue(at, out var lent))
                continue;
            var addedChecks = lent.Clauses?.Checks ?? [];
            var addedUpdates = lent.Clauses?.Updates ?? [];
            var addedFulfills = lent.Clauses?.Fulfills ?? [];
            var arrows = union.Arrows.Select(from =>
                new BoundTransitionArrow(
                    from.Syntax, from.Sources, from.SourcePatterns, from.Target, from.Guard,
                    [.. from.Checks, .. addedChecks],
                    addedUpdates,
                    [.. from.Fulfills, .. addedFulfills],
                    from.Rationale, from.FromInit, from.FromAny)
                {
                    Events = [.. from.Events, .. lent.Clauses?.Events ?? []],
                    Inherited = from.Inherited,
                    ClauseCopy = from.ClauseCopy,
                });
            entries.Add(new BoundTransitionEntry(
                union.Syntax, lent.Name, lent.BoundParameters, [.. arrows], null,
                lent.Doc, lent.Rationale, union.OtherwiseRejects, null, null));
        }
        return this with { Entries = entries.ToImmutable() };
    }

    /// <summary>Where the <c>otherwise</c> of <paramref name="entry"/> is written, or null when it has none.</summary>
    public static (SourceLocation Location, SourceLocation? End)? OtherwiseSite(BoundTransitionEntry entry) =>
        !entry.Synthesized && SyntaxView.Of(entry.Syntax) is TransitionSyntax { OtherwiseRejects: { } otherwise } written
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
    public bool UnionEmits { get; init; }
    public bool Emits => UnionEmits || Clauses is { Events.IsEmpty: false };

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
    SyntaxNode Syntax,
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
    public bool IsCreation => Arrows.Length > 0 && Arrows.All(a => a.FromInit);

    public bool Emits => Arrows.Any(a => !a.Events.IsEmpty) || Clauses is { Events.IsEmpty: false };

    /// <summary>Whether an earlier arrow of the transition already takes every state <paramref name="arrow"/> takes from
    /// <paramref name="source"/>.</summary>
    public bool ArmShadowed(BoundTransitionArrow arrow, string source) =>
        TransitionChains.ArmShadowed(this, arrow, source);

    /// <summary>The sources the transition's <c>otherwise</c> rejects: each state no arrow takes whole.</summary>
    public IReadOnlyList<string> OpenSources => TransitionChains.OpenSources(this);

    /// <summary>The arrows of the transition that leave <paramref name="source"/>, in order.</summary>
    public IReadOnlyList<BoundTransitionArrow> Chain(string source) => TransitionChains.Chain(this, source);

    /// <summary>Whether earlier arrows of the transition take every source <paramref name="arrow"/> takes.</summary>
    public bool Shadowed(BoundTransitionArrow arrow) => TransitionChains.Shadowed(this, arrow);

    /// <summary>The transition is one a decorating block takes over from the union it decorates.</summary>
    public bool IsLent { get; init; }

    /// <summary>The head pattern of a fact binds a name.</summary>
    public bool HeadBinds =>
        !Synthesized && SyntaxView.Of(Syntax) is FactSyntax fact
            ? TransitionPatterns.Binds(fact.HeadPattern)
            : TransitionPatterns.Binds(HeadPattern);
}

/// <summary>One arrow <c>Sources =&gt; Target</c>: its guard, checks, field updates, rationale and <c>fulfills</c> links.</summary>
internal sealed record BoundTransitionArrow(
    SyntaxNode Syntax,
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
    public ImmutableArray<BoundExpr> Events { get; init; } = [];
    public bool HasClausesOrLinks => !Checks.IsEmpty || !Updates.IsEmpty || !Fulfills.IsEmpty || !Events.IsEmpty;
    public IEnumerable<BoundExpr> WrittenValues => Updates.Select(u => u.Value).Concat(Events);
    public bool IsUnchanged => Target is null;

    /// <summary>The arrow is one of a union's that a decorating block took over, in a module bound after its
    /// decorations were folded in.</summary>
    public bool Inherited { get; init; }

    /// <summary>The arrow holds a copy of a decorating block's clauses, not the clauses as written.</summary>
    public bool ClauseCopy { get; init; }

    public TransitionArrowSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as TransitionArrowSyntax;

    /// <summary>The sources a chain of the arrow's transition keys it by: <c>init</c>, <c>_</c>, or each state it leaves.</summary>
    public IEnumerable<string> ChainSources => TransitionChains.SourcesOf(this);

    /// <summary>The state the arrow's target names as written, or null for an arrow that leaves the state unchanged.</summary>
    public string? TargetState => WrittenSyntax is { } written
        ? (written.TargetVariant is { } target ? TransitionGraph.ResolveVariantName(target) : null)
        : Target is { } bound ? TransitionGraph.ResolveVariantName(bound) : null;

    /// <summary>The pattern the arrow takes <paramref name="state"/> with, as the canonical CST printer spells it; null
    /// when it writes none for that state.</summary>
    public string? SourceSpelling(string state) =>
        TransitionPatterns.SourceFor(this, state) is { } pattern
            ? (pattern.Synthesized ? pattern.Spelling : SyntaxSpelling.Spell(pattern.Syntax))
            : WrittenSourceFor(state) is { } written ? SyntaxSpelling.Spell(written) : null;

    /// <summary>As <see cref="SourceSpelling"/>, for a pattern that binds a name; null for any other.</summary>
    public string? BindingSourceSpelling(string state) =>
        TransitionPatterns.SourceFor(this, state) is { } pattern
            && (TransitionPatterns.Binds(pattern) || (!pattern.Synthesized && TransitionPatterns.Binds(pattern.View)))
                ? (pattern.Synthesized ? pattern.Spelling : SyntaxSpelling.Spell(pattern.Syntax))
                : WrittenSourceFor(state) is { } written && TransitionPatterns.Binds(written)
                    ? SyntaxSpelling.Spell(written)
                    : null;

    private SyntaxView? WrittenSourceFor(string state)
    {
        if (WrittenSyntax is not { } written)
            return null;
        var sources = written.Sources;
        for (var i = 0; i < sources.Count; i++)
        {
            if (TransitionPatterns.StateName(sources[i]) != state)
                continue;
            return sources[i] is NamePatternSyntax or NameExpressionSyntax or CasePatternSyntax { Parts.Count: 1 }
                ? null
                : sources[i];
        }
        return null;
    }

    /// <summary>The arrow only moves the state: no guard, check or update, and a target that names a state
    /// <paramref name="entered"/> does not read as a type case.</summary>
    public bool IsPlain(TransitionTargets.EnteredCases entered) => TransitionChains.IsPlain(this, cases: entered);
}

/// <summary>A <c>never</c> entry, with its <c>because</c> clause.</summary>
internal sealed record BoundNeverTransition(
    SyntaxNode Syntax, ImmutableArray<string> Sources, string Target, string? Because, bool Ever, bool FromInit) : BoundNode(Syntax);

/// <summary>A <c>handles</c> group of facts. <see cref="ChannelType"/> is the declared type of the error its facts reject
/// with, when they name one.</summary>
internal sealed record BoundHandlesGroup(SyntaxNode Syntax, BoundTypeRef Union, ImmutableArray<BoundTransitionEntry> Facts, BoundType? ChannelType)
    : BoundNode(Syntax)
{
    public ImmutableArray<string> Key { get; init; } = [];
    public ImmutableArray<string> Identity { get; init; } = [];
    public bool CanCreate => Facts.Any(f => f.Arrows.Any(a => a.FromInit));
    public bool ReturnsOutcome => Emits || CanCreate;
    public bool Emits => Facts.Any(f => f.Emits);

    /// <summary>Whether an earlier arrow of any fact of the case <paramref name="fact"/> already takes every state
    /// <paramref name="arrow"/> takes from <paramref name="state"/>, or from any state when it is null.</summary>
    public bool FactArmShadowed(string fact, BoundTransitionArrow arrow, string? state) =>
        TransitionChains.FactArmShadowed(this, fact, arrow, state);

    /// <summary>The error the group's facts reject with, read in <paramref name="analysis"/>; null when they reject with
    /// none.</summary>
    public VariantDomain? ErrorIn(ModuleAnalysis analysis) => TransitionRejections.FactError(this, analysis);

    /// <summary>The cases the group's facts name, each once, in order.</summary>
    public IReadOnlyList<string> VariantsNamed => TransitionFacts.VariantsNamed(this);

    /// <summary>The states <paramref name="arrow"/>, an arrow of the fact <paramref name="fact"/>, takes that no earlier
    /// arrow of the case takes, among <paramref name="states"/> for an arrow from any state.</summary>
    public IReadOnlyList<string> FactArmSources(string fact, BoundTransitionArrow arrow, IReadOnlyList<string>? states) =>
        TransitionChains.FactArmSources(this, fact, arrow, states);

    /// <summary>The owner the arrows of the fact <paramref name="fact"/> are keyed by under the owner
    /// <paramref name="host"/>.</summary>
    public string FactChainOwner(string host, string fact) => TransitionChains.FactChainOwner(host, this, fact);
}

internal sealed record BoundImport(SyntaxNode Syntax, string Module, string? Alias, ImmutableArray<string> Types) : BoundNode(Syntax)
{
    /// <summary>The spellings a qualified name of the imported module starts with: its path, its alias and its last
    /// segment, each once.</summary>
    public IReadOnlyList<string> Qualifiers =>
        !Synthesized && SyntaxView.Of(Syntax) is ImportSyntax written
            ? ImportBindings.QualifiersOf(written)
            : QualifiersFrom(Alias, Module);

    private static List<string> QualifiersFrom(string? alias, string modulePath)
    {
        var qualifiers = new List<string>(3);
        void Add(string? spelling)
        {
            if (!string.IsNullOrEmpty(spelling) && !qualifiers.Contains(spelling!, StringComparer.Ordinal))
                qualifiers.Add(spelling!);
        }

        Add(alias);
        if (!string.IsNullOrEmpty(modulePath))
        {
            var dot = modulePath.LastIndexOf('.');
            Add(dot < 0 ? modulePath : modulePath.Substring(dot + 1));
            Add(modulePath);
        }
        return qualifiers;
    }
}
