using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
/// text, and this grid has 5,175 cells.
/// </para>
/// <para>
/// The oracle is a RULE rather than an enumeration, and the convention that
/// makes that acceptable is written down in <c>AGENTS.md</c>: <c>clean</c> is
/// the fallthrough, every rule carries its issue number as DATA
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
/// This class records what <c>main</c> does; it changes nothing. Two thirds of
/// the grid is an <c>invariant-violation</c>: at <c>6a5315b</c> a scalar slot
/// asks NO compatibility question, so 202 of 225 name pairs reach the host
/// compiler rather than a Trulic refusal. That is the shape the plan's later
/// PRs exist to flip, and every flip fails a cell here rather than passing
/// unnoticed.
/// </para>
/// </summary>
public class OperandTypeGridTests
{
    // ---------------------------------------------------------------------
    // Why a cell is what it is, carried as data
    // ---------------------------------------------------------------------

    /// <summary>
    /// The identifier a rule resolves to. <c>#NNN</c> is a tracked defect;
    /// <c>SS…</c> is the language behaving as the reference specifies. Held as
    /// DATA rather than in a comment so
    /// <see cref="EveryNonCleanCell_ResolvesToANamedIssue"/> can fail when a
    /// rule stops naming one.
    /// </summary>
    private sealed record Reason(string Id, string What);

    private static readonly Reason MissingSlotRule = new(
        "#835",
        "a scalar slot asks no compatibility question, so an unaccepted pair reaches the host");

    private static readonly Reason GenericEqualitySite = new(
        "#789", "the row's `==` lowers through one generic equality");

    private static readonly Reason LiteralTextRule = new(
        "SS3.6",
        "a bare literal target-types, and the text rule refuses one that would denote a value nobody wrote");

    private static readonly Reason InventedZone = new(
        "#835",
        "host-accepted through a conversion that reads TimeZoneInfo.Local, so the value carries a zone the author never wrote");

    private static readonly Reason UnnamedResultType = new(
        "#835",
        "host-accepted into a result type the language never named, so no Trulic rule governs what the value denotes");

    /// <summary>
    /// Why the pipeline answered <c>clean</c>. The word is three states at
    /// <c>6a5315b</c> — checked and passed, unchecked but host-accepted, and
    /// not compiled here at all — and a cell that cannot tell them apart cannot
    /// report the day one becomes another. The sharpest case is
    /// <c>where-clause</c>: its 675 cells include 202 mismatched pairs per
    /// feed, and pinning them as bare <c>clean</c> would read as "accepted".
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
    /// target-types against the slot (SS3.6), so its text is read as the slot's
    /// scalar rather than as its own.
    /// <para>
    /// <c>String -&gt; Date</c>, <c>-&gt; Time</c> and <c>-&gt; Uuid</c> accept
    /// a text that names no such value, and that is deliberate:
    /// <see cref="ScalarLiteralTextRules.Check"/> refuses only where accepting
    /// would produce a value nobody wrote, and leaves those three to the host's
    /// parse. The three temporal texts beside them are refused, which is what
    /// makes the asymmetry visible rather than assumed.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, string> LiteralAtASlot = new(StringComparer.Ordinal)
    {
        ["Int64|Int32"] = "clean",
        ["Integer|Int32"] = "clean",
        ["String|Date"] = "clean",
        ["String|Time"] = "clean",
        ["String|Uuid"] = "clean",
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
    /// answer through the element-wise rule (SS3.5) and stay clean.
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

    public static TheoryData<string, string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var position in OperandTypeGrid.Positions)
        foreach (var feed in OperandTypeGrid.FeedsFor(position))
        foreach (var left in OperandTypeGrid.Names)
        foreach (var right in OperandTypeGrid.Names)
            data.Add(position, feed, left, right);
        return data;
    }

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
    /// <c>clean</c> is the FALLTHROUGH of each rule, per AGENTS.md — the tables
    /// name what the rule refuses, and a pair no table names is accepted.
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
                ? Clean("literal-target-typed", Because.LiteralTargetTyped)
                : Breaks("invariant-violation CS0030", "equality-literal-cast", GenericEqualitySite);
        }

        if (position == "branch-merge")
        {
            if (SlotAccepts.Contains(pair) || MergeAlsoAccepts.Contains(pair))
                return AcceptedAt(pair);
            return Breaks("invariant-violation CS0173", "merge-common-type", MissingSlotRule);
        }

        if (literal && LiteralAtASlot.TryGetValue(pair, out var targetTyped))
        {
            return targetTyped == "clean"
                ? Clean("literal-target-typed", Because.LiteralTargetTyped)
                : Breaks(targetTyped, LiteralTextFamily(targetTyped), LiteralTextRule);
        }
        if (SlotAccepts.Contains(pair))
            return AcceptedAt(pair);

        return position switch
        {
            "callee-return" or "body-let" => HostExplicitOnly.Contains(pair)
                ? Breaks("invariant-violation CS0266", "slot-assignment-explicit-only", MissingSlotRule)
                : Breaks("invariant-violation CS0029", "slot-assignment", MissingSlotRule),
            "callee-argument" or "verify-row-slot" =>
                Breaks("invariant-violation CS1503", "slot-argument", MissingSlotRule),
            _ => throw new ArgumentOutOfRangeException(nameof(position), position, "No slot code"),
        };
    }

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
    /// oracle acceptable in place of 3,683 enumerated lines (AGENTS.md).
    /// </summary>
    [Fact]
    public void EveryNonCleanCell_ResolvesToANamedIssue()
    {
        var unexplained = new List<string>();
        var defectsWithoutAnIssue = new List<string>();

        foreach (var (position, feed, left, right) in EveryCell())
        {
            var p = Predict(position, feed, left, right);
            var needsReason = p.Expectation != "clean" || p.Because == Because.HostInventedAZone;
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
                && !id.StartsWith('#'))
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
    /// Every clean cell says which of the three things <c>clean</c> means. The
    /// word alone cannot distinguish a pair the language checked from one it
    /// never asked about, and #835 turns the second into the first.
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
    /// The exact size of every family. AGENTS.md asks a derived grid to assert
    /// the full mapping and exact counts; with <c>clean</c> as the fallthrough
    /// these counts are what stops a rule from quietly absorbing a new break. A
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
            ["accepted"] = 754,
            ["accepted-inventing-a-zone"] = 22,
            ["literal-target-typed"] = 41,
            ["not-classified-here"] = 675,
            ["slot-assignment"] = 1564,
            ["slot-assignment-explicit-only"] = 36,
            ["slot-argument"] = 1196,
            ["merge-common-type"] = 784,
            ["equality-bytes-result"] = 26,
            ["equality-bytes-result-string-expectation"] = 2,
            ["equality-literal-cast"] = 60,
            ["literal-text-" + DiagnosticCodes.InstantLiteralWithoutOffset] = 5,
            ["literal-text-" + DiagnosticCodes.ZonedDateTimeLiteral] = 5,
            ["literal-text-" + DiagnosticCodes.DurationLiteralNotADuration] = 5,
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
            .Select(x => $"{x.Family}: expected {x.Want}, got {x.Got}")
            .ToList();

        Assert.True(drift.Count == 0,
            "The per-family counts moved:\n  " + string.Join("\n  ", drift)
            + "\nA family that grew absorbed a cell that used to be somewhere else. Move the "
            + "rule and the count together, with the issue that explains the move.");
        Assert.Equal(5175, actual.Values.Sum());
    }

    // ---------------------------------------------------------------------
    // The properties the grid states about itself, measured against the
    // pipeline. Stating them over `Predict` alone would compare a derivation
    // with itself and could not fail (AGENTS.md: "derive one side, not both").
    // ---------------------------------------------------------------------

    /// <summary>
    /// The ROUTE property (#836). A value's route to a position must not change
    /// what the position says about it: a parameter, a <c>let</c> and a call
    /// result must CLASSIFY identically.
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
    /// all 225 pairs and all three statement routes. The other three
    /// statement positions are dropped rather than crossed: at 225 pairs each
    /// they would triple this class's cost for a claim the main theory already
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
        string[] routes = ["parameter", "let", "call"];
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
    /// The POSITION property. The four positions that declare a slot — a
    /// return, an annotated <c>let</c>, a call argument and a verify row's
    /// input — must give one pair one status. They differ only in the host code
    /// their emitted shape draws, so the STATUS is compared and the code is not.
    /// <para>
    /// Measured, for the reason given on
    /// <see cref="EveryValueRoute_ClassifiesAPairTheSameWay"/>. The sub-cube is
    /// the <c>call</c> feed, the one route all four admit: ranging over
    /// <c>OperandTypeGrid.Feeds</c> instead would name feed/position pairs
    /// <c>FeedsFor</c> never generates, and a combination the grid does not
    /// build cannot measure anything.
    /// </para>
    /// <para>
    /// The three positions left out each diverge for a reason this file names:
    /// a branch merge is typed by the host rather than by a slot, the row's
    /// <c>==</c> answers through one generic equality (#789), and a proof's
    /// <c>where</c> filter is not compiled here.
    /// </para>
    /// </summary>
    [Fact]
    public void EverySlotPosition_ClassifiesAPairTheSameWay()
    {
        string[] slots = ["callee-return", "body-let", "callee-argument", "verify-row-slot"];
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
    /// The two pairs whose acceptance invents a zone are exactly
    /// <see cref="ZoneInventingPairs"/>, and each is genuinely accepted where it
    /// is annotated. A third such conversion added to the host mapping, or one
    /// of these ceasing to be accepted, fails here rather than sitting inside
    /// the accepted family.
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

        var annotatedPositions = new[]
            { "branch-merge", "callee-argument", "callee-return", "body-let", "verify-row-slot" }
            .OrderBy(p => p, StringComparer.Ordinal).ToList();
        Assert.Equal(
            annotatedPositions,
            annotated.Select(x => x.c.Position).Distinct(StringComparer.Ordinal)
                .OrderBy(p => p, StringComparer.Ordinal).ToList());

        // `Instant|DateTime` is accepted only by the merge's common-type rule;
        // `DateTime|Instant` is accepted at every slot as well.
        Assert.Equal(
            new[] { "branch-merge" }.ToList(),
            annotated.Where(x => x.c.Left == "Instant")
                .Select(x => x.c.Position).Distinct(StringComparer.Ordinal).ToList());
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
    /// everywhere, and crossing all seven positions would cost 1,890
    /// classifications for a claim about the SPELLING. Named here rather than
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
    /// from the axis fails this gate instead of silently removing ~900 cells.
    /// </summary>
    private static readonly Dictionary<string, string[]> FeedsCovering =
        new(StringComparer.Ordinal)
        {
            ["LiteralExpr"] = ["literal"],
            ["IdentifierExpr"] = ["parameter", "let"],
            ["CallExpr"] = ["call"],
        };

    /// <summary>Each decline names the grid that crosses the kind instead.</summary>
    private static readonly Dictionary<string, string> FeedDeclines = new(StringComparer.Ordinal)
    {
        ["BinaryExpr"] = "computed — the operator axis is TemporalArithmeticGridTests'",
        ["UnaryExpr"] = "computed — the operator axis is TemporalArithmeticGridTests'",
        ["MemberAccessExpr"] = "an aggregate hop — AliasVisibilityGridTests' route axis",
        ["ConstructExpr"] = "an aggregate hop — AliasVisibilityGridTests' route axis",
        ["QualifiedIdentifierExpr"] = "an import spelling — QualifierDepthGridTests' axis",
    };

    /// <summary>
    /// The FEED axis is closed against <see cref="ExpressionTypes"/>, the one
    /// owner of "what type is this expression". The node kinds it dispatches on
    /// are read TRANSITIVELY out of the IL reachable from
    /// <c>ResolveDeclaredType</c> — matching the sibling gate
    /// <c>BindingWalkConvergenceTests</c>, and for the same reason: reading the
    /// entry's own IL alone reports a kind added inside a helper as covered and
    /// trips the stale assert when a neutral refactor extracts a <c>case</c>.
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
        };

    /// <summary>Each decline names what crosses the kind instead.</summary>
    private static readonly Dictionary<string, string> PositionDeclines = new(StringComparer.Ordinal)
    {
        ["MatchExpr"] = "a pattern slot — LiteralPatternTypingGridTests' axis",
        ["TableExpr"] = "a pattern slot — LiteralPatternTypingGridTests' axis",
        ["ConstructExpr"] = "a construction field — an aggregate slot, not a scalar one",
        ["ProjectionDecl"] = "a projection's init block — an aggregate slot",
        ["ShapeDecl"] = "an `example` value — an aggregate slot",
        ["EntityDecl"] = "an `example` value — an aggregate slot",
        ["FunctionDecl"] = "a declaration, not a slot",
        ["IdentifierExpr"] = "a name, not a slot",
        ["QualifiedIdentifierExpr"] = "a name, not a slot",
        ["TypeAliasDecl"] = "a declaration, not a slot",
        ["ExprStatement"] = "statement scaffolding, not a slot",
        ["IfStatement"] = "statement scaffolding, not a slot",
        ["Block"] = "statement scaffolding, not a slot",
        ["BinaryExpr"] = "computed — the operator axis is TemporalArithmeticGridTests'",
        ["UnaryExpr"] = "computed — the operator axis is TemporalArithmeticGridTests'",
        ["LiteralExpr"] = "a value, not a slot",
        ["RoundedDivisionExpr"] = "computed — the operator axis is TemporalArithmeticGridTests'",
    };

    /// <summary>
    /// The POSITION axis is closed against <c>NumericNarrowingAnalyzer</c> —
    /// the analyzer that asks "does this value fit this declared slot", which is
    /// the question these cells ask. The AST node kinds its site walks dispatch
    /// on are read out of the IL of every method it declares, INCLUDING the
    /// compiler-generated nested types: its pattern-site walk selects sites with
    /// <c>static n =&gt; n is MatchExpr or TableExpr</c>, whose body lives in a
    /// display class that <c>GetMethods(DeclaredOnly)</c> never returns.
    /// </summary>
    [Fact]
    public void EverySiteTheSlotOwnerWalks_IsCoveredByAPosition()
    {
        var analyzer = typeof(SemanticAnalyzer).Assembly
            .GetType("Trulic.Compiler.Analysis.NumericNarrowingAnalyzer")
            ?? throw new InvalidOperationException("NumericNarrowingAnalyzer not found.");

        var dispatched = IlProbe.DispatchedAstTypeNamesDeep(analyzer);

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
                + "The same surface is set for a proof assertion ROW, and no position crosses "
                + "one: both row positions build `verify` blocks. Declined here.",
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
    /// the reference's own example (SS4.8.4). Without this the position would be
    /// a vacuous axis value whose 675 clean cells assert nothing.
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
    /// The two names the temporal refusal recognises, written down so the
    /// civil axis below does not read the same predicate it is measuring — an
    /// axis derived from <see cref="ExpressionTypes.IsTemporalBase"/> would
    /// shrink itself the moment that predicate widened, and the cells would
    /// leave silently instead of failing.
    /// <see cref="TheTemporalRefusal_RecognisesExactlyTheseTwoNames"/> holds the
    /// two sides together.
    /// </summary>
    private static readonly string[] TemporalArithmeticOperands = ["Duration", "Instant"];

    /// <summary>
    /// The written-down side above, against the owner. Widening the refusal
    /// fails here, naming what to do: move those cells onto
    /// <c>TemporalArithmeticGridTests</c>' operand axis, which can state what
    /// each one denotes.
    /// </summary>
    [Fact]
    public void TheTemporalRefusal_RecognisesExactlyTheseTwoNames()
    {
        var recognised = OperandTypeGrid.Names
            .Where(ExpressionTypes.IsTemporalBase)
            .OrderBy(n => n, StringComparer.Ordinal).ToList();

        Assert.Equal(TemporalArithmeticOperands, recognised);
    }

    private static readonly string[] OperatorAxis = ["+", "-", "*", "<", "<=", ">", ">="];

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
    /// operand is <c>Instant</c> or <c>Duration</c>.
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
                new Reason("SS3.7", "the temporal refusal recognises the right operand"));
        }
        if (op == "+" && right == "String")
        {
            return ($"rejected [{DiagnosticCodes.ImplicitRendering}]",
                new Reason("SS3.7", "adding to a String would render the left operand implicitly"));
        }
        if (left == right && op is "<" or "<=" or ">" or ">=")
            return ("clean", null);
        // The host's `TimeOnly - TimeOnly` and `DateTimeOffset - DateTimeOffset`
        // both yield a TimeSpan, so the subtraction succeeds into a type the
        // language never named and no Trulic rule governs.
        if (left == right && op == "-" && left is "Time" or "DateTime")
            return ("clean", UnnamedResultType);

        return ("invariant-violation [CS0019]",
            new Reason("#835", "no Trulic rule refuses the pair, so the host names it"));
    }

    [Theory]
    [MemberData(nameof(CivilOperatorCells))]
    public void AnOperatorOverACivilScalar_LandsWhereThisTableSays(
        string left, string op, string right)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", $$"""
            module Test.CivilOperator

            pure Op(a: {{left}}, b: {{right}}): Boolean
              verify "the shape of the signature, not its values" {
                ({{OperandTypeGrid.Sample(left)}}, {{OperandTypeGrid.Sample(right)}}) == true
              }
            {
              let r = a {{op}} b;
              return r == r;
            }
            """)]);

        var (expected, _) = ExpectedOperatorOutcome(left, op, right);
        Assert.True(string.Equals(expected, outcome.Render(), StringComparison.Ordinal),
            $"`{left} {op} {right}` is '{outcome.Render()}' but the table says '{expected}'.\n"
            + "A cell that legitimately moved moves in ExpectedOperatorOutcome with the reason "
            + "that explains it. An operator that starts being ACCEPTED is the case this pin "
            + "exists for — the absence assertion it replaced could not see one.\n"
            + outcome.Detail);
    }

    /// <summary>
    /// The operator table's own shape: exactly these families, at these sizes.
    /// Two of the clean cells hand back a host type the language never named,
    /// and they are separated from the sixteen that are legitimately clean.
    /// </summary>
    [Fact]
    public void TheOperatorTable_HasExactlyTheseCounts()
    {
        var cells = (from left in CivilScalars()
                     from right in OperandTypeGrid.Names
                     from op in OperatorAxis
                     select ExpectedOperatorOutcome(left, op, right)).ToList();

        Assert.Equal(420, cells.Count);
        Assert.Equal(56, cells.Count(c => c.Render.Contains(DiagnosticCodes.UndefinedTemporalArithmetic, StringComparison.Ordinal)));
        Assert.Equal(4, cells.Count(c => c.Render.Contains(DiagnosticCodes.ImplicitRendering, StringComparison.Ordinal)));
        Assert.Equal(16, cells.Count(c => c.Render == "clean" && c.Reason is null));
        Assert.Equal(2, cells.Count(c => c.Render == "clean" && c.Reason == UnnamedResultType));
        Assert.Equal(342, cells.Count(c => c.Render == "invariant-violation [CS0019]"));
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
