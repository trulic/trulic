using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Temporal arithmetic, crossed mechanically (#675). The operand-type pair is
/// the discriminator the fix keys on. It is therefore a grid dimension in the
/// same round, crossed against the operator axis rather than sampled.
/// <para>
/// CLEAN IS THE DEFAULT for the combinations §3.1 documents. Every other cell
/// with a temporal operand must be REFUSED in Trulic vocabulary. Neither half
/// may be an emit-time CS error. That is what the classifier measures: it runs
/// analysis, then Roslyn. A cell that analyses clean and fails to compile is a
/// third outcome this grid can see and name.
/// </para>
/// <para>
/// The type axis is DERIVED from the scalar ABI. A scalar that gains an ABI row
/// crosses every operator here automatically. The EXPECTED side is written
/// down in the TEST layer — <see cref="Documented"/> and <see cref="Sample"/>
/// here, the guardable divisors in
/// <see cref="OperandTypeGrid.GuardableDivisorsByTheLanguage"/> so the sibling
/// grid reads the same one name — so the two sides come from different places.
/// Reading the production policy on both would assert a tautology.
/// </para>
/// <para>
/// The expected side is a RULE rather than an enumeration, so the cells a new
/// axis value adds are absorbed by the rules already there and pass one by one.
/// <see cref="TheGrid_HasExactlyTheseFamilyCounts"/> is what can notice: it
/// holds the grid's total and each rule's exact share, so a population that
/// moved fails loudly instead of arriving silently.
/// </para>
/// </summary>
public class TemporalArithmeticGridTests
{
    /// <summary>
    /// The operand types: the built-in vocabulary, filtered to the names the
    /// scalar ABI lowers to a different host type.
    /// <para>
    /// Read from <c>CommonEmitter.HostMappedScalarNames</c>, which walks the
    /// vocabulary itself. A hand-written seed filtered by the same predicate
    /// only looks derived. It can return no more than a subset of the seed. A
    /// name that gains an ABI row therefore stays invisible until someone
    /// edits the list.
    /// </para>
    /// <para>
    /// A name with no row maps to itself and is excluded. It emits as a C# type
    /// nothing declares. Every cell over it would be CS0246, and would say
    /// nothing about arithmetic.
    /// </para>
    /// </summary>
    private static readonly string[] Types =
        CommonEmitter.HostMappedScalarNames.OrderBy(n => n, StringComparer.Ordinal).ToArray();

    /// <summary>
    /// The arithmetic, ordering, and equality operators the language HAS.
    /// <para>
    /// Equality lowers through <c>TrulicEquality.AreEqual</c>. Same-base
    /// pairs stay clean; mismatched governed scalars are TRULIC2116 (#789).
    /// </para>
    /// <para>
    /// <c>%</c> is out because the lexer has no such token, which
    /// <c>LexerTests.PercentSign_DoesNotLex</c> re-measures.
    /// <c>CommonEmitter.MapOperator</c> carries a row for it, and that row is
    /// not evidence that the language does. The analyzer keeps <c>%</c> in its
    /// own set for the day the token lands.
    /// </para>
    /// </summary>
    private static readonly string[] Operators =
        ["+", "-", "*", "/", "<", "<=", ">", ">=", "==", "!="];

    /// <summary>
    /// The temporal operands. A cell is this grid's business exactly when one
    /// of its two types is here.
    /// <para>
    /// <c>CalendarDuration</c> joined them in #798. It carries no defined row at
    /// all — not even ordering — so every cell over one is refused; it is here
    /// so the table is ASKED, because a pair this table declines is a pair the
    /// host decides.
    /// </para>
    /// <para>
    /// The three CIVIL names joined the two timeline ones in #793. They were on
    /// <c>OperandTypeGridTests</c>' civil axis until then, which could say only
    /// what the HOST did with each pair; here each cell states what the
    /// language denotes. <c>OperandTypeGridTests.TheTemporalRefusal_RecognisesExactlyTheseNames</c>
    /// holds this list against <c>ExpressionTypes.IsTemporalBase</c>, so a name
    /// cannot leave one grid without arriving at the other.
    /// </para>
    /// </summary>
    private static readonly string[] Temporal =
        ["Instant", "Duration", "Date", "Time", "DateTime", "CalendarDuration"];

    /// <summary>
    /// How an operand REACHES the operator, crossed on EACH operand
    /// independently. <c>CalendarDuration</c> has no literal, so
    /// <c>CalendarDuration.Months(n)</c> is the only spelling an author can
    /// write for one — and every refusal below was measured against a
    /// PARAMETER, which is the one route that spelling never takes. The pair
    /// <c>(parameter, value)</c> is the shape a rule actually contains
    /// (#798 round 2).
    /// <para>
    /// The <c>value</c> feed's spelling for each type is
    /// <see cref="OperandTypeGrid.Sample"/>, so the two grids write one
    /// operand value down in one place.
    /// </para>
    /// <para>
    /// THE SUB-CUBE, named rather than truncated silently (AGENTS.md). The
    /// sibling grid's feed axis carries four more routes — <c>let</c>,
    /// <c>call</c>, <c>qualified-call</c> and <c>member</c>. Every one of them
    /// reaches the operator through a type that is WRITTEN somewhere: a
    /// <c>let</c>'s annotation, a callee's declared return, a field's declared
    /// type. <c>parameter</c> is that route's representative here, and
    /// <see cref="TheFeedAxis_CoversEveryRouteTheSiblingGridCrosses"/> holds
    /// the split so a feed added there lands on a decision instead of being
    /// absorbed.
    /// </para>
    /// </summary>
    private static readonly string[] Feeds = ["parameter", "value"];

    /// <summary>
    /// The sibling grid's feeds that reach an operand through a type written
    /// somewhere in the source, which <c>parameter</c> stands for here.
    /// </summary>
    private static readonly string[] DeclaredTypeRoutes =
        ["let", "call", "qualified-call", "member"];

    /// <summary>
    /// The operations §3.1 documents, written down rather than read back from
    /// the policy. Everything else with a temporal operand is refused.
    /// </summary>
    private static readonly HashSet<string> Documented = new(StringComparer.Ordinal)
    {
        "Instant|+|Duration",
        "Instant|-|Duration",
        "Duration|+|Duration",
        "Duration|-|Duration",
        "Instant|-|Instant",
        // A window scales by a whole count, in both orders (#796). Every
        // integer width is a row, because each one is a whole count.
        "Duration|*|Integer", "Duration|*|Int32", "Duration|*|Int64",
        "Integer|*|Duration", "Int32|*|Duration", "Int64|*|Duration",
        "Duration|<|Duration", "Duration|<=|Duration", "Duration|>|Duration", "Duration|>=|Duration",
        "Instant|<|Instant", "Instant|<=|Instant", "Instant|>|Instant", "Instant|>=|Instant",
        // Ordering two values of ONE civil name is the only operation the three
        // of them define (#793). Two DIFFERENT civil names share no scale, so
        // those cells are refused like any other undefined pair.
        "Date|<|Date", "Date|<=|Date", "Date|>|Date", "Date|>=|Date",
        "Time|<|Time", "Time|<=|Time", "Time|>|Time", "Time|>=|Time",
        "DateTime|<|DateTime", "DateTime|<=|DateTime", "DateTime|>|DateTime", "DateTime|>=|DateTime",
        // Same-base equality over every temporal name (#789). Mismatched
        // scalars are TRULIC2116, not this arithmetic table.
        "Instant|==|Instant", "Instant|!=|Instant",
        "Duration|==|Duration", "Duration|!=|Duration",
        "Date|==|Date", "Date|!=|Date",
        "Time|==|Time", "Time|!=|Time",
        "DateTime|==|DateTime", "DateTime|!=|DateTime",
        "CalendarDuration|==|CalendarDuration", "CalendarDuration|!=|CalendarDuration",
    };

    /// <summary>
    /// Every cell the grid generates: an operand pair with at least one
    /// temporal name, crossed with every operator. One enumeration, read by
    /// the theory and by <see cref="TheGrid_HasExactlyTheseFamilyCounts"/>, so
    /// the counted population and the asserted one cannot differ.
    /// </summary>
    private static IEnumerable<(string Left, string Op, string Right, string LeftFeed,
        string RightFeed)> EveryCell()
    {
        foreach (var left in Types)
        foreach (var right in Types)
        {
            if (!Temporal.Contains(left, StringComparer.Ordinal)
                && !Temporal.Contains(right, StringComparer.Ordinal))
            {
                continue;
            }
            foreach (var op in Operators)
            foreach (var leftFeed in Feeds)
            foreach (var rightFeed in Feeds)
                yield return (left, op, right, leftFeed, rightFeed);
        }
    }

    public static TheoryData<string, string, string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string, string, string>();
        foreach (var (left, op, right, leftFeed, rightFeed) in EveryCell())
            data.Add(left, op, right, leftFeed, rightFeed);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void Cell_IsEitherDocumentedAndClean_OrRefusedInTrulicVocabulary(
        string left, string op, string right, string leftFeed, string rightFeed)
    {
        var id = $"{left}|{op}|{right}";
        var expected = Predict(id, left, op, right, leftFeed, rightFeed).Expectation;

        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", Fixture(left, op, right, leftFeed, rightFeed))]);

        var parts = expected.Split(' ');
        Assert.True(outcome.Status == parts[0],
            $"Cell '{id}' fed ({leftFeed}, {rightFeed}) is '{outcome.Render()}' but expected "
            + $"'{expected}'.\n"
            + "A documented combination must analyse cleanly AND emit C# Roslyn accepts; "
            + "every other combination with a temporal operand must be refused in Trulic "
            + "vocabulary, never left as a CS error.\n" + outcome.Detail);

        var expectedCodes = parts.Skip(1).OrderBy(c => c, StringComparer.Ordinal).ToList();
        var actualCodes = outcome.DiagnosticCodes.OrderBy(c => c, StringComparer.Ordinal).ToList();
        Assert.True(expectedCodes.SequenceEqual(actualCodes, StringComparer.Ordinal),
            $"Cell '{id}' fed ({leftFeed}, {rightFeed}) produced [{string.Join(", ", actualCodes)}] "
            + $"but expected [{string.Join(", ", expectedCodes)}].\n{outcome.Detail}");
    }

    /// <summary>
    /// One cell's prediction. <see cref="Prediction.Family"/> names the RULE
    /// that produced it, which is what
    /// <see cref="TheGrid_HasExactlyTheseFamilyCounts"/> tallies — a cell that
    /// changes rule without changing its rendered codes still moves a count.
    /// </summary>
    private readonly record struct Prediction(string Expectation, string Family);

    /// <summary>
    /// What the cell must be. Four rules apply, in order. A documented
    /// combination is clean. <c>String + T</c> belongs to TRULIC2106, whose
    /// refusal is about rendering rather than about time. Equality over two
    /// DIFFERENT governed scalars is TRULIC2116 (#789). Everything else with
    /// a temporal operand is TRULIC2107.
    /// <para>
    /// A <c>/</c> cell may also carry TRULIC2053 when the divisor is one
    /// <see cref="DivisionGuardStillAsks"/> still answers for — a numeric
    /// parameter, or a non-constant value. DivisionGuard declines a known
    /// non-numeric parameter (#789 one cause), and a numeric constant written
    /// in place already proves non-zero, so those cells keep TRULIC2107 alone.
    /// </para>
    /// </summary>
    private static Prediction Predict(
        string id, string left, string op, string right, string leftFeed, string rightFeed)
    {
        if (Documented.Contains(id))
            return new Prediction("clean", "documented-clean");
        // A string literal written IN PLACE target-types against its other
        // operand at a COMPARISON and only there (#794), so the pair the table
        // is asked about is two of the other operand's type — and what is left
        // to refuse is the literal's TEXT, not the operation.
        // `OperandTypeGridTests.LiteralTextRefusalFor` is the same table the
        // slot grid reads, so neither grid can drift on what `"abc"` means at
        // a `Date`.
        if (Comparisons.Contains(op, StringComparer.Ordinal)
            && TargetTypedText(left, leftFeed, right, rightFeed) is { } text)
        {
            return new Prediction(text, OperandTypeGridTests.LiteralTextFamily(text));
        }
        // Equality is TRULIC2116's question (#789), not temporal arithmetic's.
        // Same-base pairs are already documented above; everything else with a
        // temporal operand at `==` / `!=` is a mismatched scalar pair.
        if (op is "==" or "!=")
        {
            return new Prediction(
                $"rejected {DiagnosticCodes.MismatchedScalarEquality}",
                "mismatched-scalar-equality");
        }
        // ONE cause for one fault. `String + Duration` renders the Duration
        // under the ambient culture. That is TRULIC2106's claim, not this
        // rule's, so the temporal rule declines and the cell keeps one code.
        var (code, family) = op == "+" && (left == "String" || right == "String")
            ? (DiagnosticCodes.ImplicitRendering, "rendering-not-time")
            : (DiagnosticCodes.UndefinedTemporalArithmetic, "undefined-temporal");
        if (op != "/")
            return new Prediction($"rejected {code}", family);

        // Align with DivisionGuardAnalyzer: a numeric constant in place proves
        // non-zero; a governed non-numeric parameter is declined there so this
        // grid keeps ONE cause. Everything else still draws TRULIC2053.
        if (rightFeed == "value" && IsNumericConstant(right))
            return new Prediction($"rejected {code}", family + "-divisor-written-in-place");
        if (!DivisionGuardStillAsks(right, rightFeed))
            return new Prediction($"rejected {code}", family);
        return new Prediction(
            $"rejected {DiagnosticCodes.DivisionByZeroNotGuarded} {code}",
            family + "-unguarded-division");
    }

    /// <summary>
    /// Whether <c>DivisionGuardAnalyzer</c> still reports TRULIC2053 for this
    /// divisor. It declines a parameter whose declared type is a governed
    /// non-numeric scalar; a numeric constant written in place is handled
    /// above. Value-fed constructors (e.g. <c>Duration("…")</c>) stay asked.
    /// <para>
    /// The numeric set is <see cref="OperandTypeGrid.GuardableDivisorsByTheLanguage"/>
    /// — WRITTEN DOWN in the test layer rather than read back from
    /// <c>ScalarSlotFit.IsNumeric</c>, so a mutation of the production
    /// predicate moves the pipeline's answer and not this prediction.
    /// <c>ScalarSlotFitTests.TheWrittenGuardableDivisors_AreExactlyTheNumericScalars</c>
    /// is the one crossing.
    /// </para>
    /// </summary>
    private static bool DivisionGuardStillAsks(string rightType, string rightFeed) =>
        rightFeed != "parameter"
        || OperandTypeGrid.GuardableDivisorsByTheLanguage.Contains(rightType);

    /// <summary>The operators a string literal target-types at.</summary>
    private static readonly string[] Comparisons = ["<", "<=", ">", ">=", "==", "!="];

    /// <summary>
    /// The refusal a bare string literal written in place draws against its
    /// other operand, or null when neither operand is one.
    /// </summary>
    private static string? TargetTypedText(
        string left, string leftFeed, string right, string rightFeed)
    {
        if (left == "String" && leftFeed == "value")
            return OperandTypeGridTests.LiteralTextRefusalFor("String", right);
        if (right == "String" && rightFeed == "value")
            return OperandTypeGridTests.LiteralTextRefusalFor("String", left);
        return null;
    }

    /// <summary>
    /// Whether a value of <paramref name="type"/> written in place is a NUMERIC
    /// constant, which is the one divisor the guard rule can read as non-zero.
    /// Derived from the sibling grid's constant rule rather than listed: a
    /// number is exactly what target-types into a <c>Decimal</c> slot.
    /// </summary>
    private static bool IsNumericConstant(string type) =>
        OperandTypeGrid.ConstantTargetTypes(type, "Decimal");

    /// <summary>
    /// The exact size of every family, and of the grid. The oracle above is a
    /// RULE rather than an enumeration, so a value added to either axis lands
    /// on a rule that already exists and passes
    /// <see cref="Cell_IsEitherDocumentedAndClean_OrRefusedInTrulicVocabulary"/>
    /// cell by cell — the population moved and nothing else here can see it.
    /// AGENTS.md asks a computed baseline for exactly this compensating
    /// control.
    /// <para>
    /// The figures are written down rather than derived. Counting the
    /// documented family from <see cref="Documented"/> would compare the set
    /// with itself, and a row added to it would move both sides together.
    /// </para>
    /// </summary>
    [Fact]
    public void TheGrid_HasExactlyTheseFamilyCounts()
    {
        var expected = new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            ["documented-clean"] = 172,
            ["literal-text-" + DiagnosticCodes.InstantLiteralWithoutOffset] = 24,
            ["literal-text-" + DiagnosticCodes.DurationLiteralNotADuration] = 24,
            ["literal-text-" + DiagnosticCodes.ZonedDateTimeLiteral] = 24,
            ["literal-text-" + DiagnosticCodes.ScalarLiteralNamesNoValue] = 48,
            ["mismatched-scalar-equality"] = 1160,
            ["rendering-not-time"] = 48,
            // `/` over a governed non-numeric parameter keeps TRULIC2107 alone
            // (DivisionGuard declines); those cells moved here from
            // unguarded-division (+264).
            ["undefined-temporal"] = 4380,
            ["undefined-temporal-divisor-written-in-place"] = 48,
            ["undefined-temporal-unguarded-division"] = 312,
        };

        var actual = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (left, op, right, leftFeed, rightFeed) in EveryCell())
        {
            var family =
                Predict($"{left}|{op}|{right}", left, op, right, leftFeed, rightFeed).Family;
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
            + SamplesAreNotMovers + "\n" + OperandTypeGridTests.NewTotalsWithheld);

        var total = actual.Values.Sum();
        Assert.True(total == ExpectedTotalCells,
            $"The grid's total cell count {(total > ExpectedTotalCells ? "GREW above" : "SHRANK below")} "
            + $"{ExpectedTotalCells}. An axis gained or lost a value; cross it deliberately and "
            + "move this figure with the reason.\n" + OperandTypeGridTests.NewTotalsWithheld);
    }

    private const int ExpectedTotalCells = 6240;

    /// <summary>
    /// Why the cells a drift names are not the cells that moved. The baseline
    /// is a COUNT, so which cell changed family is not computable from one run.
    /// </summary>
    private const string SamplesAreNotMovers =
        "The cells above are SAMPLE MEMBERS of each drifted family, one per operator it covers "
        + "— not the cells that moved. The baseline is a count, so which cell changed family "
        + "cannot be computed from one run. Do not chase them.";

    /// <summary>
    /// A spread of one family's members: one cell per operator it covers,
    /// rather than the first few in enumeration order — those are always the
    /// same oldest cells and say nothing about where a family reaches.
    /// </summary>
    private static IEnumerable<string> SampleOf(string family) =>
        EveryCell()
            .Where(c => string.Equals(
                Predict($"{c.Left}|{c.Op}|{c.Right}", c.Left, c.Op, c.Right, c.LeftFeed, c.RightFeed)
                    .Family,
                family,
                StringComparison.Ordinal))
            .GroupBy(c => c.Op, StringComparer.Ordinal)
            .Select(g => g.First())
            .Select(c => $"{c.Left}|{c.Op}|{c.Right} fed ({c.LeftFeed}, {c.RightFeed})");

    /// <summary>
    /// One expression, bound to a <c>let</c> and then used, so no cell can pass
    /// by the emitted local being unreachable. The operator appears once, so a
    /// refusal is one diagnostic rather than two spellings of one.
    /// <para>
    /// The <c>verify</c> row makes each cell a program the pipeline would
    /// actually run. Without one, every cell is TRULIC3001, and the grid
    /// measures the missing verification instead of the arithmetic.
    /// </para>
    /// <para>
    /// Its claim is about the SHAPE of the signature. <c>r == r</c> holds for
    /// whatever the operator denotes, so no sample can move the answer.
    /// </para>
    /// </summary>
    private static string Fixture(
        string left, string op, string right, string leftFeed, string rightFeed)
    {
        var parameters = new List<string>();
        var inputs = new List<string>();
        var operands = new List<string>();
        foreach (var (type, feed, name) in
            new[] { (left, leftFeed, "a"), (right, rightFeed, "b") })
        {
            if (feed == "parameter")
            {
                parameters.Add($"{name}: {type}");
                inputs.Add(Sample(type));
                operands.Add(name);
            }
            else
            {
                operands.Add(OperandTypeGrid.Sample(type));
            }
        }

        return $$"""
            module Test.TemporalGrid

            pure Op({{string.Join(", ", parameters)}}): Boolean
              verify "the shape of the signature, not its values" {
                ({{string.Join(", ", inputs)}}) == true
              }
            {
              let r = {{operands[0]}} {{op}} {{operands[1]}};
              return r == r;
            }
            """;
    }

    /// <summary>
    /// A value of each operand type, in the spelling a <c>verify</c> input
    /// takes. Written down here rather than derived, so this file supplies one
    /// side of the measurement and the pipeline the other.
    /// </summary>
    private static string Sample(string type) => type switch
    {
        "Boolean" => "true",
        "Integer" or "Int64" or "Int32" => "42",
        "Decimal" => "1.50",
        "String" => "\"abc\"",
        "Uuid" => "\"11111111-1111-1111-1111-111111111111\"",
        "Date" => "\"2026-01-20\"",
        "Time" => "\"12:00:00\"",
        "Instant" => "\"2026-01-20T12:00:00Z\"",
        "DateTime" => "\"2026-01-20T12:00\"",
        "Duration" => "\"180.00:00:00\"",
        "Bytes" => "Bytes.FromHex(\"00ff\")",
        "DayOfWeek" => "DayOfWeek.Sunday",
        "Zone" => "Zone.Utc",
        "CalendarDuration" => "CalendarDuration.Months(1)",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "No sample value"),
    };

    /// <summary>
    /// Every type the derived axis offers has a sample. A name that gained an
    /// ABI row fails HERE, naming itself, rather than throwing out of a cell.
    /// </summary>
    [Fact]
    public void EveryTypeOnTheAxis_HasASampleValue()
    {
        var missing = Types.Where(t =>
        {
            try { Sample(t); return false; }
            catch (ArgumentOutOfRangeException) { return true; }
        }).ToList();

        Assert.True(missing.Count == 0,
            "Operand type(s) with no sample value: " + string.Join(", ", missing));
    }

    /// <summary>
    /// The type axis is not vacuous, and it carries the two operands the whole
    /// grid is about. A derivation that silently returned nothing would make
    /// every theory above pass with no cells at all.
    /// <para>
    /// The exclusions are checked against names the vocabulary REALLY holds, so
    /// each one exercises the filter. <c>Money</c> and <c>Quantity</c> are
    /// advertised with no ABI row. <c>Byte</c> is the sharper case. It has no
    /// row either, and its name happens to spell a real BCL type. It is
    /// excluded for having no row, not for being unspellable.
    /// </para>
    /// </summary>
    [Fact]
    public void TheTypeAxis_IsDerivedAndCarriesBothTemporalOperands()
    {
        Assert.Contains("Instant", Types);
        Assert.Contains("Duration", Types);
        // A name with no ABI row emits as an undeclared C# type. It cannot be
        // an operand cell, and that exclusion is the derivation working.
        Assert.DoesNotContain("Money", Types);
        Assert.DoesNotContain("Quantity", Types);
        Assert.DoesNotContain("Byte", Types);

        // The axis is the vocabulary filtered, never a seed list filtered. A
        // name the vocabulary omits cannot appear, whatever the ABI says.
        // `Void` HAS an ABI row (`void`) and is not a built-in type name.
        // Measured: it is absent for that reason, not by a special case here.
        Assert.DoesNotContain("Void", Types);
        Assert.Equal("void", CommonEmitter.MapType("Void"));
    }

    /// <summary>
    /// The feed axis is closed against the sibling grid's, which is the owner
    /// of "how does a value reach a position". Every feed there is either
    /// crossed here or named as a route <c>parameter</c> stands for, so a feed
    /// added there fails HERE and asks for a decision rather than being
    /// absorbed by a sub-cube nobody re-reads.
    /// </summary>
    [Fact]
    public void TheFeedAxis_CoversEveryRouteTheSiblingGridCrosses()
    {
        // The sibling calls this grid's `value` feed `literal`: both write the
        // operand in place and both read its spelling from
        // `OperandTypeGrid.Sample`. One route, two words.
        var accounted = Feeds.Concat(DeclaredTypeRoutes).Append("literal")
            .ToHashSet(StringComparer.Ordinal);
        var unaccounted = OperandTypeGrid.Feeds
            .Where(f => !accounted.Contains(f))
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();

        Assert.True(unaccounted.Count == 0,
            "The sibling grid crosses feed(s) this grid neither crosses nor names as a route "
            + "`parameter` stands for: " + string.Join(", ", unaccounted)
            + ".\nCross it here, or add it to DeclaredTypeRoutes with the reason.");

        Assert.Contains("literal", OperandTypeGrid.Feeds);
        Assert.Contains("parameter", OperandTypeGrid.Feeds);
    }

    /// <summary>
    /// The <c>value</c> feed writes the operand in place, which for
    /// <c>CalendarDuration</c> is the ONLY spelling: it has no literal, so
    /// every refusal this grid states reaches an author through
    /// <c>CalendarDuration.Months(n)</c> or not at all.
    /// </summary>
    [Fact]
    public void TheValueFeed_SpellsACalendarSpanAsItsConstructor()
    {
        Assert.Equal("CalendarDuration.Months(1)", OperandTypeGrid.Sample("CalendarDuration"));
        Assert.Contains(
            "CalendarDuration.Months(1)",
            Fixture("Date", "+", "CalendarDuration", "parameter", "value"),
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Every documented combination names a cell the grid generates. A renamed
    /// operator or type would otherwise turn a pinned-clean cell into an
    /// unwatched one. That is the failure mode a baseline exists to prevent.
    /// </summary>
    [Fact]
    public void EveryDocumentedCombination_NamesACellTheGridGenerates()
    {
        var ids = EveryCell()
            .Select(c => $"{c.Left}|{c.Op}|{c.Right}")
            .ToHashSet(StringComparer.Ordinal);

        var orphans = Documented.Where(k => !ids.Contains(k))
            .OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.True(orphans.Count == 0,
            "Documented names cells the grid does not generate:\n  " + string.Join("\n  ", orphans));
    }

    /// <summary>
    /// Unary negation is the operator axis's one-operand end. Without a rule
    /// the temporal types fail differently there. <c>-Instant</c>, <c>-Date</c>,
    /// <c>-Time</c> and <c>-DateTime</c> are CS0023. <c>-Duration</c> COMPILES,
    /// because <c>TimeSpan</c> defines a negation this language never gave it.
    /// </summary>
    [Theory]
    [InlineData("Instant")]
    [InlineData("Duration")]
    [InlineData("Date")]
    [InlineData("Time")]
    [InlineData("DateTime")]
    public void NegatingATemporalOperand_IsRefused(string type)
    {
        var outcome = InvariantClassifier.ClassifySources([("Neg.trulic", $$"""
            module Test.TemporalNeg

            pure Op(a: {{type}}): Boolean
              verify "the shape of the signature, not its values" {
                ({{Sample(type)}}) == true
              }
            {
              let r = -a;
              return r == r;
            }
            """)]);

        Assert.Equal("rejected", outcome.Status);
        Assert.Equal([DiagnosticCodes.UndefinedTemporalArithmetic], outcome.DiagnosticCodes);
    }

    /// <summary>
    /// A <c>rounded /</c> carries a rounding mode. Division is refused for
    /// every temporal pair, so the mode never gets to matter. It reports
    /// through the same code, so the author sees one rule.
    /// </summary>
    [Fact]
    public void RoundedDivision_OverAWindow_IsRefused()
    {
        var outcome = InvariantClassifier.ClassifySources([("Rounded.trulic", """
            module Test.TemporalRounded

            pure Op(a: Duration, b: Integer): Boolean
              verify "the shape of the signature, not its values" {
                ("180.00:00:00", 42) == true
              }
            {
              let r = a / b rounded HalfUp to 2;
              return r == r;
            }
            """)]);

        Assert.Equal("rejected", outcome.Status);
        Assert.Contains(DiagnosticCodes.UndefinedTemporalArithmetic, outcome.DiagnosticCodes);
    }

    /// <summary>
    /// The refusal an author reads must name a remedy that COMPILES. Each
    /// message's advised shape is emitted here and put through Roslyn. The
    /// advice cannot drift into a row the table does not define.
    /// </summary>
    [Theory]
    [InlineData("Duration", "+", "Instant", "Instant", "+", "Duration")]
    [InlineData("Duration", "-", "Instant", "Instant", "-", "Duration")]
    [InlineData("Instant", "+", "Instant", "Instant", "-", "Instant")]
    [InlineData("Duration", "*", "Instant", "Duration", "*", "Integer")]
    [InlineData("Duration", "/", "Duration", "Duration", "*", "Integer")]
    [InlineData("Instant", "*", "Integer", "Instant", "-", "Instant")]
    public void EachRemedy_NamesACombinationThatCompiles(
        string left, string op, string right,
        string remedyLeft, string remedyOp, string remedyRight)
    {
        var refused = InvariantClassifier.ClassifySources(
            [("Cell.trulic", Fixture(left, op, right, "parameter", "parameter"))]);
        Assert.Equal("rejected", refused.Status);
        // Duration / Duration with parameters: DivisionGuard declines the
        // non-numeric divisor, so the temporal refusal is the only code.
        Assert.Equal(
            [DiagnosticCodes.UndefinedTemporalArithmetic],
            refused.DiagnosticCodes.ToList());

        var remedy = InvariantClassifier.ClassifySources(
            [("Remedy.trulic", Fixture(remedyLeft, remedyOp, remedyRight, "parameter", "parameter"))]);
        Assert.True(remedy.Status == "clean",
            $"The remedy `{remedyLeft} {remedyOp} {remedyRight}` is '{remedy.Render()}', so the "
            + $"refusal of `{left} {op} {right}` advises a program that does not work.\n"
            + remedy.Detail);
    }
}
