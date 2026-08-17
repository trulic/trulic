using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The literal spelling every scalar with a string form carries:
/// <c>Instant("2026-01-01T00:00:00Z")</c>, <c>Date("2026-01-01")</c>,
/// <c>Time("09:30:00")</c>, <c>DateTime("2026-01-01T09:30:00")</c>,
/// <c>Duration("P180D")</c> and <c>Uuid("…")</c> (ADR-0029).
/// <para>
/// Each spelling matches what <c>.text</c> already prints, so the text a value
/// renders to is the text that spells it back. Before this, the shape parsed,
/// analysed clean, and emitted a call to a name nothing declares (#677).
/// </para>
/// <para>
/// The NAME SET is read from <see cref="CodeGen.CommonEmitter.StringLiteralScalarNames"/>
/// — the table that decides what a string literal lowers to in a target-typed
/// position — so the constructor spelling and the target-typed spelling can
/// never name different types. A scalar that gains a lowering gains a
/// constructor with no second edit.
/// </para>
/// </summary>
public static class ScalarLiteralConstructors
{
    /// <summary>The scalar names a one-string-literal call constructs.</summary>
    public static IReadOnlyCollection<string> Names { get; } =
        new HashSet<string>(
            CodeGen.CommonEmitter.StringLiteralScalarNames,
            System.StringComparer.Ordinal);

    /// <summary>
    /// The scalar this call spells a literal of, with the literal it carries —
    /// or <c>null</c> when the call is not a literal spelling.
    /// <para>
    /// A BARE identifier head only. A dotted head is a member path or a
    /// qualified call, and reading its last segment would claim
    /// <c>Lib.Instant(x)</c> is a literal on the strength of a name. The single
    /// argument must be a STRING LITERAL: a computed argument names a run-time
    /// parse, which is the boundary parser's job and not a literal's.
    /// </para>
    /// </summary>
    public static (string TypeName, LiteralExpr Literal)? Classify(CallExpr call)
    {
        if (call is null) return null;
        if (call.Target is not IdentifierExpr head) return null;
        if (!Names.Contains(head.Name)) return null;
        if (call.Arguments.Count != 1) return null;
        return call.Arguments[0] is LiteralExpr { Kind: LiteralKind.String } literal
            ? (head.Name, literal)
            : null;
    }

    /// <summary>Whether <paramref name="node"/> is a literal spelling.</summary>
    public static bool IsLiteralSpelling(AstNode node) =>
        node is CallExpr call && Classify(call) is not null;
}
