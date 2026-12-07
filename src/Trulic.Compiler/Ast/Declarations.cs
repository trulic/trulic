namespace Trulic.Compiler.Ast;

// ---------------------------------------------------------------------------
// Module
// ---------------------------------------------------------------------------

public record ModuleDecl(
    string Name,
    IReadOnlyList<ImportDecl> Imports,
    IReadOnlyList<AstNode> Declarations,
    RationaleBlock? Rationale,
    SourceLocation Location,
    bool IsExtern = false
) : AstNode(Location)
{
    /// <summary>
    /// The host C# implementation file(s) bound to this <c>extern module</c>
    /// via an <c>impl "…"</c> clause, relative to the declaring <c>.trulic</c>
    /// file. Empty when no clause is present. Only meaningful on extern modules
    /// (ADR-0005). The verify pipeline compiles these into its in-memory
    /// compilation and purity-checks them; the C# compiler enforces that the
    /// emitted partial declarations are implemented here.
    /// </summary>
    public IReadOnlyList<string> ImplPaths { get; init; } = Array.Empty<string>();
}

public record ImportDecl(
    string ModulePath,
    string? Alias,
    IReadOnlyList<string> TypeList,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Rationale
// ---------------------------------------------------------------------------

public record RationaleBlock(
    string Text,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Type alias  (e.g. type Money: Decimal  check ...)
// ---------------------------------------------------------------------------

public record TypeAliasDecl(
    string Name,
    TypeRef BaseType,
    IReadOnlyList<CheckClause> Checks,
    DocComment? Doc,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>Who can reach the declaration (#1247).</summary>
    public Visibility Visibility { get; init; } = Visibility.Public;

    public IReadOnlyList<VerifyBlock> VerifyBlocks { get; init; } = Array.Empty<VerifyBlock>();
}

// ---------------------------------------------------------------------------
// Shape
// ---------------------------------------------------------------------------

public record ShapeDecl(
    string Name,
    IReadOnlyList<string> TypeParams,
    IReadOnlyList<TypeRef> TraitImpls,
    IReadOnlyList<FieldDecl> Fields,
    IReadOnlyList<CheckClause> Checks,
    TransitionsBlock? Transitions,
    IReadOnlyList<ExampleBlock> Examples,
    IReadOnlyList<TagApplication> Tags,
    IReadOnlyList<ImplementBlock> ImplementBlocks,
    DocComment? Doc,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>Who can reach the declaration (#1247).</summary>
    public Visibility Visibility { get; init; } = Visibility.Public;
}

// ---------------------------------------------------------------------------
// Entity
// ---------------------------------------------------------------------------

/// <summary>
/// A shape that has identity. Equality and hashing are based on the identity field(s).
/// The optional <see cref="ExplicitIdentityFields"/> clause lists the identity fields explicitly.
/// When absent the compiler resolves identity by convention (field named "Id" or "{EntityName}Id").
/// </summary>
public record EntityDecl(
    string Name,
    IReadOnlyList<string> TypeParams,
    IReadOnlyList<TypeRef> TraitImpls,
    IReadOnlyList<FieldDecl> Fields,
    IReadOnlyList<CheckClause> Checks,
    TransitionsBlock? Transitions,
    IReadOnlyList<ExampleBlock> Examples,
    IReadOnlyList<TagApplication> Tags,
    IReadOnlyList<ImplementBlock> ImplementBlocks,
    IReadOnlyList<string>? ExplicitIdentityFields,
    DocComment? Doc,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>Who can reach the declaration (#1247).</summary>
    public Visibility Visibility { get; init; } = Visibility.Public;
}



public record UnionDecl(
    string Name,
    IReadOnlyList<string> TypeParams,
    IReadOnlyList<UnionVariant> Variants,
    DocComment? Doc,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>Who can reach the declaration (#1247).</summary>
    public Visibility Visibility { get; init; } = Visibility.Public;

    /// <summary>
    /// The existing types the union lists as its cases, in the order written:
    /// <c>union Payment(Card, Invoice)</c> (#1241, D8). A type case is named
    /// by its type as written. Empty for a union of inline cases only;
    /// <see cref="Variants"/> holds the inline cases, and a union may have
    /// both (D8a).
    /// </summary>
    public IReadOnlyList<TypeRef> TypeCases { get; init; } = [];

    /// <summary>The union's own <c>transitions { … }</c> block, whose state is
    /// the whole union value (<see cref="TransitionsBlock.TargetField"/> is
    /// null). Null when the union declares none.</summary>
    public TransitionsBlock? Transitions { get; init; }
}

public record UnionVariant(
    string Name,
    IReadOnlyList<FieldDecl> Fields,
    DocComment? Doc,
    SourceLocation Location
) : AstNode(Location);

public record ErrorDecl(
    string Name,
    IReadOnlyList<UnionVariant> Variants,
    DocComment? Doc,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>Who can reach the declaration (#1247).</summary>
    public Visibility Visibility { get; init; } = Visibility.Public;
}

// ---------------------------------------------------------------------------
// Enum  (e.g. enum State { Active = 1  PastDue as "past_due" })
// ---------------------------------------------------------------------------

/// <summary>
/// A closed set of named constants (#353). Distinct from <see cref="UnionDecl"/>:
/// a member never carries a payload, and the declaration compiles to a C#
/// <c>enum</c>. <see cref="Variants"/> presents the members as payload-less
/// variants so the variant-domain owner (<c>VariantDomains</c>) and every
/// consumer behind it reason over one closed-case mechanism.
/// </summary>
public record EnumDecl(
    string Name,
    IReadOnlyList<EnumMember> Members,
    DocComment? Doc,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>Who can reach the declaration (#1247).</summary>
    public Visibility Visibility { get; init; } = Visibility.Public;

    /// <summary>
    /// The members as payload-less variants. A projection computed on each
    /// read, not a cached field: a record's equality and hash cover every
    /// field, and a lazily filled one would change them after the first read.
    /// </summary>
    public IReadOnlyList<UnionVariant> Variants =>
        Members
            .Select(m => new UnionVariant(m.Name, Array.Empty<FieldDecl>(), m.Doc, m.Location) { End = m.End })
            .ToList();

    /// <summary>
    /// The largest discriminant a member may hold: the emitted C# <c>enum</c>
    /// has the host's default <c>int</c> underlying type.
    /// </summary>
    public const long MaxDiscriminant = int.MaxValue;

    /// <summary>
    /// Every member with its effective discriminant, in declaration order. The
    /// single owner of the numbering rule the host applies: a written
    /// <c>= n</c> is taken as is, and an unwritten one is the previous
    /// member's value plus one, starting at <c>0</c>. The type checker, the
    /// boundary parser and both documentation emitters read this list.
    /// </summary>
    public IReadOnlyList<(EnumMember Member, long Value)> EffectiveDiscriminants()
    {
        var result = new List<(EnumMember, long)>(Members.Count);
        long next = 0;
        foreach (var member in Members)
        {
            var value = member.Discriminant ?? next;
            next = value + 1;
            result.Add((member, value));
        }
        return result;
    }
}

/// <summary>
/// One enum member. <see cref="Discriminant"/> is the written <c>= n</c>, or
/// null when the host numbering applies; <see cref="Alias"/> is the written
/// <c>as "…"</c> wire string, or null when the member name is the wire string.
/// </summary>
public record EnumMember(
    string Name,
    long? Discriminant,
    string? Alias,
    DocComment? Doc,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>The wire string: the alias when declared, else the member name.</summary>
    public string WireString => Alias ?? Name;
}

// ---------------------------------------------------------------------------
// Trait
// ---------------------------------------------------------------------------

public record TraitDecl(
    string Name,
    IReadOnlyList<FieldDecl> Fields,
    DocComment? Doc,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>Who can reach the declaration (#1247).</summary>
    public Visibility Visibility { get; init; } = Visibility.Public;
}

// ---------------------------------------------------------------------------
// Fields and parameters
// ---------------------------------------------------------------------------

public record FieldDecl(
    string Name,
    TypeRef Type,
    IReadOnlyList<TagApplication> Tags,
    DocComment? Doc,
    AstNode? Default,
    SourceLocation Location
) : AstNode(Location);

public record ParamDecl(
    string Name,
    TypeRef Type,
    IReadOnlyList<TagApplication> Tags,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>One past the name as written; null for a parameter no parser
    /// wrote.</summary>
    internal SourceLocation? NameEnd { get; init; }
}

// ---------------------------------------------------------------------------
// Functions
// ---------------------------------------------------------------------------

public record FunctionDecl(
    FunctionKind Kind,
    string Name,
    IReadOnlyList<ParamDecl> Params,
    TypeRef ReturnType,
    TypeRef? Rejects,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<CheckClause> Checks,
    IReadOnlyList<VerifyBlock> VerifyBlocks,
    Block? Body,
    DocComment? Doc,
    IReadOnlyList<string> Fulfills,
    SourceLocation Location
) : AstNode(Location)
{
    internal bool IsCheckOwnerProjection { get; init; }

    /// <summary>The <c>verify … forall</c> blocks, which <see cref="VerifyBlocks"/> does not hold.</summary>
    public IReadOnlyList<ForallBlock> ForallBlocks { get; init; } = Array.Empty<ForallBlock>();

    /// <summary>
    /// The channels after the first in a <c>rejects A | B</c> clause (#751),
    /// in the order written. <see cref="Rejects"/> holds the first. Empty for a
    /// clause of one channel, and for no clause.
    /// </summary>
    public IReadOnlyList<TypeRef> MoreRejects { get; init; } = Array.Empty<TypeRef>();

    /// <summary>Every channel the <c>rejects</c> clause names, in order.</summary>
    internal IEnumerable<TypeRef> RejectsChannels =>
        Rejects is null ? Array.Empty<TypeRef>() : MoreRejects.Prepend(Rejects);

    internal SourceLocation? RejectsClauseLocation { get; init; }
    internal SourceLocation? CapabilitiesClauseLocation { get; init; }
    internal SourceLocation? FulfillsClauseLocation { get; init; }

    /// <summary>
    /// An extern's <c>because "…"</c> clause (#1046): the property of the host
    /// implementation the domain relies on, and why it is believed. The trust
    /// report's <c>externReached</c> entries and the ExternTaint message quote it.
    /// </summary>
    public string? Because { get; init; }

    internal SourceLocation? BecauseClauseLocation { get; init; }

    /// <summary>
    /// Tag annotations on the return type (`): @Tag* TypeRef`), kept separate
    /// from <see cref="ReturnType"/> the same way <see cref="ParamDecl"/> keeps
    /// its tags separate from its type. For bodied functions these are a
    /// checked declassification contract (TRULIC2046); for extern functions
    /// they are the trusted output tags of the host implementation.
    /// </summary>
    public IReadOnlyList<TagApplication> ReturnTags { get; init; } = Array.Empty<TagApplication>();

    /// <summary>
    /// Who can reach the function (#1247). A <c>pure</c> or <c>contextual</c>
    /// function is <see cref="Visibility.Public"/>, or
    /// <see cref="Visibility.Private"/> when written <c>private</c>; an
    /// <c>extern</c> is <see cref="Visibility.Internal"/>, or
    /// <see cref="Visibility.Public"/> when written <c>public extern</c>
    /// (ADR-0005). The happy-path obligation reads it
    /// (<c>ObligationPolicy.JudgeOwnRows</c>): a function another module can
    /// call owes a verify row of its own, a private one none (#1278).
    /// </summary>
    public Visibility Visibility { get; init; } = Visibility.Public;
}

// ---------------------------------------------------------------------------
// Tags
// ---------------------------------------------------------------------------

public record TagDecl(
    string Name,
    bool Propagates,
    IReadOnlyList<string> Blocks,
    IReadOnlyList<FieldDecl> Fields,
    SourceLocation Location
) : AstNode(Location);

public record TagApplication(
    string Name,
    IReadOnlyList<FieldAssignment> Args,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Transitions
// ---------------------------------------------------------------------------

/// <summary>
/// A <c>transitions</c> block. On a shape or an entity it governs the field
/// <see cref="TargetField"/> names (<c>transitions on Status</c>); on a union
/// <see cref="TargetField"/> is null and the whole union value is the state.
/// On a shape or an entity with no field named (<see cref="WholeRecord"/>),
/// the whole record is the state, one node with no graph.
/// </summary>
public record TransitionsBlock(
    string? TargetField,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<TransitionEntry> Entries,
    IReadOnlyList<NeverTransitionEntry> Never,
    IReadOnlyList<VerifyBlock> VerifyBlocks,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>The state an <c>init X</c> member declares as the entry, or null.</summary>
    public string? InitState { get; init; }

    /// <summary>Where <see cref="InitState"/> or <see cref="InitRecord"/> was written.</summary>
    internal SourceLocation? InitLocation { get; init; }

    /// <summary>
    /// The record an <c>init { Field: value, … }</c> member seeds (#744): the
    /// whole first value of a shape's or an entity's block, every field set.
    /// It gives the block <c>Initial</c> and <c>Replay</c>; on a field
    /// machine the governed field's value is also the start node. Null when
    /// the block writes no record seed.
    /// </summary>
    public IReadOnlyList<FieldAssignment>? InitRecord { get; init; }

    /// <summary>
    /// The state the block starts in (#744): the <see cref="InitState"/> an
    /// <c>init State</c> member names, or, on a field machine, the case the
    /// value its <see cref="InitRecord"/> gives the governed field enters
    /// (<see cref="StartStateOf"/>). Null when the block declares neither.
    /// After analysis a seed that enters a type case reads its case off
    /// <see cref="SeededCase"/>.
    /// </summary>
    public string? StartState => StartStateOf(null);

    /// <summary>
    /// The value a field machine's <see cref="InitRecord"/> gives the
    /// governed field, or null: the record's own field, read from it, so a
    /// method and no second position of the value in the tree.
    /// </summary>
    internal AstNode? SeedValue() =>
        TargetField is { } governed
            ? InitRecord?.FirstOrDefault(a => a.Path.Count == 1 && a.Path[0] == governed)?.Value
            : null;

    /// <summary>
    /// The case the governed field's seed enters when it is a value of a
    /// type case's type (<c>Spot: Card { Number: 1 }</c>, <c>Spot: [1, 2]</c>;
    /// #744 with #1241, D8), as the typed table reads it at the union slot.
    /// Analysis writes it on the modules it returns, as it writes
    /// <see cref="TransitionArrow.EnteredCase"/>; null before analysis and
    /// for a seed whose spelling names its case. Derived from the seed, so no
    /// part of the Logic Hash nor of the parsed tree's dump: internal.
    /// </summary>
    internal string? SeededCase { get; init; }

    /// <summary>
    /// The state the block starts in, with <paramref name="entered"/>
    /// reading the case a type case's value enters off the typed table
    /// before analysis has written <see cref="SeededCase"/> (Codex
    /// 4404134725). A seed names its case as a target does: a name
    /// (<c>Draft</c>, <c>Status.Draft</c>), a case's payload
    /// (<c>Held(1)</c>, <c>Status.Held(1)</c>, <c>Held { Amount: 1 }</c>), or
    /// a type case's value, whose case the typed table reads. A seed that
    /// names no case reads as the name it spells, which analysis refuses
    /// where it is no case of the union (TRULIC2006).
    /// </summary>
    public string? StartStateOf(Func<AstNode, string?>? entered) =>
        InitState ?? SeededCase ?? (SeedValue() is { } value ? entered?.Invoke(value) ?? SpelledCase(value) : null);

    /// <summary>The case a value's spelling names: a name, a call's callee,
    /// a record literal's type; the last segment of a qualified one.</summary>
    internal static string? SpelledCase(AstNode value) => value switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr qualified => qualified.Parts[^1],
        CallExpr { Target: var callee and (IdentifierExpr or QualifiedIdentifierExpr) } => SpelledCase(callee),
        ConstructExpr { Type.Name: var name } => name.Substring(name.LastIndexOf('.') + 1),
        _ => null,
    };

    /// <summary>
    /// True on a shape's or an entity's block that names no field
    /// (<c>transitions { … }</c>, #744): the whole record is the state, every
    /// field is governed, and every arrow's source is <c>_</c>.
    /// </summary>
    public bool WholeRecord { get; init; }

    /// <summary>
    /// The block's facts (#744): one group per union whose variants are
    /// inputs, headed by the union's name, <c>Union { … }</c>. A fact has
    /// already happened, so every (state, variant) pair is covered.
    /// </summary>
    public IReadOnlyList<HandlesGroup> Handles { get; init; } = [];

    /// <summary>
    /// The block's <c>verify … forall</c> claims (#744), each over the
    /// parameters of one transition and the state: <c>verify "…" forall
    /// (state, attempts) { Fail(state, attempts) == Failed }</c>.
    /// </summary>
    public IReadOnlyList<ForallBlock> ForallBlocks { get; init; } = [];

    /// <summary>
    /// True on a union's own block that a shape's or an entity's
    /// <c>transitions on Field</c> block decorates (#744, Q5): the union keeps
    /// the questions (<c>Can</c>, <c>IsTerminal</c>, the diagram and the
    /// matrix), its entries compile as internal, and the producers live on the
    /// shape. Set by <c>TransitionDecoration.Expand</c>.
    /// </summary>
    public bool Decorated { get; init; }

    /// <summary>
    /// True on a shape's or an entity's block that decorates its field's
    /// union (#744, Q5), as <c>TransitionDecoration.Expand</c> wrote it: its
    /// graph is the union's, whatever the union lends it. A union whose every
    /// transition creates lends it no arrow, and the block still decorates.
    /// </summary>
    public bool Decorating { get; init; }

    /// <summary>
    /// On a <see cref="Decorating"/> block: the capabilities its own
    /// <c>using</c> clause lists, before <c>TransitionDecoration.Expand</c>
    /// joined the union's into <see cref="Capabilities"/>. The checker reads
    /// this list, so a capability is checked in the clause that writes it.
    /// Null on every other block.
    /// </summary>
    internal IReadOnlyList<string>? WrittenCapabilities { get; init; }

    /// <summary>
    /// On a shape's or an entity's block that decorates a union's graph (#744,
    /// Q5): the name of the error the union's block rejects with, which the
    /// shape's entries pass on from the union's, so the block's channel
    /// carries it. Empty where the union's block rejects with nothing a
    /// declared error answers (refused in the union's module); null when it
    /// rejects nothing, and on every other block. Set by
    /// <c>TransitionDecoration.Expand</c>.
    /// </summary>
    public string? LentErrorUnion { get; init; }

    /// <summary>
    /// The module that declares <see cref="LentErrorUnion"/>, as the union's
    /// module judged its block's error; null where no declared error answers.
    /// Set by <c>TransitionDecoration.Expand</c>.
    /// </summary>
    public string? LentErrorModule { get; init; }

    /// <summary>
    /// The entry a verify row's head names, or <see langword="null"/> when the
    /// name does not identify exactly one. Two entries in a block may share a
    /// name, and the row binds to whichever the host's overload resolution
    /// picks, which a name alone cannot predict, so the answer is "exactly one
    /// claimant, or decline" (<c>probes/839-ambiguous-transition-entry-in-a-row</c>).
    /// </summary>
    public TransitionEntry? EntryNamed(string name)
    {
        TransitionEntry? found = null;
        foreach (var entry in Entries)
        {
            if (!string.Equals(entry.Name, name, StringComparison.Ordinal))
                continue;
            if (found is not null)
                return null;
            found = entry;
        }
        return found;
    }

    /// <summary>
    /// The entry a row's call selects among the entries its head names (#744):
    /// the one whose signature takes the call's positional arguments, the
    /// state (none for a creation entry) and the entry's parameters, matched
    /// exactly first, then with any of the block's capabilities after them.
    /// A name declared once is that entry. Overloads that take the same count,
    /// which the arguments cannot tell apart, decline as
    /// <see cref="EntryNamed"/> does.
    /// </summary>
    public TransitionEntry? EntryCalledBy(CallExpr call)
    {
        if (call.Target is not IdentifierExpr target)
            return null;
        var named = new List<TransitionEntry>();
        foreach (var entry in Entries)
            if (string.Equals(entry.Name, target.Name, StringComparison.Ordinal))
                named.Add(entry);
        if (named.Count <= 1)
            return named.Count == 1 ? named[0] : null;

        var positional = 0;
        foreach (var argument in call.Arguments)
            if (argument is not FieldAssignment)
                positional++;
        static int Least(TransitionEntry entry) => (entry.IsCreation ? 0 : 1) + entry.Params.Count;
        var exact = named.FindAll(entry => Least(entry) == positional);
        if (exact.Count > 0)
            return exact.Count == 1 ? exact[0] : null;
        var withCapabilities = named.FindAll(entry =>
            positional > Least(entry) && positional <= Least(entry) + Capabilities.Count);
        return withCapabilities.Count == 1 ? withCapabilities[0] : null;
    }
}

/// <summary>
/// A group of facts, <c>Union { … }</c> (#744): each member is a fact, a
/// variant of <see cref="Union"/> with its arrows. A fact is refused only
/// through its own <c>check … rejects</c>; the group's error is the one its
/// first such check rejects with, which analysis answers from the binder.
/// </summary>
public record HandlesGroup(
    TypeRef Union,
    IReadOnlyList<TransitionEntry> Facts,
    SourceLocation Location
) : AstNode(Location);

public record TransitionEntry(
    string Name,
    IReadOnlyList<ParamDecl> Params,
    IReadOnlyList<TransitionArrow> Arrows,
    SourceLocation Location
) : AstNode(Location)
{
    public DocComment? Doc { get; init; }
    internal SourceLocation? OpeningBraceLocation { get; init; }

    /// <summary>
    /// The rationale the header states, <c>Submit because "…" { … }</c>
    /// (§3.6.3, #744): why the transition exists. Documentation only, so it
    /// is no part of the Logic Hash. Null when the header states none.
    /// </summary>
    public string? StatedRationale { get; init; }

    /// <summary>
    /// True when the source wrote an empty parameter list (<c>Ship()</c>), a
    /// retired spelling (<see cref="Diagnostics.DiagnosticCodes.RetiredTransitionSpelling"/>)
    /// that the formatter prints as <c>Ship</c>.
    /// </summary>
    public bool EmptyParens { get; init; }

    /// <summary>
    /// True for a creation transition (<c>Start: init =&gt; Draft</c>, #744):
    /// every arrow enters from <c>init</c>, so the entry takes no state.
    /// </summary>
    public bool IsCreation => Arrows.Count > 0 && Arrows.All(a => a.FromInit);

    /// <summary>
    /// The value of the block form's closing <c>otherwise rejects E.Member</c>
    /// (#744), its last member. It closes the guarded chain of every source
    /// the transition lists that no unguarded arrow closes: when the source
    /// matches and no guard holds, the entry rejects with this value. Null
    /// when the transition has none.
    /// </summary>
    public AstNode? OtherwiseRejects { get; init; }

    /// <summary>Where the <c>otherwise</c> word sits; null with no
    /// <see cref="OtherwiseRejects"/>.</summary>
    public SourceLocation? OtherwiseLocation { get; init; }

    /// <summary>
    /// The clauses of a clauses-only transition (#744, Q5), which names a
    /// transition of its field's union and declares no arrow: the
    /// <c>check</c>, <c>with</c> and <c>fulfills</c> written under the name,
    /// held as an arrow with no source and no target so every walk of an
    /// arrow's clauses reads them. Null for a transition that declares its
    /// arrows; <see cref="Arrows"/> is empty when it is set.
    /// </summary>
    public TransitionArrow? Clauses { get; init; }

    /// <summary>
    /// On a fact (a member of a <see cref="HandlesGroup"/>, #744): the name
    /// that binds the whole value the member takes, <c>Captured c: …</c>
    /// (the name a <see cref="BindingPattern"/> head binds), or null. A fact
    /// takes no parameters.
    /// </summary>
    public string? Binding { get; init; }

    /// <summary>
    /// On a fact (#744): the head as written, a pattern of #1241's D16
    /// grammar that binds only (<c>Captured</c>, <c>Captured c</c>,
    /// <c>Captured(amount)</c>, <c>Captured { Amount: a }</c>,
    /// <c>List&lt;Money&gt; xs</c>). <see cref="Name"/> is the case it names;
    /// null on a transition, and on a fact built by no parser.
    /// </summary>
    public AstNode? HeadPattern { get; init; }

    /// <summary>
    /// On a decorating block's transition (#744, Q5): the index, in its
    /// union's block's <see cref="TransitionsBlock.Entries"/>, of the
    /// transition it takes, which links each overload of a name to its own.
    /// Set by <c>TransitionDecoration.Expand</c>; null on every other entry.
    /// </summary>
    public int? LentFrom { get; init; }

    /// <summary>On a decorating block's transition: how many of
    /// <see cref="TransitionEntry.Params"/>, from the first, are copies of
    /// the union's transition's parameters; the rest are the block's own.
    /// Set by <c>TransitionDecoration.Expand</c>.</summary>
    internal int LentParameters { get; init; }
}

public record TransitionArrow(
    IReadOnlyList<string> SourceVariants,
    AstNode? TargetVariant,
    IReadOnlyList<CheckClause> Checks,
    IReadOnlyList<FieldAssignment> WithUpdates,
    IReadOnlyList<string> Fulfills,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>
    /// True when the source wrote a trailing comma after the last
    /// <c>with { … }</c> update. The formatter (#216) uses it as the multi-line
    /// escape hatch. Ignored elsewhere.
    /// </summary>
    public bool WithTrailingComma { get; init; }

    /// <summary>
    /// The rationale the arrow states, <c>because "…"</c> right after the
    /// arrow and its <c>when</c> (§3.6.3, #744). A <c>because</c> after a
    /// <c>check</c> is that check's. Documentation only, so it is no part of
    /// the Logic Hash. Null when the arrow states none.
    /// </summary>
    public string? StatedRationale { get; init; }

    /// <summary>
    /// The type case a target enters when the target is a value of its type
    /// (<c>=&gt; c</c>, <c>=&gt; Card { Number: 1 }</c>; #744 with #1241, D8),
    /// as the typed table reads it at the union slot. Analysis writes it on
    /// the modules it returns; null for a target that names its state, and
    /// before analysis. Derived from the target, so no part of the Logic Hash.
    /// </summary>
    public string? EnteredCase { get; init; }

    /// <summary>
    /// The sources as written, one per <see cref="SourceVariants"/> entry,
    /// when any of them is a pattern that binds (#744, #1241 D16):
    /// <c>Hold h =&gt; …</c>, <c>[Booking(rid), Checking(rid, _)] =&gt; …</c>.
    /// A source that names its state alone is its name. Null when every
    /// source names its state alone.
    /// </summary>
    public IReadOnlyList<AstNode>? SourcePatterns { get; init; }

    /// <summary>
    /// True when the source is <c>init</c>: a creation arrow, which enters its
    /// target from no state. <see cref="SourceVariants"/> is then empty.
    /// </summary>
    public bool FromInit { get; init; }

    /// <summary>
    /// True when the source is <c>_</c> (#744): every state.
    /// <see cref="SourceVariants"/> is then empty.
    /// </summary>
    public bool FromAny { get; init; }

    /// <summary>
    /// True when the arrow writes <c>=&gt; with { … }</c> (#744): it keeps
    /// the state, as <c>unchanged</c> does, and names no target.
    /// </summary>
    public bool TargetOmitted { get; init; }

    /// <summary>
    /// True when the source wrote an empty <c>with { }</c>, a retired spelling
    /// the formatter drops.
    /// </summary>
    public bool EmptyWith { get; init; }

    /// <summary>
    /// True when the target is <c>unchanged</c>: the arrow keeps the state.
    /// <see cref="TargetVariant"/> is then null.
    /// </summary>
    public bool IsUnchanged => TargetVariant is null;

    /// <summary>
    /// The arrow's <c>when</c> condition (#744), or null for an unguarded
    /// arrow. The arrows of one transition are read top down: the first whose
    /// source matches and whose guard holds is taken.
    /// </summary>
    public AstNode? Guard { get; init; }

    /// <summary>
    /// True for an arrow a decorating shape block takes from its field's
    /// union (#744, Q5): its sources and its target only. The union's guard,
    /// checks and <c>otherwise</c> stay in the union's block, which binds,
    /// proves and mutates them in its own module, and the shape's entry runs
    /// them through the union's entry. <see cref="Checks"/>,
    /// <see cref="WithUpdates"/> and <see cref="Fulfills"/> are the shape's
    /// own clauses.
    /// </summary>
    public bool Inherited { get; init; }

    /// <summary>
    /// True for an inherited arrow (#744, Q5) whose clauses are a copy: the
    /// decorating block writes a transition's clauses once, and the expansion
    /// puts them on every arrow of every overload of it. The first arrow of
    /// the first overload holds them as written; the rest are copies, at the
    /// same positions. A pass that counts, names or reports per clause reads
    /// the written ones only.
    /// </summary>
    public bool ClauseCopy { get; init; }
}

/// <summary>
/// A <c>never A => B</c> claim: no arrow goes from a source to the target. With
/// <see cref="Ever"/> (<c>never ever A => B</c>) the claim is that no route of
/// arrows reaches the target from a source.
/// </summary>
public record NeverTransitionEntry(
    IReadOnlyList<string> SourceVariants,
    string TargetVariant,
    string? Because,
    SourceLocation Location
) : AstNode(Location)
{
    internal SourceLocation? HeaderLocation { get; init; }

    /// <summary>True for <c>never ever</c>: the claim covers every route.</summary>
    public bool Ever { get; init; }

    /// <summary>True when the claim names <c>init</c> among its sources.</summary>
    public bool FromInit { get; init; }

    /// <summary>
    /// True when the source wrote the retired keyword that <c>never</c>
    /// replaces (<see cref="Syntax.RetiredTransitionSpellings"/>).
    /// </summary>
    public bool RetiredKeyword { get; init; }
}

// ---------------------------------------------------------------------------
// Examples
// ---------------------------------------------------------------------------

public record ExampleBlock(
    string Name,
    IReadOnlyList<FieldAssignment> Assignments,
    SourceLocation Location
) : AstNode(Location)
{
    public DocComment? Doc { get; init; }

    /// <summary>The type written after the name (<c>example One: Box&lt;Integer&gt;</c>),
    /// or null when none is. A generic declaration's example must spell it
    /// (<see cref="Diagnostics.DiagnosticCodes.GenericTypeArgumentsNotSpelled"/>).</summary>
    public TypeRef? Type { get; init; }
}

// ---------------------------------------------------------------------------
// Verify
// ---------------------------------------------------------------------------

public record VerifyBlock(
    string Name,
    IReadOnlyList<VerifyAssertion> Assertions,
    IReadOnlyList<string> Fulfills,
    SourceLocation Location
) : AstNode(Location)
{
    public DocComment? Doc { get; init; }
}

public record VerifyAssertion(
    IReadOnlyList<AstNode> Inputs,
    VerifyExpectation Expected,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>
    /// True when the row wrote the leading subject application with the explicit
    /// <c>it(args)</c> keyword rather than the terse parenthesized sugar
    /// <c>(args)</c> (ADR-0012). Both desugar to the same <see cref="Inputs"/>;
    /// the flag lets the formatter render the row back in the form the author
    /// chose. Only meaningful for function and forall rows (transition
    /// rows name their subject explicitly).
    /// </summary>
    public bool SubjectExplicit { get; init; }

    /// <summary>
    /// True when the parser read a row of facts that names the state it
    /// folds from (<c>[e1] from Paid is …</c>, #744); its second input is
    /// that state. Set only by the parser, never read off the inputs' shape:
    /// a function row such as <c>(["a"], "x") == …</c> has the same shape
    /// and is no row of facts.
    /// </summary>
    public bool StartsFromState { get; init; }

    /// <summary>
    /// The head <c>ParseTransitionVerifyAssertion</c> synthesizes for a row in a
    /// TRANSITION verify block, or null when the row carries no such head. It
    /// answers about the shape of the row, not where it sits: a function row
    /// whose first input is a call answers here too, and is a real call, so a
    /// caller asks only of rows inside a <see cref="TransitionsBlock"/>. There
    /// the head is call-SHAPED and is not a call: a consumer that classifies
    /// <see cref="CallExpr"/> nodes declines on it. A method rather than a
    /// property, so a reflective walk of the tree's properties never visits
    /// the head twice.
    /// </summary>
    public CallExpr? TransitionHead() =>
        Inputs.Count > 0 && Inputs[0] is CallExpr { Target: IdentifierExpr } call ? call : null;
}

/// <summary>
/// The expected outcome of a verify assertion, with or without <c>forall</c>.
/// Exactly one of the optional properties is set depending on the assertion form.
/// <see cref="ComparisonOp"/> defaults to <c>"=="</c>; an assertion may set it
/// to <c>"!="</c>, <c>"&lt;"</c>, <c>"&lt;="</c>, <c>"&gt;"</c>, or
/// <c>"&gt;="</c> and store the right-hand side in <see cref="EqualityValue"/>.
/// </summary>
public record VerifyExpectation(
    AstNode? EqualityValue,
    IReadOnlyList<VerifyPatternItem>? PatternItems,
    AstNode? RejectsValue,
    IReadOnlyList<AstNode>? EmitsValues,
    IReadOnlyList<TagApplication>? TaggedWith,
    SourceLocation Location
) : AstNode(Location)
{
    public string ComparisonOp { get; init; } = "==";

    /// <summary>
    /// True when the source wrote a trailing comma after the last entry of the
    /// <c>is { … }</c> pattern or the <c>emits [ … ]</c> list. The formatter
    /// (#216) uses it as the multi-line escape hatch. Ignored elsewhere.
    /// </summary>
    public bool TrailingComma { get; init; }

    /// <summary>
    /// True when the tag expectation is negated: <c>is value not tagged [@Tag]</c>
    /// asserts the absence of the listed tags (declassification), as opposed to
    /// the positive <c>is value tagged [@Tag]</c> propagation form. Only
    /// meaningful when <see cref="TaggedWith"/> is non-null.
    /// </summary>
    public bool NotTagged { get; init; }

    /// <summary>
    /// True when the source wrote the row's keyword as <c>is value</c> or
    /// <c>is not value</c>, which mean <c>== value</c> and <c>!= value</c>
    /// (<see cref="ComparisonOp"/> holds the operator). The formatter and the
    /// page write the keyword back as written (#744; local review N6); no
    /// other reader looks at it, and it is out of the Logic Hash.
    /// </summary>
    public bool SpelledIs { get; init; }
}

/// <summary>
/// One claim inside an <c>is { … }</c> verify pattern. Either a
/// <c>Path: Value</c> equality (<see cref="Field"/> set) or a bare Boolean
/// predicate expression such as <c>Total &gt; 50.00</c> or
/// <c>Items.contains(x)</c> (<see cref="Predicate"/> set). Exactly one of the
/// two is non-null. Bare identifiers inside a predicate resolve as members of
/// the verify subject (the function result or the transitions host).
/// </summary>
public record VerifyPatternItem(
    FieldAssignment? Field,
    AstNode? Predicate,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>
    /// True when the expectation was written with the colon field binder
    /// (ADR-0012): <c>Total: value</c> (a <see cref="Field"/> equality) or
    /// <c>Total: &gt; 30.00</c> / <c>Total: &gt; 30.00 &amp;&amp; &lt; 100.00</c>
    /// / <c>Line: { … }</c> (a colon-bound <see cref="Predicate"/> desugared to
    /// a comparison chain rooted at the field). A colon-less field comparison
    /// (<c>Total &gt; 30.00</c>) is a bare <see cref="Predicate"/> with this
    /// flag <see langword="false"/>; the analyzer flags it (TRULIC2068) and
    /// A genuine whole-subject
    /// predicate (<c>Items.contains(x)</c>) is also colon-less but is not a
    /// field comparison, so it is left alone.
    /// </summary>
    public bool ColonBound { get; init; }

    /// <summary>
    /// The colon-bound field path when the expectation is a comparison chain
    /// (<c>Total: &gt; 30.00 &amp;&amp; &lt; 100.00</c>): the <see cref="Predicate"/>
    /// is the desugared conjunction with this path as each comparison's left
    /// operand, and the formatter factors the path back out to re-render the
    /// colon form. Null for a value equality (carried in <see cref="Field"/>),
    /// a bare whole-subject predicate, or a nested-block expectation (rendered
    /// as its flattened conjunction).
    /// </summary>
    public IReadOnlyList<string>? BoundPath { get; init; }

    /// <summary>Where each name of <see cref="BoundPath"/> is written.</summary>
    internal IReadOnlyList<NameSpan>? BoundPathSpans { get; init; }
}

// ---------------------------------------------------------------------------
// Forall (universal claims, #200)
// ---------------------------------------------------------------------------

/// <summary>
/// A <c>verify "…" forall (…) [where …] { rows }</c> block on a function: a
/// universal claim. Z3 proves it when it can; when Z3 refuses, the claim is
/// sampled instead. <see cref="SourceLocation"/> is the <c>verify</c> keyword.
/// </summary>
public record ForallBlock(
    string Name,
    IReadOnlyList<ForallBinding> Bindings,
    AstNode? Where,
    IReadOnlyList<VerifyAssertion> Assertions,
    IReadOnlyList<string> Fulfills,
    SourceLocation Location
) : AstNode(Location)
{
    internal SourceLocation? OpeningBraceLocation { get; init; }
}

/// <summary>
/// A name bound by a <c>forall (...)</c> quantifier. A null <see cref="Type"/>
/// means the binding inherits the type of the enclosing function's parameter
/// with the same name.
/// </summary>
public record ForallBinding(
    string Name,
    TypeRef? Type,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>One past the name as written; null for a binding no parser
    /// wrote.</summary>
    internal SourceLocation? NameEnd { get; init; }
}

// ---------------------------------------------------------------------------
// Check clause
// ---------------------------------------------------------------------------

/// <summary>
/// A <c>check &lt;condition&gt; rejects &lt;error&gt; [because "…"]</c> precondition /
/// invariant clause. Appears on all four check surfaces: type aliases, shapes /
/// entities, function preconditions, and transition arrows.
/// </summary>
/// <param name="Label">
/// An optional author-chosen identifier for the check (#210), written as a
/// leading string literal between <c>check</c> and the condition
/// (<c>check "at-least-18" value &gt;= 18 rejects …</c>). Labels give checks a
/// stable identity across refactors: doc anchors, cross-references, and
/// diagnostics address a labelled check by name instead of by line. Optional
/// everywhere — <c>null</c> when omitted, and omission is never a diagnostic.
/// When present it is unique within its containing declaration and matches
/// <c>[a-zA-Z][a-zA-Z0-9_-]*</c> (1–48 chars); validated by
/// <see cref="Analysis.CheckLabelAnalyzer"/>.
/// </param>
public record CheckClause(
    string? Label,
    AstNode Condition,
    AstNode RejectsExpr,
    string? Because,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Trait field aliasing (v0.3)
// ---------------------------------------------------------------------------

/// <summary>Maps shape fields to trait contract fields when names differ.</summary>
public record ImplementBlock(
    string TraitName,
    IReadOnlyList<FieldAliasMapping> Mappings,
    SourceLocation Location
) : AstNode(Location);

/// <summary>A single field alias: TraitField = SourcePath.Dotted.Access.</summary>
public record FieldAliasMapping(
    string TraitField,
    IReadOnlyList<string> SourcePath,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Retired: projection (#744)
// ---------------------------------------------------------------------------

/// <summary>
/// A retired <c>projection</c> declaration (#744, D4 A). The parser keeps it
/// so <c>SemanticAnalyzer</c> can report <c>TRULIC2160</c> before it drops the declaration. A read model is a
/// shape's <c>transitions</c> block that <c>handles</c> its union.
/// </summary>
public record ProjectionDecl(
    string Name,
    TypeRef EventUnion,
    TypeRef? Rejects,
    Block InitBlock,
    IReadOnlyList<WhenHandler> Handlers,
    IReadOnlyList<VerifyBlock> VerifyBlocks,
    SourceLocation Location
) : AstNode(Location);

public record WhenHandler(
    string EventVariantName,
    string BindingName,
    Block Body,
    SourceLocation Location
) : AstNode(Location);
