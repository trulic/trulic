using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Analysis.Binding;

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
/// SEVEN positions ask one question: a value whose declared type is
/// <c>left</c> is written where a declared slot of type <c>right</c> is
/// required. <c>callee-return</c>, <c>body-let</c>, <c>callee-argument</c>,
/// <c>verify-row-slot</c>, <c>construction-field</c>, <c>example-value</c>
/// and <c>transition-update</c> must answer it the same way — they differ
/// only in the host code their emitted shape draws — and
/// <c>OperandTypeGridTests.EverySlotPosition_ClassifiesAPairTheSameWay</c>
/// measures that against the pipeline rather than deriving it.
/// </para>
/// <para>
/// The other THREE are each their own question, and each carries its own
/// branch in <c>OperandTypeGridTests.Predict</c>. A <c>branch-merge</c> is
/// typed by the host's common-type rule rather than by a declared slot, and
/// the language refuses a pair that rule joins to no type (TRULIC2115,
/// #1216); a
/// <c>row-operator</c> is analysis-owned TRULIC2116 for mismatched governed
/// scalars (#789); same-base pairs stay clean. A <c>where-clause</c> reaches
/// the documentation emitters
/// and the SMT encoder, which this classifier does not compile. They are
/// crossed here because those answers are worth pinning — crossing the merge's
/// rule against every pair is the reason the axis keeps them — not because they
/// restate the slot answer.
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
    /// What a declared scalar slot accepts (§3.1, #835), WRITTEN DOWN rather
    /// than computed from <c>ConversionLattice</c>. Every slot cell's expected side
    /// comes from here and its actual side from the pipeline, so a mutation of
    /// the production predicate moves one side only.
    /// <para>
    /// The single crossing against the production owner is
    /// <c>ScalarSlotFitTests.TheWrittenSlotTable_IsExactlyWhatTheFitOwnerAccepts</c>.
    /// A divergence fails there, loudly and once, instead of moving both sides
    /// of ten thousand cells together and failing nowhere.
    /// </para>
    /// </summary>
    public static readonly IReadOnlySet<string> SlotAcceptsByTheLanguage =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "Boolean|Boolean", "Bytes|Bytes", "CalendarDuration|CalendarDuration",
            "Date|Date", "LocalDateTime|LocalDateTime",
            "DayOfWeek|DayOfWeek", "Decimal|Decimal", "Duration|Duration", "Instant|Instant",
            "Integer|Decimal", "Integer|Integer", "Integer|Rational", "Decimal|Rational", "Rational|Rational",
            "String|String", "Time|Time", "Uuid|Uuid", "Zone|Zone",
        };

    /// <summary>Whether the language accepts <paramref name="value"/> at a
    /// <paramref name="slot"/> slot, by the table above.</summary>
    public static bool SlotAccepts(string value, string slot) =>
        SlotAcceptsByTheLanguage.Contains($"{value}|{slot}");

    /// <summary>
    /// What <c>==</c> / <c>!=</c> accepts (#789, TRULIC2116), WRITTEN DOWN
    /// rather than computed from <c>ConversionLattice</c>. §3.1's numeric widenings
    /// are a SLOT rule, so this is identity and not
    /// <see cref="SlotAcceptsByTheLanguage"/> narrowed — the two tables differ
    /// by the seven widening rows, and writing this one out is what lets a cell
    /// notice if they ever converge.
    /// <para>
    /// The single crossing against the production owner is
    /// <c>ScalarSlotFitTests.TheWrittenEqualityTable_IsExactlyWhatTheFitOwnerAccepts</c>.
    /// A divergence fails there, loudly and once, instead of moving both sides
    /// of nine hundred cells together and failing nowhere.
    /// </para>
    /// </summary>
    public static readonly IReadOnlySet<string> EqualityAcceptsByTheLanguage =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "Boolean|Boolean", "Bytes|Bytes", "CalendarDuration|CalendarDuration",
            "Date|Date", "LocalDateTime|LocalDateTime", "DayOfWeek|DayOfWeek", "Decimal|Decimal",
            "Duration|Duration", "Instant|Instant",
            "Integer|Integer", "Integer|Decimal", "Integer|Rational", "Decimal|Integer", "Decimal|Rational", "Rational|Integer", "Rational|Decimal", "Rational|Rational", "String|String", "Time|Time", "Uuid|Uuid", "Zone|Zone",
        };

    /// <summary>Whether the language accepts <paramref name="left"/> against
    /// <paramref name="right"/> at an equality site, by the table above.</summary>
    public static bool EqualityAccepts(string left, string right) =>
        EqualityAcceptsByTheLanguage.Contains($"{left}|{right}");

    /// <summary>
    /// The names a zero guard is WRITABLE over — the numeric scalars, written
    /// down here rather than read back from <c>ConversionLattice.IsNumeric</c>.
    /// Every other governed name is a divisor <c>DivisionGuardAnalyzer</c>
    /// declines (#789), because `b != 0` over one is itself TRULIC2116.
    /// <para>
    /// Crossed against the production owner once, by
    /// <c>ScalarSlotFitTests.TheWrittenGuardableDivisors_AreExactlyTheNumericScalars</c>.
    /// </para>
    /// </summary>
    public static readonly IReadOnlySet<string> GuardableDivisorsByTheLanguage =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "Decimal", "Integer", "Rational",
        };

    /// <summary>
    /// Whether a bare CONSTANT of <paramref name="value"/>'s type reads as the
    /// SLOT's scalar rather than as its own. Written down here rather than read
    /// back from <c>NumericNarrowingAnalyzer</c>, so the test layer supplies one
    /// side of every literal cell and the pipeline the other.
    /// <para>
    /// The pairing is the emitter's: a numeric constant spells a numeric slot,
    /// and a string literal spells <c>String</c> or one of the six scalars
    /// <see cref="CommonEmitter.StringLiteralScalarNames"/> lists. A number at a
    /// <c>Date</c> slot spells nothing, so it is the slot rule's after all.
    /// </para>
    /// </summary>
    public static bool ConstantTargetTypes(string value, string slot) => value switch
    {
        "String" => slot == "String"
            || CommonEmitter.StringLiteralScalarNames.Contains(slot, StringComparer.Ordinal),
        "Boolean" => slot == "Boolean",
        // A whole-number constant spells any numeric slot; a fractional one
        // spells only a `Decimal`. `1.50` at an `Integer` slot is CS0266, so
        // it never target-typed.
        "Integer" => slot is "Decimal" or "Integer" or "Rational",
        "Decimal" or "Rational" => slot is "Decimal" or "Rational",
        _ => false,
    };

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
        "construction-field",
        "example-value",
        "transition-update",
        "row-operator",
        "where-clause",
    ];

    /// <summary>
    /// How the value REACHES the position. The axis is closed against
    /// <c>ExpressionTypes.TypeNameOf</c> — the one owner of "what type
    /// is this expression" — by
    /// <c>OperandTypeGridTests.EveryExpressionKindTheTypeOwnerResolves_IsCoveredByAFeed</c>,
    /// which reads the node kinds it dispatches on out of its IL.
    /// </summary>
    public static readonly IReadOnlyList<string> Feeds =
        ["literal", "parameter", "let", "call", "qualified-call", "member"];

    /// <summary>
    /// The feeds a verify-shaped ROW admits. A <c>verify</c> row and a row's
    /// expectation are EXPRESSIONS with no enclosing statement list and no
    /// parameter in scope — the row's input tuple binds positionally rather
    /// than naming the parameters — so neither the <c>parameter</c> nor the
    /// <c>let</c> feed has a spelling there.
    /// </summary>
    public static readonly IReadOnlyList<string> RowFeeds =
        ["literal", "call", "qualified-call", "member"];

    /// <summary>
    /// The feeds a <c>verify … forall</c>'s <c>where</c> filter admits. Unlike a row, the
    /// filter DOES have a named parameter in scope:
    /// <c>ExpressionRootEnumerator.QuantifiedRoots</c> seeds its scope with the
    /// owner's parameters for a proof, adds the <c>forall</c> bindings, and
    /// yields the <c>where</c> node with that scope — so a filter can name a
    /// parameter, and the cells that route reaches are exactly the ones the
    /// proof-tier work will move. It is still an expression with no statement
    /// list, so the <c>let</c> feed has no spelling.
    /// </summary>
    public static readonly IReadOnlyList<string> WhereFeeds =
        ["literal", "parameter", "call", "qualified-call", "member"];

    /// <summary>Whether a position sits in a statement list, which is what the
    /// <c>let</c> and <c>parameter</c> feeds need.</summary>
    public static bool AdmitsStatementFeeds(string position) =>
        position is "callee-return" or "body-let" or "callee-argument" or "branch-merge"
            or "construction-field";

    public static IReadOnlyList<string> FeedsFor(string position) => position switch
    {
        "where-clause" => WhereFeeds,
        _ => AdmitsStatementFeeds(position) ? Feeds : RowFeeds,
    };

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
        "Integer" => "42",
        "Decimal" or "Rational" => "1.50",
        "String" => "\"abc\"",
        "Uuid" => "Uuid(\"11111111-1111-1111-1111-111111111111\")",
        "Date" => "Date(\"2026-01-20\")",
        "Time" => "Time(\"12:00:00\")",
        "Instant" => "Instant(\"2026-01-20T12:00:00Z\")",
        "LocalDateTime" => "LocalDateTime(\"2026-01-20T12:00\")",
        "Duration" => "Duration(\"P180D\")",
        "Bytes" => "Bytes.FromHex(\"00ff\")",
        "DayOfWeek" => "DayOfWeek.Sunday",
        "Zone" => "Zone.Utc",
        "CalendarDuration" => "CalendarDuration.Months(1)",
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
        var (decls, statements, expr, alsoFiles) = FeedOf(feed, left);
        var parameter = feed == "parameter" ? $"p: {left}" : "";
        var parameterRow = feed == "parameter" ? Sample(left) : "";
        // The filter's owner already names one parameter, so its fed parameter
        // is appended rather than substituted, and every row it carries gains
        // the matching input.
        var alsoParameter = feed == "parameter" ? $", p: {left}" : "";
        var alsoParameterRow = feed == "parameter" ? $", {Sample(left)}" : "";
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
            // the reference calls out as reaching the claim tiers (§4.8.4).
            // The `forall` binding is deliberately NOT the fed name: the feed
            // under test is the owner's parameter, which is in scope here only
            // because the filter's scope is seeded from it.
            "where-clause" => head + Sink(right)
                + $"pure Target(n: Integer{alsoParameter}): Boolean\n"
                + $"  verify \"the slot, not the value\" {{\n    (1{alsoParameterRow}) == true\n  }}\n"
                + $"  verify \"the filter carries the slot\" forall (n: Integer) where Sink({expr}) {{\n"
                + $"    (n{alsoParameterRow}) == true\n  }}\n"
                + "{\n  return n == n;\n}\n",

            // A construction FIELD is a scalar landing site inside an
            // aggregate: `NumericNarrowingAnalyzer.WalkValueSites` resolves each
            // root construction field's declared type.
            "construction-field" => head + Aggregate(right, Sample(right))
                + $"pure Target({parameter}): Boolean\n"
                + $"  verify \"the slot, not the value\" {{\n    ({parameterRow}) == true\n  }}\n"
                + $"{{\n{statements}  let d = Doc {{ F: {expr} }};\n  return d == d;\n}}\n",

            // An `example` value is the same site reached from a DECLARATION:
            // `WalkStructureMembers` resolves it before calling `CheckValue`.
            "example-value" => head + Aggregate(right, expr)
                + "pure Target(): Boolean\n"
                + "  verify \"the slot, not the value\" {\n    () == true\n  }\n"
                + "{\n  return true;\n}\n",

            // The same field walk reached through a transition ARROW rather than
            // an `example`: `WalkStructureMembers` hands both to
            // `CheckFieldAssignment`, so a position crossing only the example
            // half cannot tell the day one of the two stops being walked.
            "transition-update" => head + TransitionUpdate(right, expr),

            _ => throw new ArgumentOutOfRangeException(nameof(position), position, "No such position"),
        };

        return [.. alsoFiles, ("Cell.trulic", source)];
    }

    /// <summary>The aggregate whose one field is the scalar slot under test.</summary>
    private static string Aggregate(string right, string value) =>
        $"shape Doc {{\n  F: {right}\n\n  example Only {{\n    F: {value}\n  }}\n}}\n\n";

    /// <summary>
    /// The same aggregate, with the scalar arriving through a transition
    /// arrow's <c>with</c> update instead of an <c>example</c>. A shape rather
    /// than an entity, so the site reaches the slot owner through the same
    /// <c>ShapeDecl</c> dispatch the example half does.
    /// <para>
    /// The happy-path row is required (TRULIC3001) and asserts the STATE
    /// change, not the field, so it does not restate the value under test.
    /// </para>
    /// </summary>
    private static string TransitionUpdate(string right, string value) => $$"""
        union DocStatus {
          A
          B
        }

        shape Doc {
          Status: DocStatus
          F: {{right}}

          transitions on Status {
            Go {
              A => B
                with { F: {{value}} }
            }

            Back {
              B => A
            }

            verify "the update lands" {
              Go(Doc.Only) is { Status: DocStatus.B }
            }
          }

          example Only {
            Status: DocStatus.A
            F: {{Sample(right)}}
          }
        }

        pure Target(): Boolean
          verify "the slot, not the value" {
            () == true
          }
        {
          return true;
        }

        """;

    /// <summary>
    /// The declarations, statements, expression and extra MODULES one feed
    /// needs. The last is empty for every route but the qualified call, which
    /// is a spelling only a second module can produce.
    /// </summary>
    private static (string Decls, string Statements, string Expr,
        IReadOnlyList<(string Name, string Source)> Files) FeedOf(string feed, string left) =>
        feed switch
        {
            "literal" => ("", "", Sample(left), []),
            "parameter" => ("", "", "p", []),
            "let" => ("", $"  let fed: {left} = {Sample(left)};\n", "fed", []),
            "call" => (Source(left), "", "Source()", []),

            // A qualified call resolves through a different branch of
            // `ExpressionTypes.TypeNameOf` than a bare one — the
            // callee's return type is read from the IMPORT index (#603).
            "qualified-call" => (
                $"import {LibModule} as Lib\n\n",
                "",
                "Lib.Source()",
                [("Lib.trulic", $"module {LibModule}\n\n" + Source(left))]),

            // A member read: the field's declared type answers, through the
            // resolver's member branch rather than a callee's signature.
            "member" => (
                $"shape Holder {{\n  F: {left}\n\n  example Only {{\n    F: {Sample(left)}\n  }}\n}}\n\n",
                "",
                $"Holder {{ F: {Sample(left)} }}.F",
                []),

            _ => throw new ArgumentOutOfRangeException(nameof(feed), feed, "No such feed"),
        };

    private const string LibModule = "Test.OperandGridLib";

    private static string Source(string left) =>
        $"pure Source(): {left}\n  verify \"the source's own value\" {{\n"
        + $"    () == {Sample(left)}\n  }}\n{{\n  return {Sample(left)};\n}}\n\n";

    private static string Sink(string right) =>
        $"pure Sink(v: {right}): Boolean\n"
        + $"  verify \"the sink's own slot\" {{\n    ({Sample(right)}) == true\n  }}\n"
        + "{\n  return v == v;\n}\n\n";
}
