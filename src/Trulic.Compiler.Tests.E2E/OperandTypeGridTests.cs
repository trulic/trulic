using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The operand-type grid: <b>position x name pair x feed</b>, crossed
/// mechanically (#793 item 1, #836).
/// <para>
/// #831 shipped after twelve soundness reviews, nine of whose defects were ONE
/// missing question met at nine sites, every one found by hand. A grid over
/// these three axes finds that class; a fourth hand-written case does not. The
/// axes are crossed here so a new value on any of them crosses every value of
/// the other two without an edit — see <see cref="OperandTypeGrid"/> for the
/// owner each axis is read from.
/// </para>
/// <para>
/// The cell's property is its CLASSIFICATION — <c>clean</c>, the exact Trulic
/// diagnostic code, or the exact Roslyn code — never a golden of the emitted
/// text. Crossing a derived grid with whole-output pinning multiplies cells by
/// text, and this grid has more than ten thousand cells
/// (<see cref="TheGrid_HasExactlyThesePerFamilyCounts"/> holds the figure).
/// </para>
/// <para>
/// The oracle is a RULE rather than an enumeration, and the convention that
/// makes that acceptable is written down in <c>AGENTS.md</c>: each table's
/// fallthrough direction follows WHO OWNS THE QUESTION — which way round each
/// of these runs is stated once, at <see cref="Predict"/> — every rule carries
/// its issue number as DATA
/// (<see cref="Reason"/>) so
/// <see cref="EveryNonCleanCell_ResolvesToANamedIssue"/> can assert the
/// linkage a listed baseline would have given by hand, and
/// <see cref="TheGrid_HasExactlyThesePerFamilyCounts"/> pins each family's
/// size. The cost of the derived form is that retirement is not uniform with
/// the <c>ConstructMatrix/matrix-baseline.txt</c> convention: when #835 lands
/// it edits <see cref="SlotAccepts"/> and those counts rather than deleting
/// baseline lines.
/// </para>
/// <para>
/// This class records what <c>main</c> does; it changes nothing. The
/// <c>invariant-violation</c> families of
/// <see cref="TheGrid_HasExactlyThesePerFamilyCounts"/> sum to 8,511 of the
/// grid's 11,475 cells — 74%, over every cell the axes cross, the
/// <c>where-clause</c> cells nothing here compiles included: at <c>6a5315b</c>
/// a scalar slot asks NO compatibility question, so 202 of 225 name pairs
/// reach the host compiler rather than a Trulic refusal. That is the shape
/// the plan's later PRs exist to flip, and every flip fails a cell here rather
/// than passing unnoticed.
/// </para>
/// </summary>
public class OperandTypeGridTests
{
    // ---------------------------------------------------------------------
    // Why a cell is what it is, carried as data
    // ---------------------------------------------------------------------

    /// <summary>
    /// Why a rule answers as it does, carried as DATA so
    /// <see cref="EveryNonCleanCell_ResolvesToANamedIssue"/> can fail when a
    /// rule stops naming one.
    /// <para>
    /// Two forms and no third. A <see cref="Defect"/> holds an issue NUMBER; a
    /// <see cref="Spec"/> holds a reference SECTION, resolved against
    /// <c>docs/language-reference.md</c>'s own headings by
    /// <see cref="EverySpecCitation_ResolvesToASectionOfTheReference"/>. The
    /// union is closed by accessibility, and each form renders its own prefix,
    /// so a citation in the wrong convention is unwritable rather than merely
    /// untested.
    /// </para>
    /// </summary>
    private abstract record Reason(string What)
    {
        public abstract string Id { get; }
    }

    private sealed record Defect(int Issue, string What) : Reason(What)
    {
        public override string Id => $"#{Issue}";
    }

    private sealed record Spec(string Section, string What) : Reason(What)
    {
        public override string Id => $"§{Section}";
    }

    private static readonly Reason MissingSlotRule = new Defect(
        835,
        "a scalar slot asks no compatibility question, so an unaccepted pair reaches the host");

    private static readonly Reason SlotRuleRefusal = new Spec(
        "3.1",
        "a scalar slot takes its own type or a wider number, and the language refuses every other pair");

    private static readonly Reason GenericEqualitySite = new Defect(
        789, "the row's `==` lowers through one generic equality");

    private static readonly Reason LiteralTextRule = new Spec(
        "3.1",
        "a bare literal target-types, and the text rule refuses one that names no value of the stated type");

    private static readonly Reason InventedZone = new Defect(
        835,
        "host-accepted through a conversion that reads TimeZoneInfo.Local, so the value carries a zone the author never wrote");

    /// <summary>
    /// Why the pipeline answered <c>clean</c>. The word is several distinct
    /// states at <c>6a5315b</c> — the members below name each — and a cell that
    /// cannot tell them apart cannot report the day one becomes another. The
    /// sharpest case is
    /// <c>where-clause</c>: 202 of its 225 pairs per feed are mismatched, and
    /// pinning them as bare <c>clean</c> would read as "accepted".
    /// </summary>
    private enum Because
    {
        /// <summary>A bare literal target-typed to the slot and the text rule did not refuse it.</summary>
        LiteralTargetTyped,

        /// <summary>No Trulic question was asked; the host's own conversion or common-type rule took it.</summary>
        HostAccepted,

        /// <summary>Host-accepted, and the conversion invents a zone (#835).</summary>
        HostInventedAZone,

        /// <summary>
        /// The position's cells reach the documentation emitters
        /// (<c>DocumentationMarkdownEmitter</c>, <c>DocumentationJsonEmitter</c>)
        /// and the SMT encoder, none of which this classifier compiles. The
        /// filter IS lowered — it is not lowered to anything Roslyn sees.
        /// </summary>
        NotClassifiedHere,
    }

    /// <summary>
    /// One cell's prediction. <see cref="Family"/> names the rule that produced
    /// it, so a count can be asserted per rule rather than per rendered code —
    /// two rules answer <c>CS1503</c> and they are not the same claim.
    /// </summary>
    private sealed record Prediction(string Expectation, string Family, Because? Because, Reason? Reason);

    private static Prediction Clean(string family, Because because, Reason? reason = null) =>
        new("clean", family, because, reason);

    private static Prediction Breaks(string expectation, string family, Reason reason) =>
        new(expectation, family, null, reason);

    // ---------------------------------------------------------------------
    // What a slot accepts. One side of every comparison below; the pipeline
    // supplies the other.
    // ---------------------------------------------------------------------

    /// <summary>
    /// The name pairs a scalar slot accepts BY VALUE. Everything else reaches
    /// the host compiler — the missing question, which the plan tracks as #835.
    /// <para>
    /// <c>DateTime -&gt; Instant</c> is accepted, and it carries a zone the
    /// author never wrote: the host defines an implicit <c>DateTime</c>-to-
    /// <c>DateTimeOffset</c> conversion that reads the machine's local zone.
    /// It is not the only such cell — <c>Instant -&gt; DateTime</c> in
    /// <see cref="MergeAlsoAccepts"/> reaches the same conversion from the
    /// other arm of the merge — and
    /// <see cref="TheZoneInventingCells_AreExactlyThese"/> holds both against
    /// that list rather than leaving either as a bare <c>clean</c>.
    /// </para>
    /// </summary>
    private static readonly HashSet<string> SlotAccepts = new(StringComparer.Ordinal)
    {
        "Boolean|Boolean", "Bytes|Bytes", "Date|Date", "DateTime|DateTime", "DateTime|Instant",
        "DayOfWeek|DayOfWeek", "Decimal|Decimal", "Duration|Duration", "Instant|Instant",
        "Int32|Decimal", "Int32|Int32", "Int32|Int64", "Int32|Integer",
        "Int64|Decimal", "Int64|Int64", "Int64|Integer",
        "Integer|Decimal", "Integer|Int64", "Integer|Integer",
        "String|String", "Time|Time", "Uuid|Uuid", "Zone|Zone",
    };

    /// <summary>
    /// The pairs the host converts only EXPLICITLY. They fail the same way as
    /// any other unaccepted pair, and are separated because the host names them
    /// with a different code — a cell that moves between the two says something
    /// new about the emitted shape.
    /// </summary>
    private static readonly HashSet<string> HostExplicitOnly = new(StringComparer.Ordinal)
    {
        "Decimal|Int32", "Decimal|Int64", "Decimal|Integer", "Int64|Int32", "Integer|Int32",
    };

    /// <summary>
    /// What a branch merge accepts ON TOP of a slot. A conditional expression
    /// is typed by the host's common-type rule rather than by a declared slot,
    /// so it accepts an explicit-conversion pair and both directions of the
    /// two date-and-time types.
    /// </summary>
    private static readonly HashSet<string> MergeAlsoAccepts = new(StringComparer.Ordinal)
    {
        "Decimal|Int32", "Decimal|Int64", "Decimal|Integer",
        "Instant|DateTime", "Int64|Int32", "Integer|Int32",
    };

    /// <summary>
    /// The two pairs whose acceptance runs through the host's implicit
    /// <c>DateTime</c>-to-<c>DateTimeOffset</c> conversion, which reads
    /// <c>TimeZoneInfo.Local</c>. Pinned as a guarantee breach against #835
    /// rather than as a bare <c>clean</c>.
    /// <para>
    /// The annotation covers the positions where the pair meets a declared slot
    /// or a branch merge. At <c>row-operator</c> the same pair answers through
    /// the generic equality site (#789) and at <c>where-clause</c> nothing here
    /// compiles it, so neither is annotated — those are different claims, not
    /// this one.
    /// </para>
    /// </summary>
    private static readonly HashSet<string> ZoneInventingPairs = new(StringComparer.Ordinal)
    {
        "DateTime|Instant", "Instant|DateTime",
    };

    /// <summary>
    /// What the LITERAL feed changes at a slot, and only there. A bare literal
    /// target-types against the slot (§3.1), so its text is read as the slot's
    /// scalar rather than as its own.
    /// <para>
    /// All six scalars a string literal spells refuse a text that names no
    /// value of them. <c>String -&gt; Date</c>, <c>-&gt; Time</c> and
    /// <c>-&gt; Uuid</c> were the exception until #854: those three lowered to
    /// <c>DateOnly.Parse("abc")</c>, <c>TimeOnly.Parse("abc")</c> and
    /// <c>new Guid("abc")</c>, each an unconditional throw out of a function
    /// declaring no rejection. They carry a different CODE from the three
    /// temporal texts beside them because the fault is different — a throw
    /// rather than a value nobody wrote.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, string> LiteralAtASlot = new(StringComparer.Ordinal)
    {
        ["Int64|Int32"] = "clean",
        ["Integer|Int32"] = "clean",
        ["String|Date"] = "rejected " + DiagnosticCodes.ScalarLiteralNamesNoValue,
        ["String|Time"] = "rejected " + DiagnosticCodes.ScalarLiteralNamesNoValue,
        ["String|Uuid"] = "rejected " + DiagnosticCodes.ScalarLiteralNamesNoValue,
        ["String|Instant"] = "rejected " + DiagnosticCodes.InstantLiteralWithoutOffset,
        ["String|DateTime"] = "rejected " + DiagnosticCodes.ZonedDateTimeLiteral,
        ["String|Duration"] = "rejected " + DiagnosticCodes.DurationLiteralNotADuration,
    };

    /// <summary>
    /// The row's <c>==</c> refuses only when the declared RESULT is
    /// <c>Bytes</c> and the expectation is some other type.
    /// <c>ManifestEmitter.EmitEqualityCheck</c> branches on the result's
    /// <c>successType</c>, not on the expectation, and the row fixture declares
    /// <c>right</c> as the result — so the table is keyed <c>{n}|Bytes</c>,
    /// with <c>Bytes</c> on the RIGHT. Every other pair passes, because the row
    /// lowers through one generic equality — the equality site the plan tracks
    /// as #789, post-launch and deliberately not fixed here. Two <c>Bytes</c>
    /// answer through the element-wise rule (§3.7.5) and stay clean.
    /// </summary>
    private static readonly HashSet<string> EqualityRefusesABytesResult = new(
        OperandTypeGrid.Names
            .Where(n => !string.Equals(n, "Bytes", StringComparison.Ordinal))
            .Select(n => $"{n}|Bytes"),
        StringComparer.Ordinal);

    /// <summary>
    /// The pairs the row's <c>==</c> accepts when the expectation is a BARE
    /// literal, which target-types to the declared result. Everything else with
    /// a bare-literal expectation is a host cast failure.
    /// </summary>
    private static readonly HashSet<string> EqualityAcceptsLiteral = new(StringComparer.Ordinal)
    {
        "Boolean|Boolean", "Decimal|Decimal", "Decimal|Int32", "Decimal|Int64", "Decimal|Integer",
        "Int32|Decimal", "Int32|Int32", "Int32|Int64", "Int32|Integer",
        "Int64|Decimal", "Int64|Int32", "Int64|Int64", "Int64|Integer",
        "Integer|Decimal", "Integer|Int32", "Integer|Int64", "Integer|Integer",
        "String|Date", "String|String", "String|Time", "String|Uuid",
    };

    /// <summary>The one place a target-typed literal is classified.</summary>
    private static Prediction TargetTyped(string pair) =>
        Clean("literal-target-typed", Because.LiteralTargetTyped);

    /// <summary>
    /// The names whose sample is a bare LITERAL token. Every other name is
    /// spelled by a construction, so its <c>literal</c> feed is a call and
    /// coincides with the <c>call</c> feed — which
    /// <see cref="AConstructionSpelledName_HasNoLiteralFeedOfItsOwn"/> measures
    /// rather than assumes.
    /// </summary>
    private static readonly HashSet<string> BareLiteralNames = new(StringComparer.Ordinal)
    {
        "Boolean", "Decimal", "Int32", "Int64", "Integer", "String",
    };

    // ---------------------------------------------------------------------
    // The grid
    // ---------------------------------------------------------------------

    /// <summary>
    /// The cells the classifier actually MEASURES. <c>where-clause</c> is not
    /// among them: a proof's filter lowers to no host code, so asserting those
    /// cells clean asserts that Roslyn did not complain about code Roslyn never
    /// compiled. They remain an axis value and remain COUNTED — the population
    /// is still watched by <see cref="TheGrid_HasExactlyThesePerFamilyCounts"/>
    /// and stated by <see cref="TheUnmeasuredSubCube_IsExactlyTheProofFilter"/>
    /// — and the one real measurement at that position is
    /// <see cref="TheProofFilter_IsReachedByAnalysis_EvenThoughNoPairIsRefusedThere"/>.
    /// </summary>
    public static TheoryData<string, string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var (position, feed, left, right) in EveryCell())
            if (!IsUnmeasured(position))
                data.Add(position, feed, left, right);
        return data;
    }

    /// <summary>Whether the position lowers to nothing this classifier compiles.</summary>
    private static bool IsUnmeasured(string position) =>
        string.Equals(position, "where-clause", StringComparison.Ordinal);

    private static IEnumerable<(string Position, string Feed, string Left, string Right)> EveryCell()
    {
        foreach (var position in OperandTypeGrid.Positions)
        foreach (var feed in OperandTypeGrid.FeedsFor(position))
        foreach (var left in OperandTypeGrid.Names)
        foreach (var right in OperandTypeGrid.Names)
            yield return (position, feed, left, right);
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void Cell_MatchesItsExpectedClassification(
        string position, string feed, string left, string right)
    {
        var prediction = Predict(position, feed, left, right);
        var outcome = InvariantClassifier.ClassifySources(
            OperandTypeGrid.Build(position, left, right, feed));

        var parts = prediction.Expectation.Split(' ');
        Assert.True(outcome.Status == parts[0],
            $"Cell '{position}|{feed}|{left}|{right}' is '{outcome.Render()}' but expected "
            + $"'{prediction.Expectation}' by rule '{prediction.Family}'.\nA cell that "
            + "legitimately changed moves in the RULE that predicts it, with the issue that "
            + "explains the move — never by widening the assertion.\n" + outcome.Detail);

        // The complete code SET, sorted. `InvariantClassifier` applies
        // `.Distinct()` before the codes reach here, so a second occurrence of a
        // code is not observable and this is not a multiset claim.
        var expectedCodes = parts.Skip(1).OrderBy(c => c, StringComparer.Ordinal).ToList();
        var actualCodes = outcome.DiagnosticCodes.OrderBy(c => c, StringComparer.Ordinal).ToList();
        Assert.True(expectedCodes.SequenceEqual(actualCodes, StringComparer.Ordinal),
            $"Cell '{position}|{feed}|{left}|{right}' produced [{string.Join(", ", actualCodes)}] "
            + $"but expected [{string.Join(", ", expectedCodes)}].\n{outcome.Detail}");

        // No cell draws a WARNING-severity Trulic code at 6a5315b. Left
        // unpinned, a cell that starts drawing one keeps its status and stays
        // green while saying something new.
        Assert.True(outcome.WarningCodes.Count == 0,
            $"Cell '{position}|{feed}|{left}|{right}' drew warning(s) "
            + $"[{string.Join(", ", outcome.WarningCodes)}]. No cell drew one when this grid was "
            + "written; pin the new code against the rule that explains it.");
    }

    /// <summary>
    /// What the cell must be. Four rules, in order: the proof filter is not
    /// compiled here; the row's <c>==</c> answers through one generic equality;
    /// a branch merge is typed by the host's common-type rule; and a declared
    /// slot accepts <see cref="SlotAccepts"/> and hands everything else to the
    /// host.
    /// <para>
    /// A table's FALLTHROUGH DIRECTION follows WHO OWNS THE QUESTION, and both
    /// directions are present here. Where Trulic itself refuses, <c>clean</c>
    /// is the fallthrough and the table names the refusals:
    /// <see cref="EqualityRefusesABytesResult"/>, <see cref="LiteralAtASlot"/>
    /// and the <c>where-clause</c> branch. Where the HOST refuses and Trulic
    /// asks nothing, the table names what the host ACCEPTS and the fallthrough
    /// is broken: <see cref="SlotAccepts"/>, <see cref="MergeAlsoAccepts"/> and
    /// <see cref="EqualityAcceptsLiteral"/>.
    /// </para>
    /// <para>
    /// The second form is not the first written backwards. A scalar slot asks
    /// no compatibility question at all here, so a <c>clean</c> default at
    /// those positions would predict SUCCESS for pairs that genuinely break,
    /// and inverting the three tables would mean enumerating the cells they
    /// cover — the enumeration the derived form exists to avoid. An acceptance
    /// table cannot report that its population moved, so the compensating
    /// control is <see cref="TheGrid_HasExactlyThesePerFamilyCounts"/>, which
    /// can.
    /// </para>
    /// <para>
    /// #835 flips them. When Trulic starts refusing at those positions the
    /// question changes owner and these three tables take the first form —
    /// refusals over a clean fallthrough — with no new convention.
    /// </para>
    /// </summary>
    private static Prediction Predict(string position, string feed, string left, string right)
    {
        var pair = $"{left}|{right}";
        var literal = feed == "literal" && BareLiteralNames.Contains(left);

        if (position == "where-clause")
            return Clean("not-classified-here", Because.NotClassifiedHere);

        if (position == "row-operator")
        {
            if (EqualityRefusesABytesResult.Contains(pair))
            {
                // A String expectation adds a generic-inference failure of its
                // own, which is a second thing the cell says.
                return left == "String"
                    ? Breaks("invariant-violation CS0411 CS1503",
                        "equality-bytes-result-string-expectation", GenericEqualitySite)
                    : Breaks("invariant-violation CS1503",
                        "equality-bytes-result", GenericEqualitySite);
            }
            if (!literal)
                return Clean("accepted", Because.HostAccepted);
            if (LiteralAtASlot.TryGetValue(pair, out var refusal) && refusal != "clean")
                return Breaks(refusal, LiteralTextFamily(refusal), LiteralTextRule);
            return EqualityAcceptsLiteral.Contains(pair)
                ? TargetTyped(pair)
                : Breaks("invariant-violation CS0030", "equality-literal-cast", GenericEqualitySite);
        }

        if (position == "branch-merge")
        {
            if (SlotAccepts.Contains(pair) || MergeAlsoAccepts.Contains(pair))
                return AcceptedAt(pair);
            return Breaks("invariant-violation CS0173", "merge-common-type", MissingSlotRule);
        }

        // The LANGUAGE answers a declared slot now (#835), so `clean` is the
        // fallthrough here and the refusal is what the table names — the first
        // of the two forms AGENTS.md describes, which is what this position's
        // rules turned into when the question changed owner.
        if (ScalarSlotFit.Accepts(left, right))
            return AcceptedAt(pair);

        // A CONSTANT still target-types, and only where the emitter can spell
        // it there: a number into a numeric slot, a string literal into one of
        // the scalars it spells. Its own type is not the slot question, so the
        // literal rules answer instead.
        if (literal && ConstantTargetTypes(left, right))
        {
            if (LiteralAtASlot.TryGetValue(pair, out var targetTyped))
            {
                return targetTyped == "clean"
                    ? TargetTyped(pair)
                    : Breaks(targetTyped, LiteralTextFamily(targetTyped), LiteralTextRule);
            }
            return TargetTyped(pair);
        }

        if (feed == "literal" && SpellingsTheBinderDoesNotType.Contains(left))
        {
            return Breaks(HostSlotCode(position), "slot-value-untypeable", UntypedSpelling);
        }

        return Breaks(
            "rejected " + DiagnosticCodes.ScalarSlotTypeMismatch, "slot-type-mismatch",
            SlotRuleRefusal);
    }

    /// <summary>What the host says at a slot position when no Trulic rule
    /// answers: an assignment and an argument fail with different codes, and a
    /// cell that moves between them says something new about the emitted
    /// shape.</summary>
    private static string HostSlotCode(string position) => position switch
    {
        "callee-return" or "body-let" or "transition-update" => "invariant-violation CS0029",
        "callee-argument" or "verify-row-slot" or "construction-field" or "example-value" =>
            "invariant-violation CS1503",
        _ => throw new ArgumentOutOfRangeException(nameof(position), position, "No slot code"),
    };

    /// <summary>
    /// Whether the <c>literal</c> feed's sample reads as the SLOT's scalar
    /// rather than as its own type. Written down here rather than read back
    /// from <c>NumericNarrowingAnalyzer</c>, so this file supplies one side of
    /// every literal cell and the pipeline the other.
    /// <para>
    /// The pairing is the emitter's: a numeric constant spells a numeric slot,
    /// and a string literal spells <c>String</c> or one of the six scalars
    /// <see cref="CommonEmitter.StringLiteralScalarNames"/> lists. A number at a
    /// <c>Date</c> slot spells nothing, so it is the slot rule's after all.
    /// </para>
    /// </summary>
    private static bool ConstantTargetTypes(string left, string right) => left switch
    {
        "String" => right == "String"
            || CommonEmitter.StringLiteralScalarNames.Contains(right, StringComparer.Ordinal),
        "Boolean" => right == "Boolean",
        // A whole-number constant spells any numeric slot; a fractional one
        // spells only a `Decimal`. `1.50` at an `Int32` slot is CS0266 today,
        // so it never target-typed.
        "Int32" or "Int64" or "Integer" => right is "Decimal" or "Int32" or "Int64" or "Integer",
        "Decimal" => right == "Decimal",
        _ => false,
    };

    /// <summary>
    /// The names whose <c>literal</c> feed is a spelling
    /// <c>ExpressionTypes.ResolveDeclaredType</c> does not resolve — a static
    /// member access (<c>Zone.Utc</c>) and an intrinsic constructor
    /// (<c>Bytes.FromHex(…)</c>). The slot rule needs a positive determination
    /// on the VALUE, so it declines there and the host answers.
    /// <para>
    /// Recorded as its own family rather than folded into the host-refusal
    /// ones. "The rule declined" and "the rule does not exist" are different
    /// claims, and only a separate count notices the day the binder learns
    /// these two spellings — at which point these cells become TRULIC2115 like
    /// every other unaccepted pair.
    /// </para>
    /// </summary>
    private static readonly HashSet<string> SpellingsTheBinderDoesNotType =
        new(StringComparer.Ordinal) { "Bytes", "Zone" };

    private static readonly Reason UntypedSpelling = new Defect(
        835,
        "the binder resolves no type for this value's spelling, so the slot rule declines and the host answers");

    /// <summary>
    /// An accepted pair at a declared slot or a branch merge, separating the
    /// two whose acceptance invents a zone.
    /// </summary>
    private static Prediction AcceptedAt(string pair) =>
        ZoneInventingPairs.Contains(pair)
            ? Clean("accepted-inventing-a-zone", Because.HostInventedAZone, InventedZone)
            : Clean("accepted", Because.HostAccepted);

    private static string LiteralTextFamily(string refusal) =>
        "literal-text-" + refusal.Split(' ')[1];

    // ---------------------------------------------------------------------
    // The derived baseline's two conditions: a named issue per non-clean cell,
    // and an exact size per family
    // ---------------------------------------------------------------------

    /// <summary>
    /// The linkage a listed baseline gives by hand: every cell that is not a
    /// plainly-accepted <c>clean</c> resolves to a named issue or reference. A
    /// rule added without one fails here, which is what makes a rule-derived
    /// oracle acceptable in place of a baseline line per non-clean cell
    /// (AGENTS.md).
    /// </summary>
    [Fact]
    public void EveryNonCleanCell_ResolvesToANamedIssue()
    {
        var unexplained = new List<string>();
        var defectsWithoutAnIssue = new List<string>();

        foreach (var (position, feed, left, right) in EveryCell())
        {
            var p = Predict(position, feed, left, right);
            var needsReason = p.Expectation != "clean"
                || p.Because is Because.HostInventedAZone;
            if (!needsReason) continue;

            var id = p.Reason?.Id;
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(p.Reason?.What))
            {
                unexplained.Add($"{position}|{feed}|{left}|{right} ({p.Family})");
                continue;
            }
            // A cell that reaches the host is a DEFECT and must name an issue;
            // a Trulic refusal may name the reference section that mandates it.
            if (p.Expectation.StartsWith("invariant-violation", StringComparison.Ordinal)
                && p.Reason is not Defect)
            {
                defectsWithoutAnIssue.Add($"{position}|{feed}|{left}|{right} ({p.Family} -> {id})");
            }
        }

        Assert.True(unexplained.Count == 0,
            $"{unexplained.Count} cell(s) are not a plainly-accepted clean and name no reason:\n  "
            + string.Join("\n  ", unexplained.Take(20)));
        Assert.True(defectsWithoutAnIssue.Count == 0,
            $"{defectsWithoutAnIssue.Count} host-reaching cell(s) name a reference rather than an "
            + "issue:\n  " + string.Join("\n  ", defectsWithoutAnIssue.Take(20)));
    }

    /// <summary>
    /// The linkage the <c>#</c>-prefix check only looked like. Every
    /// <see cref="Spec"/> a rule carries must name a section
    /// <c>docs/language-reference.md</c> actually declares, read from its own
    /// headings by <see cref="CitationIntegrityTests.ReferenceSections"/> — the
    /// reader that resolves the same citation when it appears in prose.
    /// <para>
    /// The <see cref="Defect"/> side is NOT resolved, and saying so is the
    /// point: an issue's existence lives in the tracker, which no test here
    /// reads. What the union buys instead is that the number is an
    /// <c>int</c> — a defect cannot be written in the wrong convention, and a
    /// section cannot be written as a defect.
    /// </para>
    /// </summary>
    [Fact]
    public void EverySpecCitation_ResolvesToASectionOfTheReference()
    {
        var declared = CitationIntegrityTests.ReferenceSections();
        Assert.True(declared.Count >= 100,
            $"The reference declares only {declared.Count} numbered sections. The heading reader "
            + "stopped matching, so this gate proves nothing.");

        var claims = EveryCell()
            .Select(c => (Outcome: Predict(c.Position, c.Feed, c.Left, c.Right).Expectation,
                          Prediction: Predict(c.Position, c.Feed, c.Left, c.Right).Reason))
            .Concat(from left in CivilScalars()
                    from right in OperandTypeGrid.Names
                    from op in OperatorAxis
                    let cell = ExpectedOperatorOutcome(left, op, right)
                    select (Outcome: cell.Render, Prediction: cell.Reason))
            .Where(x => x.Prediction is Spec)
            .Select(x => (x.Outcome, Section: (Spec)x.Prediction!))
            .Distinct()
            .ToList();

        Assert.True(claims.Count > 0,
            "No rule carries a reference section any more, so this gate is watching nothing.");

        var unresolved = claims
            .Where(c => !declared.Contains(c.Section.Section))
            .Select(c => $"{c.Section.Id} — {c.Section.What}")
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal).ToList();

        Assert.True(unresolved.Count == 0,
            $"{unresolved.Count} rule(s) cite a section the reference does not declare:\n  "
            + string.Join("\n  ", unresolved));

        // A section that exists is not yet a section that SAYS this. Every
        // Trulic code a Spec-backed rule predicts must appear in the prose of
        // the section it points at — the half that makes the pointer carry the
        // rule rather than merely resolve.
        var silent = new List<string>();
        foreach (var (outcome, section) in claims)
        {
            var codes = TrulicCode.Matches(outcome).Select(m => m.Value).ToList();
            if (codes.Count == 0) continue;

            // At least one, not every one: a cell may draw a second code from a
            // rule stated elsewhere, and the citation names the rule its reason
            // describes.
            var prose = CitationIntegrityTests.ReferenceSectionProse(section.Section);
            if (!codes.Any(c => prose.Contains(c, StringComparison.Ordinal)))
            {
                silent.Add($"{section.Id} mentions none of [{string.Join(", ", codes)}] — \"{section.What}\"");
            }
        }

        silent = silent.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.True(silent.Count == 0,
            $"{silent.Count} rule(s) cite a section whose prose does not name the code they "
            + "predict. The pointer resolves and still points at the wrong rule:\n  "
            + string.Join("\n  ", silent));
    }

    private static readonly Regex TrulicCode = new("TRULIC[0-9]{4}", RegexOptions.Compiled);

    /// <summary>
    /// A completeness lint over the rule table: no rule may answer
    /// <c>clean</c> without saying which of its meanings it means. Both sides
    /// come from <see cref="Predict"/>, so this observes nothing about the
    /// pipeline — it is here so a rule ADDED without a
    /// <see cref="Because"/> fails instead of pooling into the word.
    /// </summary>
    [Fact]
    public void EveryCleanCell_SaysWhyItIsClean()
    {
        var silent = EveryCell()
            .Select(c => (Cell: c, P: Predict(c.Position, c.Feed, c.Left, c.Right)))
            .Where(x => x.P.Expectation == "clean" && x.P.Because is null)
            .Select(x => $"{x.Cell.Position}|{x.Cell.Feed}|{x.Cell.Left}|{x.Cell.Right}")
            .ToList();

        Assert.True(silent.Count == 0,
            $"{silent.Count} clean cell(s) do not say why:\n  " + string.Join("\n  ", silent.Take(20)));
    }

    /// <summary>
    /// What the theory does not assert, named and sized rather than dropped
    /// silently (AGENTS.md). Every one of these cells would assert that Roslyn
    /// did not complain about code it never compiled; the coverage record is
    /// kept, the vacuous assertion is not.
    /// </summary>
    [Fact]
    public void TheUnmeasuredSubCube_IsExactlyTheProofFilter()
    {
        var unmeasured = EveryCell().Where(c => IsUnmeasured(c.Position)).ToList();

        Assert.Equal(
            new[] { "where-clause" },
            unmeasured.Select(c => c.Position).Distinct(StringComparer.Ordinal).ToArray());

        var asserted = Cells().Count;
        var all = EveryCell().Count();
        Assert.True(asserted + unmeasured.Count == all,
            "The measured and unmeasured cells no longer partition the grid.");

        // Every one of them predicts the same thing, which is what makes the
        // sub-cube a single stated claim rather than a family of them.
        Assert.All(unmeasured, c => Assert.Equal(
            Because.NotClassifiedHere, Predict(c.Position, c.Feed, c.Left, c.Right).Because));
    }

    /// <summary>
    /// The exact size of every family. AGENTS.md asks a derived grid to assert
    /// the full mapping and exact counts; the three tables whose fallthrough is
    /// BROKEN (<see cref="Predict"/>) name what the host ACCEPTS and so cannot
    /// report that their population moved — these counts are the compensating
    /// control that can. A
    /// value added to any axis produces cells the existing rules already
    /// predict, so every one of them PASSES
    /// <see cref="Cell_MatchesItsExpectedClassification"/> — the population
    /// moved and nothing else can see it.
    /// <para>
    /// Two rules answer <c>CS1503</c>, so the tally is by RULE rather than by
    /// rendered code. The PR body carries the same table.
    /// </para>
    /// </summary>
    [Fact]
    public void TheGrid_HasExactlyThesePerFamilyCounts()
    {
        var expected = new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            ["accepted"] = 1714,
            ["accepted-inventing-a-zone"] = 12,
            ["literal-target-typed"] = 32,
            ["not-classified-here"] = 1125,
            ["slot-type-mismatch"] = 7056,
            ["slot-value-untypeable"] = 196,
            ["merge-common-type"] = 1176,
            ["equality-bytes-result"] = 52,
            ["equality-bytes-result-string-expectation"] = 4,
            ["equality-literal-cast"] = 60,
            ["literal-text-" + DiagnosticCodes.InstantLiteralWithoutOffset] = 8,
            ["literal-text-" + DiagnosticCodes.ZonedDateTimeLiteral] = 8,
            ["literal-text-" + DiagnosticCodes.DurationLiteralNotADuration] = 8,
            ["literal-text-" + DiagnosticCodes.ScalarLiteralNamesNoValue] = 24,
        };

        var actual = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (position, feed, left, right) in EveryCell())
        {
            var family = Predict(position, feed, left, right).Family;
            actual[family] = actual.TryGetValue(family, out var n) ? n + 1 : 1;
        }

        var drift = expected.Keys.Union(actual.Keys, StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .Select(k => (Family: k,
                Want: expected.TryGetValue(k, out var w) ? w : 0,
                Got: actual.TryGetValue(k, out var g) ? g : 0))
            .Where(x => x.Want != x.Got)
            .ToList();

        Assert.True(drift.Count == 0,
            "The per-family counts moved:\n  "
            + string.Join("\n  ", drift.Select(x =>
                $"{x.Family} {(x.Got > x.Want ? "GREW above" : "SHRANK below")} {x.Want}"
                + $" — members include {string.Join("; ", SampleOf(x.Family))}"))
            + "\nA family that grew absorbed a cell that used to be somewhere else. Move the "
            + "rule and the count together, with the issue that explains the move.\n"
            + SamplesAreNotMovers + "\n" + NewTotalsWithheld);

        var total = actual.Values.Sum();
        Assert.True(total == ExpectedTotalCells,
            $"The grid's total cell count {(total > ExpectedTotalCells ? "GREW above" : "SHRANK below")} "
            + $"{ExpectedTotalCells}. An axis gained or lost a value; cross it deliberately and "
            + $"move this figure with the reason.\n" + NewTotalsWithheld);
    }

    private const int ExpectedTotalCells = 11475;

    private const int MovedCellsShown = 6;

    /// <summary>
    /// Why the cells a drift names are not the cells that moved. The baseline
    /// is a COUNT, so which cell changed family is not computable from one run
    /// — the previous run's per-cell answer is exactly what the rule form
    /// exists to avoid storing. Saying so is the difference between a sample
    /// that orients a reader and a sample that sends one chasing cells nothing
    /// happened to.
    /// </summary>
    private const string SamplesAreNotMovers =
        "The cells above are SAMPLE MEMBERS of each drifted family, spread across the "
        + "positions and feeds it covers — not the cells that moved. The baseline is a count, "
        + "so which cell changed family cannot be computed from one run. Do not chase them.";

    /// <summary>
    /// A spread of one family's members: one cell per position and feed it
    /// covers, rather than the first few in enumeration order — those are
    /// always the same oldest cells and say nothing about where a family
    /// reaches.
    /// </summary>
    private static IEnumerable<string> SampleOf(string family) =>
        EveryCell()
            .Where(c => string.Equals(
                Predict(c.Position, c.Feed, c.Left, c.Right).Family, family, StringComparison.Ordinal))
            .GroupBy(c => $"{c.Position}|{c.Feed}", StringComparer.Ordinal)
            .Select(g => g.First())
            .Take(MovedCellsShown)
            .Select(c => $"{c.Position}|{c.Feed}|{c.Left}|{c.Right}");

    /// <summary>
    /// The same spread over the operator table, whose axes are the left name,
    /// the operator and the right name.
    /// </summary>
    private static IEnumerable<string> SampleOf(
        IEnumerable<(string Cell, string Family)> cells, string family) =>
        cells
            .Where(c => string.Equals(c.Family, family, StringComparison.Ordinal))
            .GroupBy(c => c.Cell.Split(' ')[1], StringComparer.Ordinal)
            .Select(g => g.First().Cell)
            .Take(MovedCellsShown);

    /// <summary>
    /// Why a count failure names no new number. A figure a failure message
    /// hands you is a figure you can paste, and a count that can be repaired by
    /// pasting is a count nobody reviews.
    /// </summary>
    private const string NewTotalsWithheld =
        "The new figures are deliberately withheld: recount from the rule you changed.";

    // ---------------------------------------------------------------------
    // The properties the grid states about itself, measured against the
    // pipeline. Stating them over `Predict` alone would compare a derivation
    // with itself and could not fail (AGENTS.md: "derive one side, not both").
    // ---------------------------------------------------------------------

    /// <summary>
    /// The ROUTE property (#836). A value's route to a position must not change
    /// what the position says about it: every route listed below must CLASSIFY
    /// identically.
    /// <para>
    /// Measured, not derived. <see cref="Cell_MatchesItsExpectedClassification"/>
    /// already ties every cell to <see cref="Predict"/>, and <c>Predict</c> is
    /// route-blind outside the stated literal rule — so a comparison between
    /// two <c>Predict</c> calls cannot fail. What this adds is the case that
    /// matters: a route difference "fixed" by teaching <c>Predict</c> a
    /// route-specific branch turns the main theory green and leaves this red.
    /// </para>
    /// <para>
    /// The sub-cube is <c>callee-return</c> — the position #835 names — over
    /// all 225 pairs and the routes listed below. The other statement
    /// positions are dropped rather than crossed: at 225 pairs each they would
    /// multiply this class's cost for a claim the main theory already
    /// pins cell by cell (AGENTS.md: name the sub-cube, never truncate
    /// silently). The <c>literal</c> route is deliberately outside the claim —
    /// a bare literal target-types, which is a stated rule and not a route
    /// disagreement.
    /// </para>
    /// </summary>
    [Fact]
    public void EveryValueRoute_ClassifiesAPairTheSameWay()
    {
        const string Position = "callee-return";
        string[] routes = ["parameter", "let", "call", "qualified-call", "member"];
        Assert.All(routes, r => Assert.Contains(r, OperandTypeGrid.FeedsFor(Position)));

        var divergent = new List<string>();
        foreach (var left in OperandTypeGrid.Names)
        foreach (var right in OperandTypeGrid.Names)
        {
            var byRoute = routes
                .Select(f => InvariantClassifier.ClassifySources(
                    OperandTypeGrid.Build(Position, left, right, f)).Render())
                .ToList();
            if (byRoute.Distinct(StringComparer.Ordinal).Count() > 1)
            {
                divergent.Add($"{left} -> {right}: "
                    + string.Join(" / ", routes.Zip(byRoute, (f, o) => $"{f}={o}")));
            }
        }

        Assert.True(divergent.Count == 0,
            $"At '{Position}' the routes to the slot disagree:\n  " + string.Join("\n  ", divergent)
            + "\nA position that answers by route is the defect this axis exists to catch.");
    }

    /// <summary>
    /// The POSITION property. The positions that declare a slot — listed
    /// below — must give one pair one status. They differ only in the host code
    /// their emitted shape draws, so the STATUS is compared and the code is not.
    /// <para>
    /// Measured, for the reason given on
    /// <see cref="EveryValueRoute_ClassifiesAPairTheSameWay"/>. The sub-cube is
    /// the <c>call</c> feed, the one route they all admit: ranging over
    /// <c>OperandTypeGrid.Feeds</c> instead would name feed/position pairs
    /// <c>FeedsFor</c> never generates, and a combination the grid does not
    /// build cannot measure anything.
    /// </para>
    /// <para>
    /// The positions left out each diverge for a reason this file names:
    /// a branch merge is typed by the host rather than by a slot, the row's
    /// <c>==</c> answers through one generic equality (#789), and a proof's
    /// <c>where</c> filter is not compiled here.
    /// </para>
    /// </summary>
    [Fact]
    public void EverySlotPosition_ClassifiesAPairTheSameWay()
    {
        string[] slots =
        [
            "callee-return", "body-let", "callee-argument", "verify-row-slot",
            "construction-field", "example-value", "transition-update",
        ];
        const string Feed = "call";
        Assert.All(slots, p => Assert.Contains(Feed, OperandTypeGrid.FeedsFor(p)));

        var divergent = new List<string>();
        foreach (var left in OperandTypeGrid.Names)
        foreach (var right in OperandTypeGrid.Names)
        {
            var byPosition = slots
                .Select(p => InvariantClassifier.ClassifySources(
                    OperandTypeGrid.Build(p, left, right, Feed)).Status)
                .ToList();
            if (byPosition.Distinct(StringComparer.Ordinal).Count() > 1)
            {
                divergent.Add($"{left} -> {right}: "
                    + string.Join(" / ", slots.Zip(byPosition, (p, s) => $"{p}={s}")));
            }
        }

        Assert.True(divergent.Count == 0,
            $"With the '{Feed}' feed the slot positions disagree:\n  "
            + string.Join("\n  ", divergent)
            + "\nOne question asked at four sites must have one answer; a site that answers "
            + "differently is the #831 shape.");
    }

    /// <summary>
    /// The guarantee breach itself, OBSERVED. The accepted
    /// <c>DateTime</c>/<c>Instant</c> cells run through the host's implicit
    /// conversion from a zoneless civil time to a zoned one, and this executes
    /// it: the offset the value ends up carrying is the one
    /// <c>TimeZoneInfo.Local</c> supplies, which the author never wrote.
    /// <para>
    /// Compared against the machine's own zone rather than a fixed offset, so
    /// the claim is "the conversion reads the machine" and not "the machine is
    /// in some particular place".
    /// </para>
    /// </summary>
    [Fact]
    public void TheAcceptedConversion_TakesItsOffsetFromTheMachine()
    {
        var naive = new DateTime(2026, 1, 20, 12, 0, 0, DateTimeKind.Unspecified);

        DateTimeOffset widened = naive;

        Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(naive), widened.Offset);
        Assert.Equal(naive, widened.DateTime);
    }

    /// <summary>
    /// Which name pairs reach that conversion, derived from the HOST MAPPING
    /// rather than from the rule table: any two names landing on the zoneless
    /// and the zoned host type, in either direction. A third name given either
    /// ABI row grows this set and fails here — the promise
    /// <see cref="ZoneInventingPairs"/> makes, kept by a derivation whose other
    /// side is the emitter's.
    /// </summary>
    [Fact]
    public void TheZoneInventingPairs_AreTheOnesTheHostMappingProduces()
    {
        var zoneless = CommonEmitter.MapType("DateTime");
        var zoned = CommonEmitter.MapType("Instant");
        Assert.NotEqual(zoneless, zoned);

        var derived = (from left in OperandTypeGrid.Names
                       from right in OperandTypeGrid.Names
                       let lh = CommonEmitter.MapType(left)
                       let rh = CommonEmitter.MapType(right)
                       where (lh == zoneless && rh == zoned) || (lh == zoned && rh == zoneless)
                       select $"{left}|{right}")
            .OrderBy(p => p, StringComparer.Ordinal).ToList();

        Assert.Equal(
            ZoneInventingPairs.OrderBy(p => p, StringComparer.Ordinal).ToList(),
            derived);
    }

    /// <summary>
    /// A completeness lint over the rule table: the cells the table ANNOTATES
    /// as zone-inventing are the pairs it names, at the positions where the
    /// pair meets a slot or a merge. Both sides come from
    /// <see cref="Predict"/>, so this cannot see the pipeline change — what
    /// observes the conversion is
    /// <see cref="TheAcceptedConversion_TakesItsOffsetFromTheMachine"/>, and
    /// what notices a new pair reaching it is
    /// <see cref="TheZoneInventingPairs_AreTheOnesTheHostMappingProduces"/>.
    /// This one stops the annotation from silently covering fewer cells than it
    /// claims.
    /// </summary>
    [Fact]
    public void TheZoneInventingCells_AreExactlyThese()
    {
        var annotated = EveryCell()
            .Select(c => (c, P: Predict(c.Position, c.Feed, c.Left, c.Right)))
            .Where(x => x.P.Because == Because.HostInventedAZone)
            .ToList();

        Assert.All(annotated, x =>
        {
            Assert.Equal("clean", x.P.Expectation);
            Assert.Equal("#835", x.P.Reason!.Id);
            Assert.Contains($"{x.c.Left}|{x.c.Right}", ZoneInventingPairs);
        });

        // ONE position is left. #835's slot rule refuses `DateTime|Instant` at
        // every declared slot now, so the only cells that still invent a zone
        // are the merge's — where the host's common-type rule, not a
        // declaration, decides. That is the half of #835 this PR does not
        // close, and its population is exactly this.
        Assert.Equal(
            new[] { "branch-merge" }.ToList(),
            annotated.Select(x => x.c.Position).Distinct(StringComparer.Ordinal)
                .OrderBy(p => p, StringComparer.Ordinal).ToList());

        // Both directions reach it, and only through the merge.
        Assert.Equal(
            new[] { "DateTime|Instant", "Instant|DateTime" }.ToList(),
            annotated.Select(x => $"{x.c.Left}|{x.c.Right}").Distinct(StringComparer.Ordinal)
                .OrderBy(p => p, StringComparer.Ordinal).ToList());
    }

    /// <summary>
    /// A name spelled by a construction has no literal feed of its own, so its
    /// <c>literal</c> and <c>call</c> cells must coincide. Stated because
    /// <see cref="BareLiteralNames"/> is the written-down side of the literal
    /// rule, and a wrong entry there would otherwise silently widen or narrow
    /// every literal cell.
    /// <para>
    /// The sub-cube is <c>callee-return</c>: <c>OperandTypeGrid.FeedOf</c> does
    /// not read the position, so the two feeds differ by the same substitution
    /// everywhere, and crossing every position would multiply the cost of a
    /// claim about the SPELLING by the position axis. Named here rather than
    /// dropped silently (AGENTS.md).
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(ConstructionSpelledCells))]
    public void AConstructionSpelledName_HasNoLiteralFeedOfItsOwn(
        string position, string left, string right)
    {
        var asLiteral = InvariantClassifier.ClassifySources(
            OperandTypeGrid.Build(position, left, right, "literal")).Render();
        var asCall = InvariantClassifier.ClassifySources(
            OperandTypeGrid.Build(position, left, right, "call")).Render();

        Assert.True(string.Equals(asLiteral, asCall, StringComparison.Ordinal),
            $"'{left}' is not listed as bare-literal-spelled, yet its literal feed at "
            + $"'{position}' classifies {asLiteral} against the call feed's {asCall} for "
            + $"{left} -> {right}.");
    }

    public static TheoryData<string, string, string> ConstructionSpelledCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var left in OperandTypeGrid.Names
            .Where(n => !BareLiteralNames.Contains(n))
            .Where(n => !SpellingsTheBinderDoesNotType.Contains(n)))
        foreach (var right in OperandTypeGrid.Names)
            data.Add("callee-return", left, right);
        return data;
    }

    /// <summary>
    /// The two names the theory above excludes, and the measurement that makes
    /// the exclusion checkable rather than a convenience.
    /// <para>
    /// <c>Zone.Utc</c> is a static member access and <c>Bytes.FromHex(…)</c> an
    /// intrinsic constructor, and <c>ExpressionTypes.ResolveDeclaredType</c>
    /// resolves neither. So the slot rule declines on the literal feed and
    /// refuses on the call feed, where the callee's declared return type
    /// answers. Their cells still coincide in every other respect — the
    /// difference is the RULE reaching one and not the other, which is what
    /// <c>slot-value-untypeable</c> counts.
    /// </para>
    /// <para>
    /// Asserted as a DIFFERENCE, so the day the binder learns those two
    /// spellings this fails and asks for the exclusion to be removed rather
    /// than leaving a stale carve-out behind.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("Bytes")]
    [InlineData("Zone")]
    public void ASpellingTheBinderDoesNotType_ClassifiesUnlikeItsCallFeed(string left)
    {
        // A slot the name does not fit, so the rule has something to say.
        const string right = "Boolean";

        var asLiteral = InvariantClassifier.ClassifySources(
            OperandTypeGrid.Build("callee-return", left, right, "literal")).Render();
        var asCall = InvariantClassifier.ClassifySources(
            OperandTypeGrid.Build("callee-return", left, right, "call")).Render();

        Assert.Equal("invariant-violation [CS0029]", asLiteral);
        Assert.Equal($"rejected [{DiagnosticCodes.ScalarSlotTypeMismatch}]", asCall);
    }

    // ---------------------------------------------------------------------
    // The axis turnstiles: each axis is closed against its owner
    // ---------------------------------------------------------------------

    /// <summary>
    /// The feed each expression kind is crossed by, as AXIS VALUES rather than
    /// prose. Validated against <c>OperandTypeGrid.Feeds</c>, so deleting a feed
    /// from the axis fails this gate instead of silently removing every cell
    /// that feed carries.
    /// </summary>
    private static readonly Dictionary<string, string[]> FeedsCovering =
        new(StringComparer.Ordinal)
        {
            ["LiteralExpr"] = ["literal"],
            ["IdentifierExpr"] = ["parameter", "let"],
            ["CallExpr"] = ["call", "qualified-call", "literal"],
            ["MemberAccessExpr"] = ["member"],

            // `DayOfWeek.Sunday` and `Zone.Utc` ARE qualified identifiers, so
            // the literal feed reaches this kind as a variant value; the
            // qualified call reaches the resolver's other reading of it.
            ["QualifiedIdentifierExpr"] = ["literal", "qualified-call"],
        };

    /// <summary>
    /// A kind this grid does not cross, and the claim that makes the decline
    /// checkable rather than reassuring.
    /// <para>
    /// <paramref name="CoveredBy"/> names the test type that crosses the kind
    /// instead, and <see cref="EveryDecline_NamesAGridThatExists"/> resolves it
    /// against the assembly — a decline pointing at a grid that has been
    /// renamed or deleted fails instead of reading as covered. It is null where
    /// nothing else covers the kind, which forces
    /// <paramref name="Because"/> to say why the kind is out of scope rather
    /// than passing the question to a neighbour.
    /// </para>
    /// </summary>
    private sealed record Decline(string Because, string? CoveredBy);

    private static readonly Dictionary<string, Decline> FeedDeclines = new(StringComparer.Ordinal)
    {
        ["BinaryExpr"] = new("a COMPUTED value, not a routed one; this grid's operator cells "
            + "cross the same pairs at AnOperatorOverACivilScalar_LandsWhereThisTableSays",
            nameof(TemporalArithmeticGridTests)),
        ["UnaryExpr"] = new("a computed value; negation is crossed at "
            + "NegatingACivilScalar_LandsWhereThisTableSays",
            nameof(TemporalArithmeticGridTests)),

        // Not "an aggregate hop": a construction's own type is the name the
        // author wrote, which is not a scalar pair question. Its scalar
        // LANDING SITES are crossed, as positions rather than as a feed.
        ["ConstructExpr"] = new("an aggregate VALUE — its own type is the written name, and its "
            + "scalar landing sites are crossed by the `construction-field` and `example-value` "
            + "positions rather than as a route", CoveredBy: null),
    };

    /// <summary>
    /// The FEED axis is closed against <see cref="ExpressionTypes"/>, the one
    /// owner of "what type is this expression". The node kinds it dispatches on
    /// are read out of the IL REACHABLE FROM <c>ResolveDeclaredType</c> —
    /// matching the sibling gate <c>BindingWalkConvergenceTests</c>, and for
    /// the same reason: reading the entry's own IL alone trips the stale assert
    /// the moment a neutral refactor extracts a <c>case</c> into a helper.
    /// </summary>
    [Fact]
    public void EveryExpressionKindTheTypeOwnerResolves_IsCoveredByAFeed()
    {
        var resolver = typeof(ExpressionTypes).GetMethod(
            nameof(ExpressionTypes.ResolveDeclaredType),
            BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("ExpressionTypes.ResolveDeclaredType not found.");

        var dispatched = IlProbe.DispatchedAstTypeNamesFrom(resolver, typeof(ExpressionTypes));

        var uncovered = dispatched
            .Where(n => !FeedsCovering.ContainsKey(n) && !FeedDeclines.ContainsKey(n))
            .OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.True(uncovered.Count == 0,
            "ExpressionTypes.ResolveDeclaredType types expression kind(s) no feed covers and "
            + "no decline names: " + string.Join(", ", uncovered)
            + ".\nCross it as a feed, or decline it here naming the grid that already does.");

        // The other direction: a decline that no longer names a kind the owner
        // reads is a stale exception, and a stale exception hides the next one.
        var stale = FeedsCovering.Keys.Concat(FeedDeclines.Keys)
            .Where(k => !dispatched.Contains(k))
            .OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.True(stale.Count == 0,
            "Feed coverage names expression kind(s) the resolver no longer reads: "
            + string.Join(", ", stale));

        // The coverage claim is about THIS grid's axis, so the feeds it names
        // must be feeds the cells actually cross.
        var generated = EveryCell().Select(c => c.Feed).ToHashSet(StringComparer.Ordinal);
        var phantom = FeedsCovering
            .SelectMany(e => e.Value.Select(f => (Kind: e.Key, Feed: f)))
            .Where(x => !generated.Contains(x.Feed))
            .Select(x => $"{x.Kind} -> '{x.Feed}'")
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.True(phantom.Count == 0,
            "Feed coverage claims kind(s) are crossed by a feed no cell uses — the axis lost a "
            + "value and the turnstile kept saying it was covered:\n  "
            + string.Join("\n  ", phantom));
    }

    /// <summary>
    /// The position each site kind is crossed by, as AXIS VALUES rather than
    /// prose, validated against <c>OperandTypeGrid.Positions</c>.
    /// </summary>
    private static readonly Dictionary<string, string[]> PositionsCovering =
        new(StringComparer.Ordinal)
        {
            ["ReturnStatement"] = ["callee-return"],
            ["LetStatement"] = ["body-let"],
            ["CallExpr"] = ["callee-argument", "where-clause"],
            ["IfExpr"] = ["branch-merge"],
            ["ConstructExpr"] = ["construction-field"],
            // Both halves of the one dispatch: `WalkStructureMembers` walks an
            // `example` value and a transition arrow's `with` update, and a
            // position naming only the first cannot fail when the second stops
            // being walked.
            ["ShapeDecl"] = ["example-value", "transition-update"],
        };

    private static readonly Dictionary<string, Decline> PositionDeclines = new(StringComparer.Ordinal)
    {
        ["MatchExpr"] = new("a pattern slot, not a declared one",
            nameof(LiteralPatternTypingGridTests)),
        ["TableExpr"] = new("a pattern slot, not a declared one",
            nameof(LiteralPatternTypingGridTests)),

        // A projection's `init` is the one aggregate landing site left. Its
        // head names the projection's STATE type rather than a declared shape,
        // so the pair under test would not be the one the author wrote.
        ["ProjectionDecl"] = new("a projection's `init` block, whose head names the state type "
            + "rather than a declared aggregate — the one scalar landing site this axis does not "
            + "reach", CoveredBy: null),

        // The same field walk, reached from an entity rather than a shape. The
        // fixture declares a shape, so the entity spelling is the sub-cube this
        // axis drops — named rather than truncated silently (AGENTS.md).
        ["EntityDecl"] = new("an `example` value on an ENTITY — the same scalar landing site the "
            + "`example-value` position crosses on a shape; the entity spelling is not crossed",
            CoveredBy: null),

        ["FunctionDecl"] = new("a declaration, not a slot", CoveredBy: null),
        ["IdentifierExpr"] = new("a name, not a slot", CoveredBy: null),
        ["QualifiedIdentifierExpr"] = new("a name, not a slot", CoveredBy: null),
        ["TypeAliasDecl"] = new("a declaration, not a slot", CoveredBy: null),
        ["ExprStatement"] = new("statement scaffolding, not a slot", CoveredBy: null),
        ["IfStatement"] = new("statement scaffolding, not a slot", CoveredBy: null),
        ["Block"] = new("statement scaffolding, not a slot", CoveredBy: null),
        ["LiteralExpr"] = new("a value, not a slot", CoveredBy: null),
        ["BinaryExpr"] = new("a computed value; the operator cells cross these pairs",
            nameof(TemporalArithmeticGridTests)),
        ["UnaryExpr"] = new("a computed value; the operator cells cross these pairs",
            nameof(TemporalArithmeticGridTests)),
        ["RoundedDivisionExpr"] = new("a computed value; `/` is on this grid's operator axis",
            nameof(TemporalArithmeticGridTests)),
    };

    /// <summary>
    /// A decline is only as good as the grid it cites. Every named grid must
    /// resolve to a type this assembly compiles, so a decline cannot go on
    /// reading as covered after its target is renamed or deleted.
    /// </summary>
    [Fact]
    public void EveryDecline_NamesAGridThatExists()
    {
        var declared = typeof(OperandTypeGridTests).Assembly.GetTypes()
            .Select(t => t.Name).ToHashSet(StringComparer.Ordinal);

        var declines = FeedDeclines.Select(e => (Axis: "feed", Kind: e.Key, e.Value))
            .Concat(PositionDeclines.Select(e => (Axis: "position", Kind: e.Key, e.Value)))
            .ToList();

        var missing = declines
            .Where(d => d.Value.CoveredBy is { } name && !declared.Contains(name))
            .Select(d => $"{d.Axis} decline for {d.Kind} cites '{d.Value.CoveredBy}'")
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0,
            "A decline names a grid no type declares:\n  " + string.Join("\n  ", missing));

        var mute = declines
            .Where(d => string.IsNullOrWhiteSpace(d.Value.Because))
            .Select(d => $"{d.Axis} decline for {d.Kind}")
            .ToList();
        Assert.True(mute.Count == 0,
            "A decline states no reason:\n  " + string.Join("\n  ", mute));
    }

    /// <summary>
    /// The POSITION axis is closed against <c>NumericNarrowingAnalyzer</c> —
    /// the analyzer that asks "does this value fit this declared slot", which is
    /// the question these cells ask. The AST node kinds its site walks dispatch
    /// on are read out of the IL REACHABLE FROM <c>Analyze</c>, its one entry
    /// point, including the compiler-generated nested types that hold a lambda
    /// body or an iterator's switch.
    /// <para>
    /// Reachability is what makes the read load-bearing rather than merely
    /// deep. Scanning every method the type declares also counts a helper
    /// nothing calls: a walk dropped from <c>Analyze</c> keeps every kind it
    /// dispatches on inside the covered set, so coverage and the stale check
    /// both stay green while the site has stopped being visited — and the
    /// ordinary fixtures carry no division at their row slots, so their
    /// classifications would not expose it either.
    /// </para>
    /// </summary>
    [Fact]
    public void EverySiteTheSlotOwnerWalks_IsCoveredByAPosition()
    {
        var analyzer = typeof(SemanticAnalyzer).Assembly
            .GetType("Trulic.Compiler.Analysis.NumericNarrowingAnalyzer")
            ?? throw new InvalidOperationException("NumericNarrowingAnalyzer not found.");
        var analyze = analyzer.GetMethod("Analyze", BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("NumericNarrowingAnalyzer.Analyze not found.");

        var dispatched = IlProbe.DispatchedAstTypeNamesFrom(analyze, analyzer);

        var uncovered = dispatched
            .Where(n => !PositionsCovering.ContainsKey(n) && !PositionDeclines.ContainsKey(n))
            .OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.True(uncovered.Count == 0,
            "The slot owner walks site kind(s) no position covers and no decline names: "
            + string.Join(", ", uncovered)
            + ".\nCross it as a position, or decline it here naming what crosses it instead.");

        var stale = PositionsCovering.Keys.Concat(PositionDeclines.Keys)
            .Where(k => !dispatched.Contains(k))
            .OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.True(stale.Count == 0,
            "Position coverage names site kind(s) the slot owner no longer walks: "
            + string.Join(", ", stale));

        var generated = EveryCell().Select(c => c.Position).ToHashSet(StringComparer.Ordinal);
        var phantom = PositionsCovering
            .SelectMany(e => e.Value.Select(p => (Kind: e.Key, Position: p)))
            .Where(x => !generated.Contains(x.Position))
            .Select(x => $"{x.Kind} -> '{x.Position}'")
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.True(phantom.Count == 0,
            "Position coverage claims kind(s) are crossed by a position no cell uses:\n  "
            + string.Join("\n  ", phantom));
    }

    /// <summary>
    /// Both halves of the one <c>ShapeDecl</c> dispatch, MEASURED. The position
    /// axis crosses the pair at a transition <c>with</c> as well as at an
    /// <c>example</c>, but every pair those cells carry is answered by the
    /// host, so a cell cannot tell the day the slot owner stops walking one of
    /// the two sites. Neither can
    /// <see cref="EverySiteTheSlotOwnerWalks_IsCoveredByAPosition"/>: the
    /// transition walk reaches its updates through typed properties and
    /// type-tests no node kind of its own, so no IL read can see it leave.
    /// <para>
    /// A division into an integer field is the one value the owner itself
    /// refuses, which makes it the shape whose answer comes from the walk being
    /// there. Dropping either arm of <c>WalkStructureMembers</c> turns the
    /// matching half of this clean.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("transition-update")]
    [InlineData("example-value")]
    public void EachHalfOfTheStructureWalk_RefusesADivisionIntoAnIntegerField(string half)
    {
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", NarrowingIntoAField(half))]);

        Assert.True(
            string.Equals(
                $"rejected [{DiagnosticCodes.DivisionResultRequiresExplicitRounding}]",
                outcome.Render(),
                StringComparison.Ordinal),
            $"The `{half}` half of WalkStructureMembers no longer refuses a division into an "
            + $"integer field — it is '{outcome.Render()}'. That site has stopped being walked, "
            + "and the grid's cells at that position cannot see it: they are answered by the "
            + $"host.\n{outcome.Detail}");
    }

    /// <summary>
    /// A shape whose integer field is fed a division, reached through a
    /// transition arrow or through an <c>example</c>. The divisor is a non-zero
    /// literal, so the zero rule is satisfied and the narrowing is what answers.
    /// </summary>
    private static string NarrowingIntoAField(string half) =>
        "module Test.StructureWalk\n\n"
        + "union DocStatus {\n  A\n  B\n}\n\n"
        + "pure Rate(): Decimal\n  verify \"its own value\" {\n    () == 5.00\n  }\n"
        + "{\n  return 5.00;\n}\n\n"
        + "shape Doc {\n  Status: DocStatus\n  F: Integer\n\n"
        + (half == "transition-update"
            ? "  transitions on Status {\n    Go(n: Integer) {\n      A => B\n"
              + "        with { F: n / 2 }\n    }\n\n    Back() {\n      B => A\n    }\n\n"
              + "    verify \"the update lands\" {\n      Go(Doc.Only, 4) is { Status: DocStatus.B }\n"
              + "    }\n  }\n\n"
            : "")
        + "  example Only {\n    Status: DocStatus.A\n"
        + $"    F: {(half == "example-value" ? "Rate() / 2" : "1")}\n  }}\n}}\n";

    /// <summary>
    /// The claim TIER the position axis reaches, read from the slot owner's own
    /// <c>Surface</c> enum.
    /// <para>
    /// <c>Proof</c> is only PARTLY covered, and the split is stated rather than
    /// rounded up: <c>NumericNarrowingAnalyzer.CheckRowInputs</c> sets it for a
    /// proof's <c>where</c> filter — which <c>where-clause</c> crosses — and
    /// also for every proof assertion ROW, which no position here crosses,
    /// because both row positions build <c>verify</c> blocks. That is declined,
    /// not covered.
    /// </para>
    /// <para>
    /// <c>Conjecture</c> is uncovered and stated as such: a conjecture is
    /// sampled rather than compiled, so this classifier — which stops at Roslyn
    /// — cannot see it, and the cells that would live there belong to the
    /// verification tier.
    /// </para>
    /// </summary>
    [Fact]
    public void EveryClaimSurfaceTheSlotOwnerNames_IsCoveredOrStated()
    {
        var surface = typeof(SemanticAnalyzer).Assembly
            .GetType("Trulic.Compiler.Analysis.NumericNarrowingAnalyzer")!
            .GetNestedType("Surface", BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("NumericNarrowingAnalyzer.Surface not found.");

        var covered = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Executable"] = "every position but `where-clause`",
            ["Proof"] = "PARTLY — the `where-clause` position crosses a proof's `where` filter. "
                + "The same surface is set for a proof assertion ROW, which no position here "
                + "crosses: both row positions build `verify` blocks. That half is #853's, which "
                + "crosses this route axis at the ENCODER tier; this grid is the analysis/Roslyn "
                + "tier and neither covers the other. It is cited by NUMBER until its grid exists, "
                + "because CitationIntegrityTests.EveryCitedTestTypeExists resolves a named test "
                + "type against what the assembly compiles.",
            ["Conjecture"] = "UNCOVERED — sampled, not compiled; the cells belong to the "
                + "verification tier and are not crossed here",
        };

        var named = Enum.GetNames(surface).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var missing = named.Where(n => !covered.ContainsKey(n)).ToList();
        Assert.True(missing.Count == 0,
            "The slot owner names claim surface(s) this grid neither covers nor states: "
            + string.Join(", ", missing));

        var stale = covered.Keys.Where(k => !named.Contains(k, StringComparer.Ordinal)).ToList();
        Assert.True(stale.Count == 0,
            "Surface coverage names surface(s) the owner no longer has: "
            + string.Join(", ", stale));
    }

    // ---------------------------------------------------------------------
    // Vacuity and turnstile guards
    // ---------------------------------------------------------------------

    /// <summary>
    /// Every name the derived axis offers has a sample. A name that gained an
    /// ABI row fails HERE, naming itself, rather than throwing out of a cell.
    /// </summary>
    [Fact]
    public void EveryNameOnTheAxis_HasASampleValue()
    {
        var missing = OperandTypeGrid.Names.Where(n =>
        {
            try { OperandTypeGrid.Sample(n); return false; }
            catch (ArgumentOutOfRangeException) { return true; }
        }).ToList();

        Assert.True(missing.Count == 0,
            "Name(s) on the axis with no sample value: " + string.Join(", ", missing));
    }

    /// <summary>
    /// The name axis is the vocabulary filtered by the ABI walk, never a seed
    /// list filtered. <c>Money</c> and <c>Quantity</c> are advertised with no
    /// ABI row; <c>Byte</c> is the sharper case — no row either, and its name
    /// happens to spell a real BCL type.
    /// </summary>
    [Fact]
    public void TheNameAxis_IsDerivedAndCarriesTheTimeModel()
    {
        foreach (var required in new[]
                 { "Instant", "DateTime", "Date", "Time", "Duration", "Integer", "Decimal" })
        {
            Assert.Contains(required, OperandTypeGrid.Names);
        }

        Assert.DoesNotContain("Money", OperandTypeGrid.Names);
        Assert.DoesNotContain("Quantity", OperandTypeGrid.Names);
        Assert.DoesNotContain("Byte", OperandTypeGrid.Names);
        Assert.DoesNotContain("Void", OperandTypeGrid.Names);
        Assert.Equal("void", CommonEmitter.MapType("Void"));
    }

    /// <summary>
    /// Every entry in a prediction table must name a pair the grid generates. A
    /// renamed axis value would otherwise turn a pinned cell into an unwatched
    /// clean-by-default one, which is what a baseline exists to prevent.
    /// </summary>
    [Fact]
    public void EveryPredictedPair_NamesAPairTheGridGenerates()
    {
        var generated = (from l in OperandTypeGrid.Names from r in OperandTypeGrid.Names
                         select $"{l}|{r}").ToHashSet(StringComparer.Ordinal);

        var orphans = SlotAccepts
            .Concat(HostExplicitOnly).Concat(MergeAlsoAccepts).Concat(ZoneInventingPairs)
            .Concat(LiteralAtASlot.Keys).Concat(EqualityAcceptsLiteral)
            .Concat(BareLiteralNames.Select(n => $"{n}|{n}"))
            .Where(k => !generated.Contains(k))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal).ToList();

        Assert.True(orphans.Count == 0,
            "A prediction table names pair(s) the grid does not generate — an axis value was "
            + "renamed or removed and the table was not updated:\n  " + string.Join("\n  ", orphans));
    }

    /// <summary>
    /// The <c>where-clause</c> position classifies every pair as clean, so on
    /// its own it could equally mean "analysis never reaches a proof's filter".
    /// It does reach it: a narrowing inside the same filter is refused, which is
    /// the reference's own example (§4.8.4). Without this the position would be
    /// a vacuous axis value whose clean cells — the <c>not-classified-here</c>
    /// family <see cref="TheGrid_HasExactlyThesePerFamilyCounts"/> sizes —
    /// assert nothing.
    /// </summary>
    [Fact]
    public void TheProofFilter_IsReachedByAnalysis_EvenThoughNoPairIsRefusedThere()
    {
        var outcome = InvariantClassifier.ClassifySources([("Filter.trulic", """
            module Test.ProofFilter

            pure Twice(n: Integer): Integer
              verify "concrete case" {
                (3) == 6
              }
              proof "twice is at or above n" forall (n: Integer) where Twice(n / 1) >= n {
                (n) == n + n
              }
            {
              return n + n;
            }
            """)]);

        Assert.Equal("rejected", outcome.Status);
        Assert.Contains(DiagnosticCodes.DivisionResultRequiresExplicitRounding, outcome.DiagnosticCodes);
    }

    // ---------------------------------------------------------------------
    // The operator cells this PR measured and nothing else re-takes
    // ---------------------------------------------------------------------

    /// <summary>
    /// The names the temporal refusal recognises, written down so the civil
    /// axis below does not read the same predicate it is measuring — an axis
    /// derived from <see cref="ExpressionTypes.IsTemporalBase"/> would shrink
    /// itself the moment that predicate widened, and the cells would leave
    /// silently instead of failing.
    /// <see cref="TheTemporalRefusal_RecognisesExactlyTheseNames"/> holds the
    /// two sides together.
    /// <para>
    /// It widened exactly once, and this list is what made the move visible:
    /// #793 added the three civil names, every cell over them left this file
    /// for <c>TemporalArithmeticGridTests</c>' operand axis, and <c>Uuid</c> is
    /// what remains — the one name with a string-literal spelling that no
    /// temporal rule governs.
    /// </para>
    /// </summary>
    private static readonly string[] TemporalArithmeticOperands =
        ["Date", "DateTime", "Duration", "Instant", "Time"];

    /// <summary>
    /// The written-down side above, against the owner. Widening the refusal
    /// fails here, naming what to do: move those cells onto
    /// <c>TemporalArithmeticGridTests</c>' operand axis, which can state what
    /// each one denotes.
    /// </summary>
    [Fact]
    public void TheTemporalRefusal_RecognisesExactlyTheseNames()
    {
        var recognised = OperandTypeGrid.Names
            .Where(ExpressionTypes.IsTemporalBase)
            .OrderBy(n => n, StringComparer.Ordinal).ToList();

        Assert.Equal(TemporalArithmeticOperands, recognised);
    }

    private static readonly string[] OperatorAxis = ["+", "-", "*", "/", "<", "<=", ">", ">="];

    /// <summary>
    /// The civil scalars: the names with a string-literal spelling that the
    /// temporal refusal does not cover. Derived from the spelling owner, so a
    /// scalar that gains a literal form crosses every operator here at once.
    /// </summary>
    private static List<string> CivilScalars() =>
        CommonEmitter.StringLiteralScalarNames
            .Except(TemporalArithmeticOperands, StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal).ToList();

    /// <summary>
    /// The RIGHT operand ranges over the whole name axis, not over the civil
    /// names again. Crossing civil against itself left <c>Date + Integer</c> —
    /// a pair the spec names explicitly — with no test behind it, and
    /// <c>TemporalArithmeticGridTests.Cells</c> skips it too because neither
    /// operand is <c>Instant</c> or <c>Duration</c>. <c>/</c> is on the axis
    /// for the same reason: that sibling grid lists it and skips every pair
    /// with no temporal operand, so <c>Date / Integer</c> was in neither.
    /// </summary>
    public static TheoryData<string, string, string> CivilOperatorCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var left in CivilScalars())
        foreach (var right in OperandTypeGrid.Names)
        foreach (var op in OperatorAxis)
            data.Add(left, op, right);
        return data;
    }

    /// <summary>
    /// The divisor names a zero guard can be WRITTEN over. <c>check b != 0</c>
    /// is itself a comparison, so a non-numeric divisor fails the guard's own
    /// typing and the cell says that too. Written down here rather than read
    /// back from the numeric classifier, so this file supplies one side of
    /// <see cref="AZeroGuard_IsWritableOverExactlyTheseDivisors"/> and the
    /// pipeline the other.
    /// </summary>
    private static readonly string[] GuardableDivisors =
        ["Decimal", "Int32", "Int64", "Integer"];

    /// <summary>
    /// One operator cell's module. The divisor is guarded for <c>/</c> and only
    /// there: unguarded, the language's own zero rule (§4.8.3) answers before
    /// the operand pair is typed and all sixty <c>/</c> cells collapse onto it,
    /// leaving the pair question this axis exists to ask unmeasured.
    /// <see cref="TheZeroGuard_AnswersBeforeThePairIsTyped"/> holds both halves
    /// of that, so the guard cannot quietly stop being the reason.
    /// </summary>
    private static string OperatorCell(string left, string op, string right, bool guarded) =>
        "module Test.CivilOperator\n\n"
        + (guarded ? "error MathError {\n  DivideByZero\n}\n\n" : "")
        + $"pure Op(a: {left}, b: {right}): Boolean\n"
        + (guarded ? "  rejects MathError\n  check b != 0 rejects MathError.DivideByZero\n" : "")
        + "  verify \"the shape of the signature, not its values\" {\n"
        + $"    ({OperandTypeGrid.Sample(left)}, {OperandTypeGrid.Sample(right)}) == true\n  }}\n"
        + $"{{\n  let r = a {op} b;\n  return r == r;\n}}\n";

    /// <summary>
    /// What an operator over a CIVIL left operand does, as a rule with
    /// <c>invariant-violation [CS0019]</c> as the fallthrough.
    /// <para>
    /// Pinned as the exact rendered outcome rather than as the ABSENCE of
    /// <c>UndefinedTemporalArithmetic</c>. An absence-only assertion cannot
    /// tell <c>Time - Time</c>, which compiles clean because the host hands
    /// back a <c>TimeSpan</c> the language never named, from <c>Uuid &lt; Uuid</c>,
    /// which is legitimately clean — and the next PR in the plan flips these
    /// cells and needs the net to bite on a wrong ACCEPTANCE.
    /// </para>
    /// </summary>
    private static (string Render, Reason? Reason) ExpectedOperatorOutcome(
        string left, string op, string right)
    {
        if (TemporalArithmeticOperands.Contains(right, StringComparer.Ordinal))
        {
            return ($"rejected [{DiagnosticCodes.UndefinedTemporalArithmetic}]",
                new Spec("3.1", "the temporal refusal recognises the right operand"));
        }
        // `/` converts both operands to `decimal`, so a civil left operand fails
        // the CONVERSION rather than the operator lookup — which is the pair
        // typing answering, now that the guard has moved the zero rule out of
        // the way. A divisor no guard can be written over adds the guard's own
        // inference failure, a second thing the cell says.
        if (op == "/")
        {
            return (GuardableDivisors.Contains(right, StringComparer.Ordinal)
                    ? "invariant-violation [CS0030]"
                    : "invariant-violation [CS0030, CS0411]",
                new Defect(835,
                    "no Trulic rule types the pair, so the host's own conversion to `decimal` names it"));
        }

        if (op == "+" && right == "String")
        {
            return ($"rejected [{DiagnosticCodes.ImplicitRendering}]",
                new Spec("3.1.2", "adding to a String would render the left operand implicitly"));
        }
        if (left == right && op is "<" or "<=" or ">" or ">=")
            return ("clean", null);

        return ("invariant-violation [CS0019]",
            new Defect(835, "no Trulic rule refuses the pair, so the host names it"));
    }

    [Theory]
    [MemberData(nameof(CivilOperatorCells))]
    public void AnOperatorOverACivilScalar_LandsWhereThisTableSays(
        string left, string op, string right)
    {
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", OperatorCell(left, op, right, guarded: op == "/"))]);

        var (expected, reason) = ExpectedOperatorOutcome(left, op, right);
        Assert.True(string.Equals(expected, outcome.Render(), StringComparison.Ordinal),
            $"`{left} {op} {right}` is '{outcome.Render()}' but the table says '{expected}'.\n"
            + "A cell that legitimately moved moves in ExpectedOperatorOutcome with the reason "
            + "that explains it. An operator that starts being ACCEPTED is the case this pin "
            + "exists for — the absence assertion it replaced could not see one.\n"
            + outcome.Detail);

        // The reason is part of the cell, not commentary on it: the baseline
        // promises reason data for every non-clean cell, and a count over
        // renders alone cannot see a rule that stopped carrying one.
        AssertReasonMatchesOutcome($"{left} {op} {right}", expected, reason);
    }

    /// <summary>
    /// The convention every operator cell's reason follows: a Trulic refusal
    /// names the reference SECTION that mandates it, a host violation names the
    /// ISSUE that owns the missing rule, and only a legitimately clean cell may
    /// name nothing. A cell typed the other way round reads as settled
    /// language design when it is an open defect, or the reverse.
    /// </summary>
    private static void AssertReasonMatchesOutcome(string cell, string render, Reason? reason)
    {
        if (render.StartsWith("rejected", StringComparison.Ordinal))
        {
            Assert.True(reason is Spec,
                $"`{cell}` is a Trulic refusal but names {Describe(reason)} rather than a "
                + "reference section. A refusal the language makes is mandated by the spec.");
        }
        else if (render.StartsWith("invariant-violation", StringComparison.Ordinal))
        {
            Assert.True(reason is Defect,
                $"`{cell}` reaches the host but names {Describe(reason)} rather than an issue. "
                + "A pair no Trulic rule governs is a defect, not settled design.");
        }
        else
        {
            Assert.True(reason is null or Defect,
                $"`{cell}` is clean but names {Describe(reason)}. A clean cell either needs no "
                + "reason or names the defect that makes its cleanness a breach.");
        }

        Assert.True(reason is null || !string.IsNullOrWhiteSpace(reason.What),
            $"`{cell}` names {reason?.Id} with no explanation of what it means.");
    }

    private static string Describe(Reason? reason) => reason switch
    {
        null => "no reason",
        Spec spec => $"the reference section {spec.Id}",
        _ => $"the issue {reason.Id}",
    };

    /// <summary>
    /// Which family an operator cell belongs to. One classifier, so the counts
    /// below and the samples a drift names come from the same reading.
    /// <para>
    /// <c>clean-naming-a-defect</c> is EMPTY and stays in the classifier for
    /// that reason. It held <c>Time - Time</c> and <c>DateTime - DateTime</c>,
    /// the two cells that compiled into a host type the language never named,
    /// until #793 refused them. A cell that starts being accepted while naming
    /// a defect lands here again, and the count below — which does not list the
    /// family — fails on the first member.
    /// </para>
    /// </summary>
    private static string OperatorFamily(string render, Reason? reason)
    {
        if (render == "clean") return reason is null ? "clean" : "clean-naming-a-defect";
        if (render == $"rejected [{DiagnosticCodes.UndefinedTemporalArithmetic}]")
            return "temporal-refusal";
        if (render == $"rejected [{DiagnosticCodes.ImplicitRendering}]") return "implicit-rendering";
        if (render == "invariant-violation [CS0030]") return "division-left-not-numeric";
        if (render == "invariant-violation [CS0030, CS0411]")
            return "division-left-not-numeric-divisor-unguardable";
        if (render == "invariant-violation [CS0019]") return "host-refusal";
        return "UNCLASSIFIED";
    }

    private static IEnumerable<(string Cell, string Family)> OperatorCells() =>
        from left in CivilScalars()
        from right in OperandTypeGrid.Names
        from op in OperatorAxis
        let outcome = ExpectedOperatorOutcome(left, op, right)
        select ($"{left} {op} {right}", OperatorFamily(outcome.Render, outcome.Reason));

    /// <summary>
    /// The operator table's own shape: exactly these families, at these sizes.
    /// The four clean cells are <c>Uuid</c> ordered against itself, which the
    /// host answers and no Trulic rule asks about.
    /// <para>
    /// The table lost three quarters of its cells in #793 and gained nothing.
    /// That is the axis working: <see cref="CivilScalars"/> is derived from
    /// <see cref="TemporalArithmeticOperands"/>, so widening the temporal
    /// refusal to <c>Date</c>, <c>Time</c> and <c>DateTime</c> moved every cell
    /// over those three onto <c>TemporalArithmeticGridTests</c>' operand axis,
    /// where a cell states what the language DENOTES rather than what the host
    /// happens to do. That grid grew from 448 cells to 1,000 in the same
    /// change.
    /// </para>
    /// <para>
    /// The <c>/</c> families are the ones the guarded divisor bought: with the
    /// zero rule answering first they were one family, and none of them said
    /// anything about the operand pair.
    /// </para>
    /// </summary>
    [Fact]
    public void TheOperatorTable_HasExactlyTheseCounts()
    {
        var expected = new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            ["clean"] = 4,
            ["division-left-not-numeric"] = 4,
            ["division-left-not-numeric-divisor-unguardable"] = 6,
            ["host-refusal"] = 65,
            ["implicit-rendering"] = 1,
            ["temporal-refusal"] = 40,
        };

        var cells = OperatorCells().ToList();
        var actual = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (_, family) in cells)
            actual[family] = actual.TryGetValue(family, out var n) ? n + 1 : 1;

        var drift = expected.Keys.Union(actual.Keys, StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .Select(k => (Family: k,
                Want: expected.TryGetValue(k, out var w) ? w : 0,
                Got: actual.TryGetValue(k, out var g) ? g : 0))
            .Where(x => x.Want != x.Got)
            .ToList();

        Assert.True(drift.Count == 0,
            "The operator table's counts moved:\n  "
            + string.Join("\n  ", drift.Select(x =>
                $"{x.Family} {(x.Got > x.Want ? "GREW above" : "SHRANK below")} {x.Want}"
                + $" — members include {string.Join("; ", SampleOf(cells, x.Family))}"))
            + "\nMove the rule in ExpectedOperatorOutcome and the count together, with the "
            + "reason that explains the move.\n" + SamplesAreNotMovers + "\n" + NewTotalsWithheld);

        var total = cells.Count;
        Assert.True(total == ExpectedOperatorCells,
            $"The operator table's total {(total > ExpectedOperatorCells ? "GREW above" : "SHRANK below")} "
            + $"{ExpectedOperatorCells}. An axis gained or lost a value; cross it deliberately and "
            + "move this figure with the reason.\n" + NewTotalsWithheld);
    }

    private const int ExpectedOperatorCells = 120;

    /// <summary>
    /// The claim the guarded divisor rests on, measured from both sides: the
    /// zero rule answers an UNGUARDED <c>/</c> before the pair is typed, and
    /// guarding is what lets the pair answer instead. Without this the fixture
    /// could quietly stop guarding and sixty cells would collapse back onto one
    /// rule while every one of them still passed.
    /// </summary>
    [Fact]
    public void TheZeroGuard_AnswersBeforeThePairIsTyped()
    {
        var unguarded = InvariantClassifier.ClassifySources(
            [("Cell.trulic", OperatorCell("Uuid", "/", "Integer", guarded: false))]);

        Assert.True(
            string.Equals(
                $"rejected [{DiagnosticCodes.DivisionByZeroNotGuarded}]",
                unguarded.Render(),
                StringComparison.Ordinal),
            "An unguarded `Uuid / Integer` is no longer answered by the zero rule (§4.8.3), so "
            + $"the guard in OperatorCell may no longer be what these cells measure.\n{unguarded.Detail}");

        var guarded = InvariantClassifier.ClassifySources(
            [("Cell.trulic", OperatorCell("Uuid", "/", "Integer", guarded: true))]);

        Assert.False(
            guarded.Render().Contains(DiagnosticCodes.DivisionByZeroNotGuarded, StringComparison.Ordinal),
            "The guard no longer satisfies the zero rule, so the `/` cells are measuring it again "
            + $"rather than the operand pair.\n{guarded.Detail}");
    }

    /// <summary>
    /// The set above, against the pipeline: exactly the divisors a zero guard
    /// COMPILES over. A name that gains or loses a numeric reading moves this
    /// list and the two <c>/</c> family counts together.
    /// </summary>
    [Fact]
    public void AZeroGuard_IsWritableOverExactlyTheseDivisors()
    {
        var writable = OperandTypeGrid.Names.Where(name =>
        {
            var source = "module Test.CivilOperator\n\n"
                + "error MathError {\n  DivideByZero\n}\n\n"
                + $"pure G(b: {name}): Boolean\n"
                + "  rejects MathError\n  check b != 0 rejects MathError.DivideByZero\n"
                + "  verify \"the guard's own typing\" {\n"
                + $"    ({OperandTypeGrid.Sample(name)}) == true\n  }}\n"
                + "{\n  return true;\n}\n";
            return InvariantClassifier.ClassifySources([("Cell.trulic", source)]).Render() == "clean";
        }).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        Assert.Equal(GuardableDivisors, writable);
    }

    /// <summary>
    /// Unary negation is the operator axis's one-operand end, and it falls the
    /// same way at every civil name: the host has no <c>-</c> for any of them.
    /// </summary>
    [Theory]
    [MemberData(nameof(CivilNames))]
    public void NegatingACivilScalar_LandsWhereThisTableSays(string type)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", $$"""
            module Test.CivilNegation

            pure Op(a: {{type}}): Boolean
              verify "the shape of the signature, not its values" {
                ({{OperandTypeGrid.Sample(type)}}) == true
              }
            {
              let r = -a;
              return r == r;
            }
            """)]);

        Assert.True(
            string.Equals("invariant-violation [CS0023]", outcome.Render(), StringComparison.Ordinal),
            $"`-{type}` is '{outcome.Render()}' but the table says "
            + "'invariant-violation [CS0023]'. If the refusal widened, move this cell onto "
            + "TemporalArithmeticGridTests' operand axis.\n" + outcome.Detail);
    }

    public static TheoryData<string> CivilNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in CivilScalars()) data.Add(name);
        return data;
    }
}
