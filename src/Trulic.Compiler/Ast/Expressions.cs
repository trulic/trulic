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
) : AstNode(Location);

/// <summary>
/// The verify/proof/conjecture subject keyword <c>it</c> (ADR-0012): denotes
/// the block's attached declaration (function, transition, projection). It may
/// appear anywhere in a row, any number of times, so real algebraic properties
/// become writable — <c>it(a, b) == it(b, a)</c> (commutativity),
/// <c>it(it(x, 0, 10), 0, 10) == it(x, 0, 10)</c> (idempotence). Applied to
/// arguments (<c>it(args)</c>) it is a <see cref="CallExpr"/> whose target is
/// this node. A row-leading parenthesized argument list is the sugar for the
/// leading subject application and is stored directly in
/// <see cref="Declarations.VerifyAssertion.Inputs"/> rather than as an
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
) : AstNode(Location);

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
) : AstNode(Location);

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
) : AstNode(Location);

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
) : AstNode(Location);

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
}

// ---------------------------------------------------------------------------
// Option helpers
// ---------------------------------------------------------------------------

public record SomeExpr(
    AstNode Value,
    SourceLocation Location
) : AstNode(Location);

public record NoneExpr(SourceLocation Location) : AstNode(Location);

// ---------------------------------------------------------------------------
// Control flow
// ---------------------------------------------------------------------------

public record IfExpr(
    AstNode Condition,
    AstNode ThenBranch,
    AstNode ElseBranch,
    SourceLocation Location
) : AstNode(Location);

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
// Division with rounding
// ---------------------------------------------------------------------------

/// <summary>
/// Rounded division: <c>left / right rounded Mode &lt;target&gt;</c>. The target
/// is one of two forms, distinguished by <see cref="Increment"/>:
/// <list type="bullet">
///   <item><b>Scale</b> — <c>to DecimalPlaces</c>: round to N decimal places
///   (<see cref="Increment"/> is <see langword="null"/>). Example:
///   <c>totalBill / guestCount rounded HalfUp to 2</c>.</item>
///   <item><b>Increment</b> — <c>by Increment</c>: round to the nearest multiple
///   of a number (<see cref="DecimalPlaces"/> is unused). Example:
///   <c>rawPrice / 1 rounded HalfUp by 0.05</c> (nearest nickel).</item>
/// </list>
/// </summary>
public record RoundedDivisionExpr(
    AstNode Left,
    AstNode Right,
    string RoundingMode,
    int DecimalPlaces,
    SourceLocation Location,
    AstNode? Increment = null
) : AstNode(Location);
