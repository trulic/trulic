using System;
using System.Globalization;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Runtime;

namespace Trulic.Verification.Smt;

/// <summary>
/// The whole number a time literal denotes, in the unit
/// <c>SmtEncodingPolicy.SortFamily</c> puts its type on (ADR-0029, #828).
/// <para>
/// The parse is the RUNTIME's, never a second reading of the same text. A
/// literal is lowered by <c>CommonEmitter.StringLiteralScalars</c>, so the rule
/// computes its value through
/// <see cref="TrulicDuration.Parse"/> and the three BCL parses that table
/// names. Reading the text any other way here would discharge the proof
/// against a different number than the rule computes, and the tier would start
/// lying. <c>EncoderTypeContextTests</c> crosses every spelling of one value
/// against an independently built one.
/// </para>
/// <para>
/// <c>DateTime</c> is absent, and its absence is #831 rather than an omission.
/// The name is on the uninterpreted family, so no <c>DateTime</c> term reaches
/// integer arithmetic; a literal that answered a tick count here would put it
/// back on <c>Instant</c>'s tick line, which is the unsoundness #831 removed.
/// <c>Uuid</c> is absent for the same reason one step further out: its sort
/// carries no count at all.
/// </para>
/// </summary>
internal static class SmtTimeLiteral
{
    /// <summary>
    /// The count <paramref name="text"/> denotes as a
    /// <paramref name="baseTypeName"/>, or null when that name spells no
    /// literal the Int sort can carry, or when the text is outside the parse.
    /// </summary>
    public static long? WholeNumberFor(string? baseTypeName, string text)
    {
        if (baseTypeName is null || text is null) return null;

        try
        {
            return baseTypeName switch
            {
                // Ticks from the epoch. `UtcTicks` is the offset-zero reading,
                // which is where every generated ingress puts an instant — so a
                // `+02:00` spelling and its `Z` spelling give ONE number, not
                // merely one moment.
                "Instant" => DateTimeOffset
                    .Parse(text, CultureInfo.InvariantCulture, InstantStyles)
                    .UtcTicks - SmtTypeMapping.UnixEpochTicks,
                // Days from the epoch day.
                "Date" => DateOnly.Parse(text, CultureInfo.InvariantCulture).DayNumber
                    - SmtTypeMapping.UnixEpochDayNumber,
                // Ticks from midnight.
                "Time" => TimeOnly.Parse(text, CultureInfo.InvariantCulture).Ticks,
                // The one row whose parse is EXACTLY the accepted set, and the
                // one the boundary parser itself calls.
                "Duration" => TrulicDuration.Parse(text).Ticks,
                _ => null,
            };
        }
        catch (FormatException)
        {
            // Analysis refuses every literal these would throw on, so this arm
            // is reached only by text no boundary parser accepted. Answering
            // null refuses the obligation instead of failing the run.
            return null;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether <paramref name="node"/> is a string literal that spells a
    /// <paramref name="baseTypeName"/> value. Asked at a SLOT, where the
    /// declared type is known and the term's tag is not: a Z3 numeral is
    /// hash-consed, so the count a literal encodes to is the same AST node as
    /// any other integer of that value and can carry no tag of its own.
    /// </summary>
    public static bool Spells(AstNode node, string? baseTypeName) =>
        node is LiteralExpr { Kind: LiteralKind.String } lit
        && WholeNumberFor(baseTypeName, lit.RawValue) is not null;

    /// <summary>
    /// The styles the boundary parses an instant under, DERIVED from
    /// <see cref="HostInstantFormats"/> rather than spelled again. That table
    /// is the single owner of the rule "the offset comes from the value, never
    /// from the machine", and a restated flag set is exactly the drift it
    /// already caught once.
    /// </summary>
    private static readonly DateTimeStyles InstantStyles =
        HostInstantFormats.RenderCSharpStyles()
            .Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(flag => flag[(flag.LastIndexOf('.') + 1)..])
            .Aggregate(
                DateTimeStyles.None,
                (styles, flag) => styles | Enum.Parse<DateTimeStyles>(flag));
}
