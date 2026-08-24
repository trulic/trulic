using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Fixture generator for the operand-type grid: one type name meets another at
/// a POSITION, having arrived there by a FEED.
/// <para>
/// Every axis is read from an owner rather than listed here, so a new value on
/// any of them crosses every value of the other two without an edit. The three
/// owners are named on <see cref="Names"/>, <see cref="Positions"/> and
/// <see cref="Feeds"/>.
/// </para>
/// <para>
/// The meeting is UNIFORM: a value whose declared type is <c>left</c> is
/// written where a value of type <c>right</c> is required. That is what lets
/// POSITION be an axis rather than seven separate questions — the cell asks the
/// same thing everywhere, and a position that answers it differently is the
/// finding, not a fixture difference.
/// </para>
/// </summary>
internal static class OperandTypeGrid
{
    /// <summary>
    /// The type names, from <see cref="CommonEmitter.HostMappedScalarNames"/> —
    /// the built-in vocabulary walked by the scalar ABI, filtered to the names
    /// that lower to a DIFFERENT host type.
    /// <para>
    /// A name with no ABI row lowers to itself, so it emits as a C# type
    /// nothing declares. Every cell over it would be CS0246 and would say
    /// nothing about the slot. That exclusion is the walk's, not a list here: a
    /// hand-written seed filtered by the same predicate can only ever return a
    /// subset of the seed, so a name that GAINS an ABI row would stay invisible.
    /// </para>
    /// </summary>
    public static readonly IReadOnlyList<string> Names =
        CommonEmitter.HostMappedScalarNames.OrderBy(n => n, StringComparer.Ordinal).ToArray();

    /// <summary>
    /// Where the pair meets. The axis is closed against
    /// <c>NumericNarrowingAnalyzer</c> — the owner of "does this value fit this
    /// declared slot", which is the question these cells ask — by
    /// <c>OperandTypeGridTests.EverySiteTheSlotOwnerWalks_IsCoveredByAPosition</c>:
    /// the AST node kinds that analyzer's site walks dispatch on are read out of
    /// its IL, and each one must map to a position here or be declined in
    /// writing. Teaching that analyzer a new site fails the gate until this axis
    /// covers it.
    /// </summary>
    public static readonly IReadOnlyList<string> Positions =
    [
        "callee-return",
        "body-let",
        "callee-argument",
        "branch-merge",
        "verify-row-slot",
        "row-operator",
        "where-clause",
    ];

    /// <summary>
    /// How the value REACHES the position. The axis is closed against
    /// <c>ExpressionTypes.ResolveDeclaredType</c> — the one owner of "what type
    /// is this expression" — by
    /// <c>OperandTypeGridTests.EveryExpressionKindTheTypeOwnerResolves_IsCoveredByAFeed</c>,
    /// which reads the node kinds it dispatches on out of its IL.
    /// </summary>
    public static readonly IReadOnlyList<string> Feeds =
        ["literal", "parameter", "let", "call"];

    /// <summary>
    /// The feeds a specification row admits. A <c>verify</c> row, a row's
    /// expectation and a <c>proof</c>'s <c>where</c> filter are EXPRESSIONS with
    /// no enclosing statement list and no parameter in scope — a row's input
    /// tuple binds positionally rather than naming the parameters — so neither
    /// the <c>parameter</c> nor the <c>let</c> feed has a spelling there. The
    /// drop is 3 positions x 2 feeds, and it is logged rather than silent: the
    /// grid's own turnstile re-derives this set from
    /// <see cref="AdmitsStatementFeeds"/>.
    /// </summary>
    public static readonly IReadOnlyList<string> RowFeeds = ["literal", "call"];

    /// <summary>Whether a position sits in a statement list, which is what the
    /// <c>let</c> and <c>parameter</c> feeds need.</summary>
    public static bool AdmitsStatementFeeds(string position) =>
        position is "callee-return" or "body-let" or "callee-argument" or "branch-merge";

    public static IReadOnlyList<string> FeedsFor(string position) =>
        AdmitsStatementFeeds(position) ? Feeds : RowFeeds;

    /// <summary>
    /// A value of each type, in the spelling an expression position takes.
    /// Written down here rather than read back from the emitter, so this file
    /// supplies one side of every measurement and the pipeline the other.
    /// <para>
    /// The <c>String</c> sample is deliberately a text that denotes no other
    /// scalar. A sample chosen to parse as its target would measure the sample
    /// rather than the slot.
    /// </para>
    /// </summary>
    public static string Sample(string type) => type switch
    {
        "Boolean" => "true",
        "Integer" or "Int64" or "Int32" => "42",
        "Decimal" => "1.50",
        "String" => "\"abc\"",
        "Uuid" => "Uuid(\"11111111-1111-1111-1111-111111111111\")",
        "Date" => "Date(\"2026-01-20\")",
        "Time" => "Time(\"12:00:00\")",
        "Instant" => "Instant(\"2026-01-20T12:00:00Z\")",
        "DateTime" => "DateTime(\"2026-01-20T12:00\")",
        "Duration" => "Duration(\"P180D\")",
        "Bytes" => "Bytes.FromHex(\"00ff\")",
        "DayOfWeek" => "DayOfWeek.Sunday",
        "Zone" => "Zone.Utc",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "No sample value"),
    };

    /// <summary>
    /// The module for one cell. <paramref name="left"/> is the type of the
    /// value that arrives; <paramref name="right"/> is the type the position
    /// requires.
    /// </summary>
    public static IReadOnlyList<(string Name, string Source)> Build(
        string position, string left, string right, string feed)
    {
        var (decls, statements, expr) = FeedOf(feed, left);
        var parameter = feed == "parameter" ? $"p: {left}" : "";
        var parameterRow = feed == "parameter" ? Sample(left) : "";
        var head = "module Test.OperandGrid\n\n" + decls;

        var source = position switch
        {
            "callee-return" => head
                + $"pure Target({parameter}): {right}\n"
                + $"  verify \"the slot, not the value\" {{\n    ({parameterRow}) == {Sample(right)}\n  }}\n"
                + $"{{\n{statements}  return {expr};\n}}\n",

            "body-let" => head
                + $"pure Target({parameter}): Boolean\n"
                + $"  verify \"the slot, not the value\" {{\n    ({parameterRow}) == true\n  }}\n"
                + $"{{\n{statements}  let slot: {right} = {expr};\n  return slot == slot;\n}}\n",

            "callee-argument" => head + Sink(right)
                + $"pure Target({parameter}): Boolean\n"
                + $"  verify \"the slot, not the value\" {{\n    ({parameterRow}) == true\n  }}\n"
                + $"{{\n{statements}  return Sink({expr});\n}}\n",

            "branch-merge" => head
                + $"pure Target({parameter}): Boolean\n"
                + $"  verify \"the slot, not the value\" {{\n    ({parameterRow}) == true\n  }}\n"
                + $"{{\n{statements}  let merged = if (true) {{ {expr} }} else {{ {Sample(right)} }};\n"
                + "  return merged == merged;\n}\n",

            // The row's input tuple binds positionally into the parameter.
            "verify-row-slot" => head
                + $"pure Target(v: {right}): Boolean\n"
                + $"  verify \"the slot, not the value\" {{\n    ({expr}) == true\n  }}\n"
                + "{\n  return v == v;\n}\n",

            // The row's `==` puts the expectation against the declared result.
            "row-operator" => head
                + $"pure Target(): {right}\n"
                + $"  verify \"the slot, not the value\" {{\n    () == {expr}\n  }}\n"
                + $"{{\n  return {Sample(right)};\n}}\n",

            // A call argument inside a proof's `where` filter — the position
            // the reference calls out as reaching the claim tiers (SS4.8.4).
            "where-clause" => head + Sink(right)
                + "pure Target(n: Integer): Boolean\n"
                + "  verify \"the slot, not the value\" {\n    (1) == true\n  }\n"
                + $"  proof \"the filter carries the slot\" forall (n: Integer) where Sink({expr}) {{\n"
                + "    (n) == true\n  }\n"
                + "{\n  return n == n;\n}\n",

            _ => throw new ArgumentOutOfRangeException(nameof(position), position, "No such position"),
        };

        return [("Cell.trulic", source)];
    }

    /// <summary>The declarations, statements and expression one feed needs.</summary>
    private static (string Decls, string Statements, string Expr) FeedOf(string feed, string left) =>
        feed switch
        {
            "literal" => ("", "", Sample(left)),
            "parameter" => ("", "", "p"),
            "let" => ("", $"  let fed: {left} = {Sample(left)};\n", "fed"),
            "call" => (
                $"pure Source(): {left}\n  verify \"the source's own value\" {{\n"
                + $"    () == {Sample(left)}\n  }}\n{{\n  return {Sample(left)};\n}}\n\n",
                "",
                "Source()"),
            _ => throw new ArgumentOutOfRangeException(nameof(feed), feed, "No such feed"),
        };

    private static string Sink(string right) =>
        $"pure Sink(v: {right}): Boolean\n"
        + $"  verify \"the sink's own slot\" {{\n    ({Sample(right)}) == true\n  }}\n"
        + "{\n  return v == v;\n}\n\n";
}
