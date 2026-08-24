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
/// text, and this grid has 4,950 cells.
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
    // What a slot accepts. One side of every comparison below; the pipeline
    // supplies the other.
    // ---------------------------------------------------------------------

    /// <summary>
    /// The name pairs a scalar slot accepts BY VALUE. Everything else reaches
    /// the host compiler — the missing question, which the plan tracks as #835
    /// (return position) and #836 (callee return).
    /// <para>
    /// <c>DateTime -&gt; Instant</c> is accepted, and it is the one cell here
    /// that carries a zone the author never wrote: the host defines an implicit
    /// <c>DateTime</c>-to-<c>DateTimeOffset</c> conversion that reads the
    /// machine's local zone. <c>Instant -&gt; DateTime</c> is NOT accepted at a
    /// slot; it is accepted at a branch merge alone
    /// (<see cref="MergeAlsoAccepts"/>), which is the host's common-type rule
    /// rather than a rule this language states.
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
    /// The row's <c>==</c> refuses only a <c>Bytes</c> expectation of some
    /// OTHER type. Every other pair passes, because the row lowers through one
    /// generic equality — the equality site the plan tracks as #789,
    /// post-launch and deliberately not fixed here. Two <c>Bytes</c> answer
    /// through the element-wise rule (SS3.5) and stay clean.
    /// </summary>
    private static readonly HashSet<string> EqualityRefusesBytes = new(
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

    [Theory]
    [MemberData(nameof(Cells))]
    public void Cell_MatchesItsExpectedClassification(
        string position, string feed, string left, string right)
    {
        var expected = Expected(position, feed, left, right);
        var outcome = InvariantClassifier.ClassifySources(
            OperandTypeGrid.Build(position, left, right, feed));

        var parts = expected.Split(' ');
        Assert.True(outcome.Status == parts[0],
            $"Cell '{position}|{feed}|{left}|{right}' is '{outcome.Render()}' but expected "
            + $"'{expected}'.\nA cell that legitimately changed moves in the table that "
            + "predicts it, with the issue that explains the move — never by widening the "
            + "assertion.\n" + outcome.Detail);

        // The complete code MULTISET. A cell that gains an extra code, or the
        // same code twice, keeps its status and still says something new.
        var expectedCodes = parts.Skip(1).OrderBy(c => c, StringComparer.Ordinal).ToList();
        var actualCodes = outcome.DiagnosticCodes.OrderBy(c => c, StringComparer.Ordinal).ToList();
        Assert.True(expectedCodes.SequenceEqual(actualCodes, StringComparer.Ordinal),
            $"Cell '{position}|{feed}|{left}|{right}' produced [{string.Join(", ", actualCodes)}] "
            + $"but expected [{string.Join(", ", expectedCodes)}].\n{outcome.Detail}");
    }

    /// <summary>
    /// What the cell must be. Four rules, in order: the proof filter asks
    /// nothing; the row's <c>==</c> answers through one generic equality; a
    /// branch merge is typed by the host's common-type rule; and a declared
    /// slot accepts <see cref="SlotAccepts"/> and hands everything else to the
    /// host.
    /// </summary>
    private static string Expected(string position, string feed, string left, string right)
    {
        var pair = $"{left}|{right}";
        var literal = feed == "literal" && BareLiteralNames.Contains(left);

        if (position == "where-clause")
            return "clean";

        if (position == "row-operator")
        {
            if (EqualityRefusesBytes.Contains(pair))
            {
                // A String expectation adds a generic-inference failure of its
                // own, which is a second thing the cell says.
                return left == "String"
                    ? "invariant-violation CS0411 CS1503"
                    : "invariant-violation CS1503";
            }
            if (!literal)
                return "clean";
            if (LiteralAtASlot.TryGetValue(pair, out var refusal) && refusal != "clean")
                return refusal;
            return EqualityAcceptsLiteral.Contains(pair) ? "clean" : "invariant-violation CS0030";
        }

        if (position == "branch-merge")
        {
            return SlotAccepts.Contains(pair) || MergeAlsoAccepts.Contains(pair)
                ? "clean" : "invariant-violation CS0173";
        }

        if (literal && LiteralAtASlot.TryGetValue(pair, out var targetTyped))
            return targetTyped;
        if (SlotAccepts.Contains(pair))
            return "clean";
        return "invariant-violation " + SlotViolationCode(position, pair);
    }

    /// <summary>
    /// How the host names an unaccepted slot pair. The code is a property of
    /// the POSITION's emitted shape — an assignment, an argument, a conditional
    /// — not of the pair.
    /// </summary>
    private static string SlotViolationCode(string position, string pair) => position switch
    {
        "callee-return" or "body-let" => HostExplicitOnly.Contains(pair) ? "CS0266" : "CS0029",
        "callee-argument" or "verify-row-slot" => "CS1503",
        _ => throw new ArgumentOutOfRangeException(nameof(position), position, "No slot code"),
    };

    // ---------------------------------------------------------------------
    // The properties the grid states about itself
    // ---------------------------------------------------------------------

    /// <summary>
    /// The ROUTE property (#836). A value's route to a position must not change
    /// what the position says about it: a parameter, a <c>let</c> and a call
    /// result predict identically at every position that admits all three, and
    /// <see cref="Cell_MatchesItsExpectedClassification"/> ties each prediction
    /// to a measurement.
    /// <para>
    /// A route that starts answering differently is the defect #836 records —
    /// three routes hand-listed and a fourth missing — arriving as a failure
    /// rather than as a gap nobody wrote down. The <c>literal</c> route is
    /// deliberately outside this claim: a bare literal target-types, which is a
    /// stated rule and not a route disagreement.
    /// </para>
    /// </summary>
    [Fact]
    public void EveryValueRoute_ClassifiesAPairTheSameWay()
    {
        var divergent = new List<string>();
        foreach (var position in OperandTypeGrid.Positions.Where(OperandTypeGrid.AdmitsStatementFeeds))
        foreach (var left in OperandTypeGrid.Names)
        foreach (var right in OperandTypeGrid.Names)
        {
            var byFeed = new[] { "parameter", "let", "call" }
                .Select(f => Expected(position, f, left, right))
                .Distinct(StringComparer.Ordinal).ToList();
            if (byFeed.Count > 1)
                divergent.Add($"{position} {left} -> {right}: {string.Join(" / ", byFeed)}");
        }

        Assert.True(divergent.Count == 0,
            "The routes to a position disagree:\n  " + string.Join("\n  ", divergent)
            + "\nA position that answers by route is the defect this axis exists to catch.");
    }

    /// <summary>
    /// The POSITION property. The four positions that declare a slot — a
    /// return, an annotated <c>let</c>, a call argument and a verify row's
    /// input — must give one pair one status. They differ only in the host code
    /// their emitted shape draws, which <see cref="SlotViolationCode"/> states.
    /// <para>
    /// The three positions left out each diverge for a reason this file names:
    /// a branch merge is typed by the host rather than by a slot, the row's
    /// <c>==</c> answers through one generic equality (#789), and a proof's
    /// <c>where</c> filter lowers to no host code at all.
    /// </para>
    /// </summary>
    [Fact]
    public void EverySlotPosition_ClassifiesAPairTheSameWay()
    {
        string[] slots = ["callee-return", "body-let", "callee-argument", "verify-row-slot"];
        var divergent = new List<string>();
        foreach (var feed in OperandTypeGrid.Feeds)
        foreach (var left in OperandTypeGrid.Names)
        foreach (var right in OperandTypeGrid.Names)
        {
            var statuses = slots
                .Select(p => Expected(p, feed, left, right).Split(' ')[0])
                .Distinct(StringComparer.Ordinal).ToList();
            if (statuses.Count > 1)
                divergent.Add($"{feed} {left} -> {right}: {string.Join(" / ", statuses)}");
        }

        Assert.True(divergent.Count == 0,
            "The slot positions disagree:\n  " + string.Join("\n  ", divergent)
            + "\nOne question asked at four sites must have one answer; a site that answers "
            + "differently is the #831 shape.");
    }

    /// <summary>
    /// A name spelled by a construction has no literal feed of its own, so its
    /// <c>literal</c> and <c>call</c> cells must coincide. Stated because
    /// <see cref="BareLiteralNames"/> is the written-down side of the literal
    /// rule, and a wrong entry there would otherwise silently widen or narrow
    /// every literal cell.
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
    /// The FEED axis is closed against <see cref="ExpressionTypes"/>, the one
    /// owner of "what type is this expression". The node kinds it dispatches on
    /// are read out of its IL; each must be a feed here or be declined in
    /// writing, naming the grid that already owns it. A kind the resolver gains
    /// fails this until one or the other happens.
    /// </summary>
    [Fact]
    public void EveryExpressionKindTheTypeOwnerResolves_IsCoveredByAFeed()
    {
        var resolver = typeof(ExpressionTypes).GetMethod(
            nameof(ExpressionTypes.ResolveDeclaredType),
            BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException("ExpressionTypes.ResolveDeclaredType not found.");

        var covered = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["LiteralExpr"] = "the `literal` feed",
            ["IdentifierExpr"] = "the `parameter` and `let` feeds",
            ["CallExpr"] = "the `call` feed",
            // Declined, each naming the grid that crosses it already.
            ["BinaryExpr"] = "computed — the operator axis is TemporalArithmeticGridTests'",
            ["UnaryExpr"] = "computed — the operator axis is TemporalArithmeticGridTests'",
            ["MemberAccessExpr"] = "an aggregate hop — AliasVisibilityGridTests' route axis",
            ["ConstructExpr"] = "an aggregate hop — AliasVisibilityGridTests' route axis",
            ["QualifiedIdentifierExpr"] = "an import spelling — QualifierDepthGridTests' axis",
        };

        var dispatched = IlProbe.DispatchedAstTypes(resolver).Select(t => t.Name).ToList();
        var uncovered = dispatched.Where(n => !covered.ContainsKey(n))
            .OrderBy(n => n, StringComparer.Ordinal).ToList();

        Assert.True(uncovered.Count == 0,
            "ExpressionTypes.ResolveDeclaredType types expression kind(s) no feed covers and "
            + "no decline names: " + string.Join(", ", uncovered)
            + ".\nCross it as a feed, or decline it here naming the grid that already does.");

        // The other direction: a decline that no longer names a kind the owner
        // reads is a stale exception, and a stale exception hides the next one.
        var stale = covered.Keys.Where(k => !dispatched.Contains(k, StringComparer.Ordinal))
            .OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.True(stale.Count == 0,
            "Feed coverage names expression kind(s) the resolver no longer reads: "
            + string.Join(", ", stale));
    }

    /// <summary>
    /// The POSITION axis is closed against <c>NumericNarrowingAnalyzer</c> —
    /// the analyzer that asks "does this value fit this declared slot", which is
    /// the question these cells ask. The AST node kinds its site walks dispatch
    /// on are read out of their IL; each maps to a position or is declined in
    /// writing.
    /// </summary>
    [Fact]
    public void EverySiteTheSlotOwnerWalks_IsCoveredByAPosition()
    {
        var analyzer = typeof(SemanticAnalyzer).Assembly
            .GetType("Trulic.Compiler.Analysis.NumericNarrowingAnalyzer")
            ?? throw new InvalidOperationException("NumericNarrowingAnalyzer not found.");

        var covered = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ReturnStatement"] = "the `callee-return` position",
            ["LetStatement"] = "the `body-let` position",
            ["CallExpr"] = "the `callee-argument` position",
            ["IfExpr"] = "the `branch-merge` position",
            // Declined. Each names what crosses it instead.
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

        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        var dispatched = analyzer.GetMethods(All)
            .SelectMany(m => IlProbe.DispatchedAstTypes(m))
            .Select(t => t.Name)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var uncovered = dispatched.Where(n => !covered.ContainsKey(n))
            .OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.True(uncovered.Count == 0,
            "The slot owner walks site kind(s) no position covers and no decline names: "
            + string.Join(", ", uncovered)
            + ".\nCross it as a position, or decline it here naming what crosses it instead.");

        var stale = covered.Keys.Where(k => !dispatched.Contains(k, StringComparer.Ordinal))
            .OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.True(stale.Count == 0,
            "Position coverage names site kind(s) the slot owner no longer walks: "
            + string.Join(", ", stale));
    }

    /// <summary>
    /// The claim TIER the position axis reaches, read from the slot owner's own
    /// <c>Surface</c> enum. <c>Conjecture</c> is uncovered and stated as such:
    /// a conjecture is sampled rather than compiled, so this classifier — which
    /// stops at Roslyn — cannot see it, and the cells that would live there
    /// belong to the verification tier.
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
            ["Proof"] = "the `where-clause` position",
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
            .Concat(HostExplicitOnly).Concat(MergeAlsoAccepts)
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
    /// a vacuous axis value whose 450 clean cells assert nothing.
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

    /// <summary>
    /// The refusal that guards temporal arithmetic recognises two names only —
    /// <see cref="ExpressionTypes.IsTemporalBase"/> answers for <c>Instant</c>
    /// and <c>Duration</c> — so an operator over the CIVIL scalars beside them
    /// draws no Trulic diagnostic and reaches the host instead. <c>Date - Date</c>
    /// is CS0019, <c>-Date</c> is CS0023.
    /// <para>
    /// This grid's positions are slots rather than operators, so these cells
    /// are not its own; the measurement is pinned here because this PR took it
    /// and nothing else re-takes it —
    /// <c>TemporalArithmeticGridTests</c> filters its operand axis to the two
    /// names the refusal knows, which is exactly why the gap is invisible
    /// there. The property is stated rather than tabulated: widening the
    /// refusal fails this, which is the point.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(CivilOperatorCells))]
    public void AnOperatorOverACivilScalar_DrawsNoTemporalRefusal(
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

        Assert.True(
            !outcome.DiagnosticCodes.Contains(DiagnosticCodes.UndefinedTemporalArithmetic),
            $"`{left} {op} {right}` now draws {DiagnosticCodes.UndefinedTemporalArithmetic}. "
            + "The temporal refusal has been widened past Instant and Duration — move these "
            + "cells onto TemporalArithmeticGridTests' operand axis, which can then state what "
            + "each one denotes.");
    }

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

    /// <summary>
    /// The civil scalars: the names with a string-literal spelling that the
    /// temporal refusal does not cover. Derived from the spelling owner, so a
    /// scalar that gains a literal form crosses every operator here at once.
    /// </summary>
    public static TheoryData<string, string, string> CivilOperatorCells()
    {
        var civil = CommonEmitter.StringLiteralScalarNames
            .Except(TemporalArithmeticOperands, StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal).ToList();

        var data = new TheoryData<string, string, string>();
        foreach (var left in civil)
        foreach (var right in civil)
        foreach (var op in new[] { "+", "-", "*", "<", "<=", ">", ">=" })
            data.Add(left, op, right);
        return data;
    }

    /// <summary>
    /// Unary negation is the operator axis's one-operand end, and it falls the
    /// same way: <c>-Date</c> reaches the host as CS0023.
    /// </summary>
    [Theory]
    [MemberData(nameof(CivilNames))]
    public void NegatingACivilScalar_DrawsNoTemporalRefusal(string type)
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
            !outcome.DiagnosticCodes.Contains(DiagnosticCodes.UndefinedTemporalArithmetic),
            $"`-{type}` now draws {DiagnosticCodes.UndefinedTemporalArithmetic}. "
            + "Move this cell onto TemporalArithmeticGridTests' operand axis.");
    }

    public static TheoryData<string> CivilNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in CommonEmitter.StringLiteralScalarNames
                     .Except(TemporalArithmeticOperands, StringComparer.Ordinal)
                     .OrderBy(n => n, StringComparer.Ordinal))
        {
            data.Add(name);
        }
        return data;
    }
}
