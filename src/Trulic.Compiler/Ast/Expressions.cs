namespace Trulic.Compiler.Ast;

// ---------------------------------------------------------------------------
// Literals
// ---------------------------------------------------------------------------

public enum LiteralKind { String, Integer, Decimal, Boolean, None, HexByte }

public record LiteralExpr(
    LiteralKind Kind,
    string RawValue,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Identifiers
// ---------------------------------------------------------------------------

public record IdentifierExpr(
    string Name,
    SourceLocation Location
) : AstNode(Location);

/// <summary>Dotted name such as OrderStatus.Draft or OrderError.InvalidPayment(...).</summary>
public record QualifiedIdentifierExpr(
    IReadOnlyList<string> Parts,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>The type arguments written on the head type of a variant of a
    /// generic union, as in <c>Box&lt;Integer&gt;.Empty</c>; empty when none
    /// are written.</summary>
    public IReadOnlyList<TypeRef> HeadTypeArguments { get; init; } = [];

    /// <summary>Whether a rewrite qualified a bare name into this path. The
    /// path then keeps that name's location and end.</summary>
    internal bool QualifiesABareName { get; init; }
    /// <summary>Whether the rewriter re-rooted this pattern on the union of
    /// its match's subject (<c>Owner.Variants.Kind</c>) after checking that
    /// its qualifier names that union. An author who writes the same
    /// spelling gets no such check.</summary>
    internal bool ReRootedOnTheSubjectUnion { get; init; }
    /// <summary>Where each part is written; null for a path no parser wrote.</summary>
    internal IReadOnlyList<NameSpan>? PartSpans { get; init; }

    /// <summary>Where part <paramref name="index"/> is written, or null.</summary>
    internal NameSpan? PartSpan(int index) =>
        PartSpans is { } spans && index < spans.Count ? spans[index] : null;

    /// <summary>The first <paramref name="count"/> parts, which keep their
    /// places.</summary>
    internal QualifiedIdentifierExpr Prefix(int count) =>
        new([.. Parts.Take(count)], Location) { PartSpans = PartSpans is { } spans ? [.. spans.Take(count)] : null };

    /// <summary>The name as written: the parts, with any head type
    /// arguments after the type they apply to.</summary>
    public string Spelling() => HeadTypeArguments.Count == 0
        ? string.Join(".", Parts)
        : string.Join(".", Parts.Take(Parts.Count - 1))
          + "<" + string.Join(", ", HeadTypeArguments.Select(argument => argument.Format())) + ">."
          + Parts[^1];
}

/// <summary>
/// The verify subject keyword <c>it</c> (ADR-0012): denotes
/// the block's attached declaration (function, transition). It may
/// appear anywhere in a row, any number of times, so real algebraic properties
/// become writable — <c>it(a, b) == it(b, a)</c> (commutativity),
/// <c>it(it(x, 0, 10), 0, 10) == it(x, 0, 10)</c> (idempotence). Applied to
/// arguments (<c>it(args)</c>) it is a <see cref="CallExpr"/> whose target is
/// this node. A row-leading parenthesized argument list is the sugar for the
/// leading subject application and is stored directly in
/// <see cref="VerifyAssertion.Inputs"/> rather than as an
/// <c>ItExpr</c>; every other occurrence parses to this node and is lowered to
/// a concrete subject call (codegen) or the inlined subject body (verification).
/// </summary>
public record ItExpr(
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Operators
// ---------------------------------------------------------------------------

public record BinaryExpr(
    AstNode Left,
    string Operator,
    AstNode Right,
    SourceLocation Location
) : AstNode(Location);

public record UnaryExpr(
    string Operator,
    AstNode Operand,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Calls and member access
// ---------------------------------------------------------------------------

public record CallExpr(
    AstNode Target,
    IReadOnlyList<AstNode> Arguments,
    SourceLocation Location
) : AstNode(Location);

public record MemberAccessExpr(
    AstNode Object,
    string MemberName,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>Where the member's name is written; null where no parser
    /// wrote it.</summary>
    internal NameSpan? MemberSpan { get; init; }
}

public record IndexExpr(
    AstNode Collection,
    AstNode Index,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// With-expression (immutable update)
// ---------------------------------------------------------------------------

/// <summary>A single field assignment inside a with-expression or construct.</summary>
public record FieldAssignment(
    IReadOnlyList<string> Path,
    AstNode Value,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>Where each name of <see cref="Path"/> is written; null for an
    /// assignment no parser wrote.</summary>
    internal IReadOnlyList<NameSpan>? PartSpans { get; init; }

    /// <summary>
    /// The KEY of a map entry, for the map-literal spelling
    /// <c>Map&lt;String, Integer&gt; { "a": 1 }</c> (#729). Non-null exactly
    /// when <see cref="Path"/> is empty: a shape names its field, a map
    /// computes its key.
    /// <para>
    /// A key is an expression because a map key is a value. A shape field name
    /// is not, which is why the two cannot share <see cref="Path"/> — and why
    /// this is a separate slot rather than a first path segment.
    /// </para>
    /// </summary>
    public AstNode? Key { get; init; }

    /// <summary>Whether this assignment is a map entry rather than a field.</summary>
    public bool IsMapEntry => Key is not null;
}

/// <summary>A path segment that may include an index expression, e.g. Items[0] or Items[idx].</summary>
public record PathSegment(
    string FieldName,
    AstNode? Index,
    SourceLocation Location
) : AstNode(Location);

/// <summary>Field assignment with indexed path segments for deep path indexers (v0.3).</summary>
public record IndexedFieldAssignment(
    IReadOnlyList<PathSegment> Segments,
    AstNode Value,
    SourceLocation Location
) : AstNode(Location);

/// <summary>Immutable update: expr with { field: value, ... }.
/// Assignments can be FieldAssignment or IndexedFieldAssignment nodes.</summary>
public record WithExpr(
    AstNode Base,
    IReadOnlyList<AstNode> Assignments,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>
    /// True when the source wrote a trailing comma after the last assignment.
    /// The formatter (#216) treats it as the single multi-line escape hatch:
    /// a trailing comma forces the update block to break one-per-line even
    /// when it would fit. Ignored by every other consumer.
    /// </summary>
    public bool TrailingComma { get; init; }
}

// ---------------------------------------------------------------------------
// Match expression
// ---------------------------------------------------------------------------

public record MatchExpr(
    AstNode Subject,
    IReadOnlyList<MatchArm> Arms,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>
    /// Whether the subject's declared type <b>positively</b> resolves — through
    /// its alias chain — to <c>Boolean</c> (#602). Never written by the parser:
    /// it is a derived annotation set by <see cref="Analysis.UfcsRewriter"/>,
    /// the one pass that already types a match subject (it needs the type to
    /// qualify bare variant patterns), so no consumer has to re-derive it.
    /// <para>
    /// Two unguarded literal arms close Boolean. <see cref="CoverageDomain"/>
    /// records the general Trulic domain for reachability and totality. General
    /// matches emit as ordered tests, so this annotation never decides whether
    /// host code keeps an arm or a non-exhaustive throw.
    /// </para>
    /// <para>
    /// <c>false</c> means "not determined", never "determined not Boolean":
    /// every consumer's <c>false</c> behaviour is the conservative one it had
    /// before the annotation existed, so a path that cannot type its subject
    /// (an unresolvable computed expression, a cross-module alias on the
    /// symbol-table path) declines rather than guessing.
    /// </para>
    /// </summary>
    public bool SubjectIsBoolean { get; init; }

    /// <summary>
    /// Whether the subject is a built-in scalar (#1249), recorded by
    /// <see cref="Analysis.UfcsRewriter"/> beside <see cref="SubjectIsBoolean"/>.
    /// A field pattern whose every field binds closes the match only over a
    /// scalar: a union may name a case <c>Date</c>, and <c>Date { At: _ }</c>
    /// over that union is the case, which leaves the other cases open.
    /// <c>false</c> means "not determined", as it does for
    /// <see cref="SubjectIsBoolean"/>.
    /// </summary>
    public bool SubjectIsScalar { get; init; }

    /// <summary>The closed scalar value domain recorded by the rewrite pass for
    /// semantic reachability. Emission never uses it to remove a fallback.</summary>
    internal object? CoverageDomain { get; init; }

    /// <summary>The bound type of the subject after match-specific alias
    /// unwrapping, recorded by the rewrite pass for code generation.</summary>
    internal object? EmissionSubjectType { get; init; }

    /// <summary>Alias wrappers the emitter reads before a record match. An AST
    /// member access could resolve to the record's own field named <c>Value</c>.</summary>
    internal int EmissionSubjectAliasHops { get; init; }

    /// <summary>
    /// The handling form (language reference §4.2), when the subject is a
    /// rejecting call: its arms name the kinds of <see cref="RejectionHandling.Errors"/>
    /// and a binding arm takes the <see cref="RejectionHandling.Success"/>
    /// value. Never written by the parser: <see cref="Analysis.UfcsRewriter"/>
    /// records the answer of <see cref="Analysis.RejectionSites.HandlingFormOf(FunctionDecl, bool, Analysis.VariantDomainIndex, out Analysis.VariantDomain?)"/>
    /// when it types the subject, and every later consumer reads it through
    /// <see cref="Analysis.RejectionSites.HandlingOf"/>. Null means the subject
    /// is not the handling form, or was not determined.
    /// </summary>
    public RejectionHandling? Handling { get; init; }
}

/// <summary>
/// What a <c>match</c> over a rejecting call is over: the callee's success
/// type and its error union, with the kinds that union declares and the module
/// that declares it.
/// </summary>
public sealed record RejectionHandling(
    TypeRef Success, TypeRef Errors, string? ErrorsModule, IReadOnlyList<string> Kinds)
{
    /// <summary>
    /// How many aliases <see cref="Success"/> wraps its primitive in: 1 for
    /// <c>type Count: Integer</c>, 2 for an alias over that alias. The emitted
    /// alias is a record over its base, so a literal or comparison arm tests
    /// the primitive through that many <c>Value</c> properties.
    /// </summary>
    public int SuccessAliasHops { get; init; }

    /// <summary>
    /// For a call that rejects on more than one owner (#751): one form per
    /// owner, each with that owner's error and kinds, in the order the
    /// owners are named. <see cref="Kinds"/> is then every owner's kinds, and
    /// the error the call returns is the union that wraps each owner's value
    /// in its <c>Kind</c>. Null for a call of one owner.
    /// </summary>
    public IReadOnlyList<RejectionHandling>? Owners { get; init; }

    /// <summary>Value equality over the kinds, so two rewrites of one
    /// program compare equal.</summary>
    public bool Equals(RejectionHandling? other) =>
        other is not null
        && Success == other.Success
        && Errors == other.Errors
        && string.Equals(ErrorsModule, other.ErrorsModule, System.StringComparison.Ordinal)
        && System.Linq.Enumerable.SequenceEqual(Kinds, other.Kinds)
        && SuccessAliasHops == other.SuccessAliasHops
        && (Owners is null
            ? other.Owners is null
            : other.Owners is not null && System.Linq.Enumerable.SequenceEqual(Owners, other.Owners));

    public override int GetHashCode() =>
        unchecked((Success.GetHashCode() * 397) ^ Errors.GetHashCode() ^ Kinds.Count);
}

public record MatchArm(
    AstNode Pattern,
    AstNode? Guard,
    AstNode Body,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Decision table
// ---------------------------------------------------------------------------

public record TableExpr(
    IReadOnlyList<AstNode> InputVars,
    IReadOnlyList<TableRow> Rows,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>The bound type of each column the rewrite pass unwraps to
    /// the value its aliases hold, recorded for code generation, as
    /// <see cref="MatchExpr.EmissionSubjectType"/> is for a match. An entry
    /// is null where the pass left the column as written: the column then
    /// emits at the type the binder gives it.</summary>
    internal IReadOnlyList<object?>? EmissionColumnTypes { get; init; }

    /// <summary>The coverage domain of each column, recorded by the rewrite
    /// pass as <see cref="MatchExpr.CoverageDomain"/> is for a match subject.
    /// <see cref="Analysis.MatchArmSubsumption.ClosingRowIndex"/> reads it; an
    /// entry is null where the pass could not type the column, which is then
    /// an open domain.</summary>
    internal IReadOnlyList<object?>? ColumnCoverageDomains { get; init; }
}

public record TableRow(
    IReadOnlyList<AstNode> Patterns,
    AstNode Result,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Construction
// ---------------------------------------------------------------------------

/// <summary>Type construction: Page&lt;Product&gt; { Items: ..., PageNumber: 1 }.</summary>
public record ConstructExpr(
    TypeRef Type,
    IReadOnlyList<FieldAssignment> Assignments,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>
    /// True when the source wrote a trailing comma after the last assignment.
    /// The formatter (#216) uses it as the multi-line escape hatch (see
    /// <see cref="WithExpr.TrailingComma"/>). Ignored by every other consumer.
    /// </summary>
    public bool TrailingComma { get; init; }

    /// <summary>
    /// True when the C# rewriter wrote this node as the <c>Value</c> property
    /// pattern of an alias record over an <c>Option</c> (#1146). Match closure
    /// reads through such a wrap and through no other construct.
    /// </summary>
    public bool OptionAliasWrap { get; init; }

    /// <summary>
    /// True when the source wrote no type before the brace
    /// (<c>{ Amount: 10 }</c>, #1241 D14). The type is the shape its slot
    /// states; the rewrite writes it in as <see cref="Type"/>, and until then
    /// the name is empty.
    /// </summary>
    public bool Bare { get; init; }

    /// <summary>
    /// The fields as the source wrote them, where a record pattern writes a
    /// path: <c>Box { In.A: 3 }</c> parses as <c>Box { In: { A: 3 } }</c>,
    /// so every reader of a pattern reads <see cref="Assignments"/>, and the
    /// printers, the symbol graph and the repeated-field rule read these. Null
    /// where the two are one list. It is a parse-time snapshot: a rewrite of
    /// <see cref="Assignments"/> does not update it, so read it only for the
    /// author's spelling.
    /// </summary>
    internal IReadOnlyList<FieldAssignment>? WrittenAssignments { get; init; }

    /// <summary>True for the headless destructure the parser builds for a
    /// path: no source writes it, so a rule that judges the fields as written
    /// reads the record pattern's <see cref="WrittenAssignments"/> instead.</summary>
    internal bool FromPath { get; init; }

    /// <summary>Whether the rewriter wrote the <c>Variants</c> holder into
    /// <see cref="Type"/> (<c>Owner.Variants.Case</c>), so the segment is
    /// the holder whatever a type named <c>Variants</c> here would read as
    /// (<see cref="Analysis.Binding.ExpressionTypes.PatternUnionOwner"/>).</summary>
    internal bool HolderWrittenByTheRewrite { get; init; }
}

// ---------------------------------------------------------------------------
// Option helpers
// ---------------------------------------------------------------------------

public record SomeExpr(
    AstNode Value,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>True for the case written without its payload in an arm
    /// pattern (<c>Some s</c>, <c>Some =&gt;</c>, #1241 D16); its
    /// <see cref="Value"/> is then the wildcard.</summary>
    public bool NoPayload { get; init; }
}

public record NoneExpr(SourceLocation Location) : AstNode(Location);

// ---------------------------------------------------------------------------
// Patterns (#1241, D16)
// ---------------------------------------------------------------------------

/// <summary>
/// A case pattern that binds the value it matches: <c>Gone a</c>,
/// <c>Card c</c>, <c>Some s</c>, <c>Cash c when c.Amount &gt; 10</c>
/// (#1241, D16). <see cref="Case"/> is the case as a pattern of its own
/// (a variant, an enum member, a type case, <c>Some</c> or <c>None</c>, with
/// any payload); <see cref="Name"/> binds the whole value the case matches.
/// A lowercase name alone binds without a case, and stays an
/// <see cref="IdentifierExpr"/>.
/// </summary>
public record BindingPattern(
    AstNode Case,
    IdentifierExpr Name,
    SourceLocation Location
) : AstNode(Location);

/// <summary>
/// A type case written with type arguments in a pattern: the head of
/// <c>List&lt;Money&gt; xs =&gt;</c> over <c>union Amount(Money, List&lt;Money&gt;)</c>
/// (#1241, D8b). A type case without type arguments is written as its name,
/// as a variant is.
/// </summary>
public record TypeCasePattern(
    TypeRef Type,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Control flow
// ---------------------------------------------------------------------------

public record IfExpr(
    AstNode Condition,
    AstNode ThenBranch,
    AstNode ElseBranch,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>Whether the else branch uses the short <c>else if</c> spelling.</summary>
    public bool IsElseIf { get; init; }
}

// ---------------------------------------------------------------------------
// Collections
// ---------------------------------------------------------------------------

public record ListExpr(
    IReadOnlyList<AstNode> Elements,
    SourceLocation Location
) : AstNode(Location)
{
    /// <summary>
    /// True when the source wrote a trailing comma after the last element in a
    /// context that permits one (e.g. a verify event list). The formatter
    /// (#216) uses it as the multi-line escape hatch. Plain list literals never
    /// set it. Ignored elsewhere.
    /// </summary>
    public bool TrailingComma { get; init; }
}

// ---------------------------------------------------------------------------
// Lambda expression
// ---------------------------------------------------------------------------

/// <summary>Lambda expression: <c>param =&gt; body</c>.</summary>
public record LambdaExpr(
    string Parameter,
    AstNode Body,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Rounding
// ---------------------------------------------------------------------------

/// <summary>
/// Rounding: <c>operand rounded Mode &lt;target&gt;</c>, a postfix on a
/// multiplicative term. The target is one of two forms, distinguished by
/// <see cref="Increment"/>:
/// <list type="bullet">
///   <item><b>Scale</b> — <c>to DecimalPlaces</c>: round to N decimal places
///   (<see cref="Increment"/> is <see langword="null"/>). Example:
///   <c>totalBill / guestCount rounded HalfUp to 2</c>.</item>
///   <item><b>Increment</b> — <c>by Increment</c>: round to the nearest multiple
///   of a number (<see cref="DecimalPlaces"/> is unused). Example:
///   <c>rawPrice rounded HalfUp by 0.05</c> (nearest nickel).</item>
/// </list>
/// A rounded division is this node over a <c>/</c> <see cref="BinaryExpr"/>.
/// </summary>
public record RoundedExpr(
    AstNode Operand,
    string RoundingMode,
    int DecimalPlaces,
    SourceLocation Location,
    AstNode? Increment = null
) : AstNode(Location);
