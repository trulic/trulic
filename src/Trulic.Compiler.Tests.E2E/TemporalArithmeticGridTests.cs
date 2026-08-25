using System;
using System.Collections.Generic;
using System.Linq;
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
/// crosses every operator here automatically. The EXPECTED side is written down
/// below, in this file, so the two sides come from different places. Reading the
/// same policy on both would assert a tautology.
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
    /// The arithmetic and ordering operators the language HAS.
    /// <para>
    /// Equality is out. It lowers through <c>TrulicEquality.AreEqual</c>, one
    /// mechanism for every type, so a temporal operand raises no question there.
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
        ["+", "-", "*", "/", "<", "<=", ">", ">="];

    /// <summary>
    /// The temporal operands. A cell is this grid's business exactly when one
    /// of its two types is here.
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
        ["Instant", "Duration", "Date", "Time", "DateTime"];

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
    };

    public static TheoryData<string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var left in Types)
        foreach (var right in Types)
        {
            if (!Temporal.Contains(left, StringComparer.Ordinal)
                && !Temporal.Contains(right, StringComparer.Ordinal))
            {
                continue;
            }
            foreach (var op in Operators)
                data.Add(left, op, right);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void Cell_IsEitherDocumentedAndClean_OrRefusedInTrulicVocabulary(
        string left, string op, string right)
    {
        var id = $"{left}|{op}|{right}";
        var expected = Expectation(id, left, op, right);

        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", Fixture(left, op, right))]);

        var parts = expected.Split(' ');
        Assert.True(outcome.Status == parts[0],
            $"Cell '{id}' is '{outcome.Render()}' but expected '{expected}'.\n"
            + "A documented combination must analyse cleanly AND emit C# Roslyn accepts; "
            + "every other combination with a temporal operand must be refused in Trulic "
            + "vocabulary, never left as a CS error.\n" + outcome.Detail);

        var expectedCodes = parts.Skip(1).OrderBy(c => c, StringComparer.Ordinal).ToList();
        var actualCodes = outcome.DiagnosticCodes.OrderBy(c => c, StringComparer.Ordinal).ToList();
        Assert.True(expectedCodes.SequenceEqual(actualCodes, StringComparer.Ordinal),
            $"Cell '{id}' produced [{string.Join(", ", actualCodes)}] but expected "
            + $"[{string.Join(", ", expectedCodes)}].\n{outcome.Detail}");
    }

    /// <summary>
    /// What the cell must be. Three rules apply, in order. A documented
    /// combination is clean. <c>String + T</c> belongs to TRULIC2106, whose
    /// refusal is about rendering rather than about time. Everything else with
    /// a temporal operand is TRULIC2107.
    /// <para>
    /// A <c>/</c> cell carries TRULIC2053 as well, and that is not this rule's
    /// doing. Every division needs a zero guard, whatever it divides. It is
    /// pinned rather than filtered, so a cell that stopped drawing it is a
    /// visible change.
    /// </para>
    /// </summary>
    private static string Expectation(string id, string left, string op, string right)
    {
        if (Documented.Contains(id))
            return "clean";
        // ONE cause for one fault. `String + Duration` renders the Duration
        // under the ambient culture. That is TRULIC2106's claim, not this
        // rule's, so the temporal rule declines and the cell keeps one code.
        var code = op == "+" && (left == "String" || right == "String")
            ? DiagnosticCodes.ImplicitRendering
            : DiagnosticCodes.UndefinedTemporalArithmetic;
        return op == "/"
            ? $"rejected {DiagnosticCodes.DivisionByZeroNotGuarded} {code}"
            : $"rejected {code}";
    }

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
    private static string Fixture(string left, string op, string right) => $$"""
        module Test.TemporalGrid

        pure Op(a: {{left}}, b: {{right}}): Boolean
          verify "the shape of the signature, not its values" {
            ({{Sample(left)}}, {{Sample(right)}}) == true
          }
        {
          let r = a {{op}} b;
          return r == r;
        }
        """;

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
    /// Every documented combination names a cell the grid generates. A renamed
    /// operator or type would otherwise turn a pinned-clean cell into an
    /// unwatched one. That is the failure mode a baseline exists to prevent.
    /// </summary>
    [Fact]
    public void EveryDocumentedCombination_NamesACellTheGridGenerates()
    {
        var ids = Cells()
            .Select(row => string.Join("|", row.Select(v => (string)v!)))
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
            [("Cell.trulic", Fixture(left, op, right))]);
        Assert.Equal("rejected", refused.Status);
        // A `/` cell also reports the unguarded-divisor rule, which asks a
        // different question about the same expression. Everything else the
        // author sees must be the temporal refusal alone.
        Assert.Equal(
            [DiagnosticCodes.UndefinedTemporalArithmetic],
            refused.DiagnosticCodes
                .Where(c => c != DiagnosticCodes.DivisionByZeroNotGuarded)
                .ToList());

        var remedy = InvariantClassifier.ClassifySources(
            [("Remedy.trulic", Fixture(remedyLeft, remedyOp, remedyRight))]);
        Assert.True(remedy.Status == "clean",
            $"The remedy `{remedyLeft} {remedyOp} {remedyRight}` is '{remedy.Render()}', so the "
            + $"refusal of `{left} {op} {right}` advises a program that does not work.\n"
            + remedy.Detail);
    }
}
