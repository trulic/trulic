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
/// The defect class here is ONE missing question met at many sites, found by
/// hand one site at a time. A grid over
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
/// the <c>ConstructMatrix/matrix-baseline.txt</c> convention: a cell is retired
/// by editing the rule that predicts it and the count beside it, never by
/// deleting a baseline line.
/// </para>
/// <para>
/// A declared scalar slot is now the LANGUAGE's question (#835, TRULIC2115),
/// so <c>clean</c> is the fallthrough at those seven positions and
/// <see cref="OperandTypeGrid.SlotAcceptsByTheLanguage"/> names what they
/// accept. What remains host-typed is the <c>branch-merge</c> position, whose
/// common-type rule <see cref="HostSlotAccepts"/> and
/// <see cref="MergeAlsoAccepts"/> describe; a pair the host joins to no type
/// there is the language's TRULIC2115 now (#1216), so none of the 8,511
/// cells that reached the host before the slot rule existed still does.
/// Verify-row equality (<c>row-operator</c>) is analysis-owned TRULIC2116 for
/// mismatched governed scalars (#789).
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

    private static readonly Reason MergeRefusal = new Spec(
        "3.6",
        "a branch no slot types must give one type, and the language refuses two built-ins the host joins to none");

    private static readonly Reason SlotRuleRefusal = new Spec(
        "3.1",
        "a scalar slot takes its own type or a wider number, and the language refuses every other pair");

    private static readonly Reason MismatchedRowEquality = new Defect(
        789,
        "verify-row EqualityValue is analysis-owned: identical declared bases only at ==/!=");

    private static readonly Reason LiteralTextRule = new Spec(
        "3.1",
        "a bare literal target-types, and the text rule refuses one that names no value of the stated type");

    private static readonly Reason InventedZone = new Defect(
        835,
        "host-accepted through a conversion that reads TimeZoneInfo.Local, so the value carries a zone the author never wrote");

    /// <summary>
    /// Why the pipeline answered <c>clean</c>. The word is several distinct
    /// states — the members below name each — and a cell that cannot tell them
    /// apart cannot report the day one becomes another. The sharpest case is
    /// <c>where-clause</c>, where most pairs are a mismatch nothing compiles:
    /// pinning those as a bare <c>clean</c> would read as "accepted".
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
    // What the HOST accepts. One side of every comparison below; the pipeline
    // supplies the other. What the LANGUAGE accepts is written down once, in
    // OperandTypeGrid.SlotAcceptsByTheLanguage.
    // ---------------------------------------------------------------------

    /// <summary>
    /// The name pairs the HOST accepts by assignment. The language answers a
    /// declared slot itself now, so this table serves <c>branch-merge</c>
    /// alone — a conditional expression is typed by the host's common-type
    /// rule, and the two arms meet before any declaration does.
    /// <para>
    /// <c>DateTime -&gt; Instant</c> is among them, and it carries a zone the
    /// author never wrote: the host defines an implicit <c>DateTime</c>-to-
    /// <c>DateTimeOffset</c> conversion that reads the machine's local zone.
    /// It is not the only such cell — <c>Instant -&gt; DateTime</c> in
    /// <see cref="MergeAlsoAccepts"/> reaches the same conversion from the
    /// other arm of the merge — and
    /// <see cref="TheZoneInventingCells_AreExactlyThese"/> holds both against
    /// that list rather than leaving either as a bare <c>clean</c>.
    /// </para>
    /// </summary>
    private static readonly HashSet<string> HostSlotAccepts = new(StringComparer.Ordinal)
    {
        "Boolean|Boolean", "Bytes|Bytes", "CalendarDuration|CalendarDuration",
        "Date|Date", "DateTime|DateTime", "DateTime|Instant",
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
    /// or a branch merge. At <c>row-operator</c> mismatched scalars refuse
    /// TRULIC2116 (#789) and at <c>where-clause</c> nothing here compiles it,
    /// so neither is annotated — those are different claims, not this one.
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
    /// Verify-row <c>==</c> is analysis-owned (#789): identical declared bases
    /// only. Two <c>Bytes</c> stay clean through the element-wise rule (§3.7.5)
    /// — <c>Cell_MatchesItsExpectedClassification</c> over <c>row-operator</c>.
    /// </summary>
    private static Prediction RowOperator(string feed, string left, string right)
    {
        var pair = $"{left}|{right}";
        var literal = feed == "literal" && BareLiteralNames.Contains(left);

        // A bare literal may target-type to the declared RESULT (`right`).
        if (literal && OperandTypeGrid.ConstantTargetTypes(left, right))
        {
            if (LiteralAtASlot.TryGetValue(pair, out var refusal) && refusal != "clean")
                return Breaks(refusal, LiteralTextFamily(refusal), LiteralTextRule);
            return TargetTyped(pair);
        }

        // Same declared base — the grid writes bare built-in names, so no alias
        // peel is in play. Every name on this axis is governed, which
        // `ScalarSlotFitTests.TheEqualityAxis_IsExactlyTheGovernedVocabulary`
        // holds, so a pair the table omits is a REFUSAL and not a decline.
        return OperandTypeGrid.EqualityAccepts(left, right)
            ? Clean("accepted", Because.HostAccepted)
            : Breaks(
                "rejected " + DiagnosticCodes.MismatchedScalarEquality,
                "mismatched-scalar-equality",
                MismatchedRowEquality);
    }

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

    /// <summary>
    /// The grid's sample on a pull request (<see cref="GridSample"/>). The core is the
    /// operand pair, crossed in full: the language's answer is a function of the two types.
    /// The position and the feed are contexts, each met with every pair.
    /// </summary>
    internal static readonly GridSample.Axes Axes = new([2, 3], 0, 1);

    /// <summary>The cells this run measures: <see cref="Cells"/>, sampled on a pull request.</summary>
    public static IEnumerable<object[]> RunCells() => GridSample.Of(Cells(), Axes);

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
    [MemberData(nameof(RunCells))]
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

        // No cell draws a WARNING-severity Trulic code. Left unpinned, a cell
        // that starts drawing one keeps its status and stays green while
        // saying something new.
        Assert.True(outcome.WarningCodes.Count == 0,
            $"Cell '{position}|{feed}|{left}|{right}' drew warning(s) "
            + $"[{string.Join(", ", outcome.WarningCodes)}]. No cell drew one when this grid was "
            + "written; pin the new code against the rule that explains it.");
    }

    /// <summary>
    /// What the cell must be. Four rules, in order: the proof filter is not
    /// compiled here; the row's <c>==</c> is analysis-owned TRULIC2116 (#789);
    /// a branch merge is typed by the host's common-type rule; and a
    /// declared slot accepts <see cref="OperandTypeGrid.SlotAcceptsByTheLanguage"/>
    /// and refuses everything else.
    /// <para>
    /// A table's FALLTHROUGH DIRECTION follows WHO OWNS THE QUESTION, and both
    /// directions are present here. Where Trulic itself refuses, <c>clean</c>
    /// is the fallthrough and the table names the refusals:
    /// <see cref="RowOperator"/>, <see cref="LiteralAtASlot"/>
    /// and the <c>where-clause</c> branch. Where the HOST refuses and Trulic
    /// asks nothing, the table names what the host ACCEPTS and the fallthrough
    /// is broken: <see cref="HostSlotAccepts"/> and <see cref="MergeAlsoAccepts"/>.
    /// </para>
    /// <para>
    /// The second form is not the first written backwards. Where Trulic asks
    /// nothing, a <c>clean</c> default would predict SUCCESS for pairs that
    /// genuinely break, and inverting those tables would mean enumerating the
    /// cells they cover — the enumeration the derived form exists to avoid. An
    /// acceptance table cannot report that its population moved, so the
    /// compensating control is
    /// <see cref="TheGrid_HasExactlyThesePerFamilyCounts"/>, which can.
    /// </para>
    /// <para>
    /// The declared-slot positions took the FIRST form when #835 changed the
    /// question's owner: the language refuses there, so <c>clean</c> is their
    /// fallthrough and
    /// <see cref="OperandTypeGrid.SlotAcceptsByTheLanguage"/> names the
    /// acceptances. <see cref="HostSlotAccepts"/> keeps the second form for
    /// <c>branch-merge</c>, where the host still types the meet.
    /// </para>
    /// </summary>
    private static Prediction Predict(string position, string feed, string left, string right)
    {
        var pair = $"{left}|{right}";
        var literal = feed == "literal" && BareLiteralNames.Contains(left);

        if (position == "where-clause")
            return Clean("not-classified-here", Because.NotClassifiedHere);

        if (position == "row-operator")
            return RowOperator(feed, left, right);

        if (position == "branch-merge")
        {
            if (HostSlotAccepts.Contains(pair) || MergeAlsoAccepts.Contains(pair))
                return AcceptedAt(pair);
            // No slot types the merge, so the language asks whether the
            // results share a type, and refuses the pairs the host joined to
            // none (CS0173) before it saw them (#1216).
            return Breaks("rejected " + DiagnosticCodes.ScalarSlotTypeMismatch, "merge-no-common-type", MergeRefusal);
        }

        // The LANGUAGE answers a declared slot now (#835), so `clean` is the
        // fallthrough here and the refusal is what the table names — the first
        // of the two forms AGENTS.md describes, which is what this position's
        // rules turned into when the question changed owner.
        if (OperandTypeGrid.SlotAccepts(left, right))
            return AcceptedAt(pair);

        // A CONSTANT still target-types, and only where the emitter can spell
        // it there: a number into a numeric slot, a string literal into one of
        // the scalars it spells. Its own type is not the slot question, so the
        // literal rules answer instead.
        if (literal && OperandTypeGrid.ConstantTargetTypes(left, right))
        {
            if (LiteralAtASlot.TryGetValue(pair, out var targetTyped))
            {
                return targetTyped == "clean"
                    ? TargetTyped(pair)
                    : Breaks(targetTyped, LiteralTextFamily(targetTyped), LiteralTextRule);
            }
            return TargetTyped(pair);
        }

        return Breaks(
            "rejected " + DiagnosticCodes.ScalarSlotTypeMismatch, "slot-type-mismatch",
            SlotRuleRefusal);
    }

    /// <summary>
    /// An accepted pair at a declared slot or a branch merge, separating the
    /// two whose acceptance invents a zone.
    /// </summary>
    private static Prediction AcceptedAt(string pair) =>
        ZoneInventingPairs.Contains(pair)
            ? Clean("accepted-inventing-a-zone", Because.HostInventedAZone, InventedZone)
            : Clean("accepted", Because.HostAccepted);

    internal static string LiteralTextFamily(string refusal) =>
        "literal-text-" + refusal.Split(' ')[1];

    /// <summary>
    /// The refusal a bare literal of <paramref name="valueType"/> draws when it
    /// target-types to a <paramref name="slotType"/>, or null when the text
    /// names a value of it. Published so the temporal grid reads the same
    /// table: a string literal target-types at a COMPARISON too (#794), so the
    /// two grids must not disagree about what `"abc"` means at a `Date`.
    /// </summary>
    internal static string? LiteralTextRefusalFor(string valueType, string slotType) =>
        LiteralAtASlot.TryGetValue($"{valueType}|{slotType}", out var refusal)
        && !string.Equals(refusal, "clean", StringComparison.Ordinal)
            ? refusal
            : null;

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
    /// The tally is by RULE rather than by rendered code. The PR body carries
    /// the same table.
    /// </para>
    /// </summary>
    [Fact]
    public void TheGrid_HasExactlyThesePerFamilyCounts()
    {
        var expected = new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            ["accepted"] = 1054,
            ["accepted-inventing-a-zone"] = 12,
            ["literal-target-typed"] = 29,
            ["not-classified-here"] = 1280,
            ["slot-type-mismatch"] = 8332,
            ["merge-no-common-type"] = 1356,
            // row-operator mismatched governed scalars (#789 P4).
            ["mismatched-scalar-equality"] = 945,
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

    private const int ExpectedTotalCells = 13056;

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
    internal const string NewTotalsWithheld =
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
    /// all 256 pairs and the routes listed below. The other statement
    /// positions are dropped rather than crossed: at 256 pairs each they would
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
    /// <c>==</c> answers through verify-row cast equality, and a proof's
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
        // declaration, decides. That is the half of #835 left open, and its
        // population is exactly this.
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

    /// <summary>
    /// Every name spelled by a construction. The binder reads the emitter's
    /// own compile-time-constructor table, so <c>Bytes.FromHex(…)</c>,
    /// <c>Zone.Utc</c> and <c>CalendarDuration.Months(n)</c> all resolve and
    /// the slot rule answers for them, with no <c>slot-value-untypeable</c>
    /// carve-out. This theory is what says so — each one's literal feed
    /// must classify exactly like its call feed.
    /// </summary>
    public static TheoryData<string, string, string> ConstructionSpelledCells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var left in OperandTypeGrid.Names.Where(n => !BareLiteralNames.Contains(n)))
        foreach (var right in OperandTypeGrid.Names)
            data.Add("callee-return", left, right);
        return data;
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

    private static readonly Decline BoundFallback = new(
        "typed only by the bound reading, after the declared reading declines (#1136)",
        nameof(EntryFieldRuleGridTests));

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
        // The kinds below reach the owner only through the bound-type fallback
        // of `BaseTypeOf` (#1136), which types an operand the declared reading
        // cannot. The fallback is one route whatever the kind, and the entry
        // field grid crosses it, with a conditional receiver among its
        // receivers, against every rule that reads the base.
        ["Block"] = BoundFallback,
        ["ExprStatement"] = BoundFallback,
        ["IfExpr"] = BoundFallback,
        ["IndexExpr"] = BoundFallback,
        ["LambdaExpr"] = BoundFallback,
        ["ListExpr"] = BoundFallback,
        ["MatchExpr"] = BoundFallback,
        ["RoundedExpr"] = BoundFallback,
        ["SomeExpr"] = BoundFallback,
        ["TableExpr"] = BoundFallback,
        ["WithExpr"] = BoundFallback,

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
        ["ListExpr"] = new("a value whose own known element conflict is checked; it is not a "
            + "scalar landing position", CoveredBy: null),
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

        // A union's own transitions block (#744), walked by the same member
        // walk as a shape's. Its host has no fields, so no arrow writes a
        // `with` update and the block holds no scalar landing site.
        ["UnionDecl"] = new("a union's own transitions block, whose arrows update no field because "
            + "the union declares none; the `transition-update` position crosses the walk on a shape",
            CoveredBy: null),

        // A byte string's member declares its argument slot in the table that
        // owns the member rather than in a signature, so the pair under test is
        // not a declared one this grid can cross.
        ["MemberAccessExpr"] = new("the receiver of a byte string's member call, whose argument "
            + "slot the member table states rather than a declaration",
            nameof(BytesReceiverGridTests)),

        // An `Option` payload one layer down (#1147): a `Some` of a constant
        // and a `with` update are slots of an `Option` type, which this
        // scalar grid does not cross.
        ["SomeExpr"] = new("a `Some` of a constant at an `Option` slot, judged by its payload",
            nameof(OptionTypingGridTests)),
        ["WithExpr"] = new("a `with` update of an aggregate's field", nameof(OptionTypingGridTests)),

        // A constant `map` callback (#1075): the callback's body takes the
        // element of the list the call fills, a slot one layer down from
        // the scalar positions this grid crosses.
        ["LambdaExpr"] = new("the callback of a constant `map` call, judged by its body at the list's element",
            nameof(ValueSlotTypingE2ETests)),
        // A bare `None` is a result a callback gives: it names the body as one
        // the slot types (IsTargetTypedBody) so the body lands at the list's
        // `Option` element; the `None` itself carries no scalar to cross.
        ["NoneExpr"] = new("a `None` result of a `map` callback, which routes the body to the list's `Option` element",
            nameof(ValueSlotTypingE2ETests)),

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
        ["RoundedExpr"] = new("a computed value; a rounded division's `/` is on this grid's operator axis",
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
        // The slot owner routes a value that branches through the binder's
        // result-flow walk (`Binding/ResultFlow`), so the kinds that walk
        // dispatches on are the owner's sites too: an `if` branch is a slot
        // position because the walk hands each branch to the owner.
        var resultFlow = typeof(SemanticAnalyzer).Assembly
            .GetType("Trulic.Compiler.Analysis.Binding.ResultFlow")
            ?? throw new InvalidOperationException("ResultFlow not found.");
        var leaves = resultFlow.GetMethod("Leaves", BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("ResultFlow.Leaves not found.");
        dispatched.UnionWith(IlProbe.DispatchedAstTypeNamesFrom(leaves, resultFlow));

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
              + "        with { F: n / 2 }\n    }\n\n    Back {\n      B => A\n    }\n\n"
              + "    verify \"the update lands\" {\n      Go(Doc.Only, 4) is { Status: DocStatus.B }\n"
              + "    }\n  }\n\n"
            : "")
        + "  example Only {\n    Status: DocStatus.A\n"
        + $"    F: {(half == "example-value" ? "Rate() / 2" : "1")}\n  }}\n}}\n";

    /// <summary>
    /// The claim TIER the position axis reaches, read from the slot owner's own
    /// <c>Surface</c> enum.
    /// <para>
    /// <c>Forall</c> is only PARTLY covered, and the split is stated rather than
    /// rounded up: <c>NumericNarrowingAnalyzer.CheckRowInputs</c> sets it for a
    /// claim's <c>where</c> filter — which <c>where-clause</c> crosses — and
    /// also for every forall assertion ROW, which no position here crosses,
    /// because both row positions build <c>verify</c> blocks without
    /// <c>forall</c>. That is declined, not covered. A sampled claim is
    /// evaluated, not compiled, so this classifier — which stops at Roslyn —
    /// cannot see the sampler's side either.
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
            ["Forall"] = "PARTLY — the `where-clause` position crosses a forall claim's `where` filter. "
                + "The same surface is set for a forall assertion ROW, which no position here "
                + "crosses: both row positions build `verify` blocks. That half is #853's, which "
                + "crosses this route axis at the ENCODER tier; this grid is the analysis/Roslyn "
                + "tier and neither covers the other. It is cited by NUMBER until its grid exists, "
                + "because CitationIntegrityTests.EveryCitedTestTypeExists resolves a named test "
                + "type against what the assembly compiles. A claim Z3 refuses is sampled, not "
                + "compiled, so the sampler's cells belong to the verification tier.",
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

        var orphans = HostSlotAccepts
            .Concat(HostExplicitOnly).Concat(MergeAlsoAccepts).Concat(ZoneInventingPairs)
            .Concat(LiteralAtASlot.Keys)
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
              verify "twice is at or above n" forall (n: Integer) where Twice(n / 1) >= n {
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
    // The operator cells measured here and nowhere else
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
    /// It has widened twice, and this list is what made each move visible:
    /// #793 added the three civil names, every cell over them left this file
    /// for <c>TemporalArithmeticGridTests</c>' operand axis, and <c>Uuid</c> is
    /// what remains — the one name with a string-literal spelling that no
    /// temporal rule governs. #798 added <c>CalendarDuration</c>, which has no
    /// literal spelling at all, so it never joined the civil axis and only the
    /// RIGHT operand ranges over it.
    /// </para>
    /// </summary>
    private static readonly string[] TemporalArithmeticOperands =
        ["CalendarDuration", "Date", "DateTime", "Duration", "Instant", "Time"];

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
    /// typing and the cell says that too. The table is
    /// <see cref="OperandTypeGrid.GuardableDivisorsByTheLanguage"/>, written
    /// down in the test layer, so this file supplies one side of
    /// <see cref="AZeroGuard_IsWritableOverExactlyTheseDivisors"/> and the
    /// pipeline the other — and the temporal grid reads the same one name.
    /// </summary>
    private static readonly string[] GuardableDivisors =
        OperandTypeGrid.GuardableDivisorsByTheLanguage
            .OrderBy(n => n, StringComparer.Ordinal).ToArray();

    /// <summary>
    /// One operator cell's module. The divisor is guarded for <c>/</c> and only
    /// there: unguarded, the language's own zero rule (§4.8.3) answers before
    /// the operand pair is typed and all sixty <c>/</c> cells collapse onto it,
    /// leaving the pair question this axis exists to ask unmeasured.
    /// <see cref="TheZeroGuard_AnswersBeforeThePairIsTyped"/> holds both halves
    /// of that, so the guard cannot quietly stop being the reason.
    /// <para>
    /// The guard is a BODY guard rather than a <c>check … rejects</c>
    /// precondition, so the cell declares no rejection contract. Since #859 a
    /// declared contract owes a <c>verify</c> row producing it, and over a
    /// divisor with no zero — eleven of the fifteen names on this axis — no
    /// such row can be written: the row's <c>0</c> is refused by the divisor's
    /// own slot (TRULIC2115) before the pair is ever typed. A body guard
    /// satisfies §4.8.3 just as well and asks for no error channel, so these
    /// cells go on measuring the pair rather than the obligation.
    /// </para>
    /// </summary>
    private static string OperatorCell(string left, string op, string right, bool guarded) =>
        "module Test.CivilOperator\n\n"
        + $"pure Op(a: {left}, b: {right}): Boolean\n"
        + "  verify \"the shape of the signature, not its values\" {\n"
        + $"    ({OperandTypeGrid.Sample(left)}, {OperandTypeGrid.Sample(right)}) == true\n"
        + "  }\n"
        + (guarded
            ? $"{{\n  if (b != 0) {{\n    let r = a {op} b;\n    return r == r;\n  }}\n  return true;\n}}\n"
            : $"{{\n  let r = a {op} b;\n  return r == r;\n}}\n");

    /// <summary>
    /// What an operator over a CIVIL left operand does, as a rule. Every cell
    /// is a refusal in Trulic vocabulary, each naming the section that
    /// mandates it: a temporal right operand is the temporal rule's, adding a
    /// <c>String</c> is the rendering rule's, and everything else is the
    /// scalar table's (#882) — <c>Uuid &lt; Uuid</c> included, which the host
    /// accepted into an ordering the language never defined.
    /// <para>
    /// Pinned as the exact rendered outcome rather than as the ABSENCE of a
    /// code, so a cell that starts being ACCEPTED is what this net bites on.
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
        if (op == "+" && right == "String")
        {
            return ($"rejected [{DiagnosticCodes.ImplicitRendering}]",
                new Spec("3.1.2", "adding to a String would render the left operand implicitly"));
        }
        return ($"rejected [{DiagnosticCodes.UndefinedScalarArithmetic}]",
            new Spec("3.1", "a civil name is not a quantity and has no order, so the scalar "
                + "table defines no operator over it"));
    }

    [Theory]
    [MemberData(nameof(CivilOperatorCells))]
    public void AnOperatorOverACivilScalar_LandsWhereThisTableSays(
        string left, string op, string right)
    {
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", OperatorCell(left, op, right,
                guarded: op == "/" && GuardableDivisors.Contains(right, StringComparer.Ordinal)))]);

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
        if (render == $"rejected [{DiagnosticCodes.UndefinedScalarArithmetic}]")
            return "scalar-refusal";
        if (render.StartsWith("invariant-violation", StringComparison.Ordinal)) return "host-refusal";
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
    /// change, and to 1,248 when #798 put <c>CalendarDuration</c> on its
    /// operand axis. The eight cells this table gained in that change —
    /// <c>Uuid</c> against a calendar span, one per operator — are
    /// <c>temporal-refusal</c> rather than the host answers they would have
    /// been, because the refusal recognises the RIGHT operand.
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
            // Every cell but the temporal and rendering ones, #882: the four
            // that were clean (`Uuid` ordered against itself, an ordering the
            // host defined and the language never did), the ten `/` cells the
            // host refused at its `decimal` conversion, and the sixty-five it
            // refused at the operator lookup.
            ["scalar-refusal"] = 79,
            ["implicit-rendering"] = 1,
            ["temporal-refusal"] = 48,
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

    private const int ExpectedOperatorCells = 128;

    /// <summary>
    /// The claim the guarded divisor rests on, measured from both sides: the
    /// zero rule answers an UNGUARDED <c>/</c> beside the pair's own refusal,
    /// and guarding is what lets the pair answer alone. Without this the
    /// fixture could quietly stop guarding and every <c>/</c> cell over a
    /// guardable divisor would carry a second code no table here names.
    /// </summary>
    [Fact]
    public void TheZeroGuard_AnswersBeforeThePairIsTyped()
    {
        var unguarded = InvariantClassifier.ClassifySources(
            [("Cell.trulic", OperatorCell("Uuid", "/", "Integer", guarded: false))]);

        Assert.True(
            unguarded.Render().Contains(DiagnosticCodes.DivisionByZeroNotGuarded, StringComparison.Ordinal),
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
                + $"    ({OperandTypeGrid.Sample(name)}) == true\n"
                + "    (0) rejects MathError.DivideByZero\n  }\n"
                + "{\n  return true;\n}\n";
            return InvariantClassifier.ClassifySources([("Cell.trulic", source)]).Render() == "clean";
        }).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        Assert.Equal(GuardableDivisors, writable);
    }

    /// <summary>
    /// Unary negation is the operator axis's one-operand end, and it falls the
    /// same way at every civil name: a civil name is not a quantity and has no
    /// sign to flip (#882). The host agreed (CS0023), which is why the refusal
    /// is pinned in Trulic vocabulary rather than left to it.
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

        var expected = $"rejected [{DiagnosticCodes.UndefinedScalarArithmetic}]";
        Assert.True(
            string.Equals(expected, outcome.Render(), StringComparison.Ordinal),
            $"`-{type}` is '{outcome.Render()}' but the table says '{expected}'. "
            + "ScalarArithmeticGridTests crosses negation over every non-temporal name; a "
            + "civil name that became temporal belongs on TemporalArithmeticGridTests' axis "
            + "instead.\n" + outcome.Detail);
    }

    public static TheoryData<string> CivilNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in CivilScalars()) data.Add(name);
        return data;
    }
}
