using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Scalar arithmetic over the NON-temporal governed names, crossed
/// mechanically (#882). The operand-type pair is the discriminator the rule
/// keys on, so it is a grid dimension crossed against the operator axis
/// rather than sampled.
/// <para>
/// CLEAN IS THE DEFAULT for the combinations §3.1 documents. Every other cell
/// must be REFUSED in Trulic vocabulary. Neither half may be an emit-time CS
/// error. That is what the classifier measures: it runs analysis, then
/// Roslyn. A cell that analyses clean and fails to compile is a third outcome
/// this grid can see and name — and it was the state of 625 of these cells:
/// <c>Decimal / Uuid</c> reached the author as CS0019 naming <c>Guid</c>, and
/// <c>Uuid &lt; Uuid</c> compiled into an ordering the language never defined.
/// </para>
/// <para>
/// The type axis is DERIVED: the scalar ABI's names minus the temporal ones,
/// which <see cref="TemporalArithmeticGridTests"/> holds. The two grids
/// partition the vocabulary, and
/// <see cref="TheTwoArithmeticGrids_PartitionTheGovernedPairs"/> holds the
/// seam so a name cannot leave one grid without arriving at the other. The
/// EXPECTED side is written down in the test layer — <see cref="Documented"/>
/// here — so the two sides of the measurement come from different places.
/// </para>
/// <para>
/// The expected side is a RULE rather than an enumeration, so a value added
/// to the axis is absorbed by the rules already there and passes cell by
/// cell. <see cref="TheGrid_HasExactlyTheseFamilyCounts"/> is what can
/// notice: it holds the grid's total and each rule's exact share, so a
/// population that moved fails loudly instead of arriving silently.
/// </para>
/// </summary>
public class ScalarArithmeticGridTests
{
    /// <summary>
    /// The operand types: the scalar ABI's vocabulary minus the temporal
    /// names. Read from the ABI walk and the temporal owner rather than
    /// listed, so a name that gains an ABI row crosses every operator here
    /// the day it lands, and one that becomes temporal leaves for the sibling
    /// grid the same day.
    /// </summary>
    private static readonly string[] Types =
        CommonEmitter.HostMappedScalarNames
            .Where(name => !ExpressionTypes.IsTemporalBase(name))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// The arithmetic, ordering, and equality operators the language HAS —
    /// the sibling grid's axis, so the partition below is over one operator
    /// set. <c>%</c> is out because the lexer has no such token.
    /// </summary>
    private static readonly string[] Operators =
        ["+", "-", "*", "/", "<", "<=", ">", ">=", "==", "!="];

    /// <summary>
    /// How an operand REACHES the operator, crossed on each operand
    /// independently. A refusal measured only against a parameter never sees
    /// the value spelling, and a string literal at a comparison target-types
    /// against its other operand (#794), so the two feeds ask different
    /// questions of the same pair.
    /// </summary>
    private static readonly string[] Feeds = ["parameter", "value"];

    /// <summary>
    /// The numeric scalars, WRITTEN DOWN here rather than read from
    /// <c>ScalarSlotFit.IsNumeric</c>, so a mutation of the production
    /// predicate moves the pipeline's answer and not this prediction. The
    /// sibling grid names the same four as the guardable divisors;
    /// <c>ScalarSlotFitTests.TheWrittenGuardableDivisors_AreExactlyTheNumericScalars</c>
    /// is the one crossing.
    /// </summary>
    private static readonly HashSet<string> Numeric = new(StringComparer.Ordinal)
    {
        "Decimal", "Int32", "Int64", "Integer",
    };

    /// <summary>
    /// The operations §3.1 documents over these names, as a RULE written down
    /// rather than read back from the policy: the numeric scalars carry
    /// arithmetic and ordering across every width pairing, a <c>String</c>
    /// carries concatenation and code-point ordering (§3.1.2), and every name
    /// carries same-base equality. Everything else is refused.
    /// </summary>
    private static bool Documented(string left, string op, string right)
    {
        if (op is "==" or "!=")
            return string.Equals(left, right, StringComparison.Ordinal);
        if (Numeric.Contains(left) && Numeric.Contains(right))
            return true;
        if (left == "String" && right == "String")
            return op is "+" or "<" or "<=" or ">" or ">=";
        return false;
    }

    /// <summary>
    /// Every cell the grid generates: each pair of non-temporal names, crossed
    /// with every operator and both feeds on each side. One enumeration, read
    /// by the theory and by <see cref="TheGrid_HasExactlyTheseFamilyCounts"/>,
    /// so the counted population and the asserted one cannot differ.
    /// </summary>
    internal static IEnumerable<(string Left, string Op, string Right, string LeftFeed,
        string RightFeed)> EveryCell()
    {
        foreach (var left in Types)
        foreach (var right in Types)
        foreach (var op in Operators)
        foreach (var leftFeed in Feeds)
        foreach (var rightFeed in Feeds)
            yield return (left, op, right, leftFeed, rightFeed);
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
        var expected = Predict(left, op, right, leftFeed, rightFeed).Expectation;

        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", Fixture(left, op, right, leftFeed, rightFeed))]);

        var parts = expected.Split(' ');
        Assert.True(outcome.Status == parts[0],
            $"Cell '{id}' fed ({leftFeed}, {rightFeed}) is '{outcome.Render()}' but expected "
            + $"'{expected}'.\n"
            + "A documented combination must analyse cleanly AND emit C# Roslyn accepts; "
            + "every other combination must be refused in Trulic vocabulary, never left as a "
            + "CS error.\n" + outcome.Detail);

        var expectedCodes = parts.Skip(1).OrderBy(c => c, StringComparer.Ordinal).ToList();
        var actualCodes = outcome.DiagnosticCodes.OrderBy(c => c, StringComparer.Ordinal).ToList();
        Assert.True(expectedCodes.SequenceEqual(actualCodes, StringComparer.Ordinal),
            $"Cell '{id}' fed ({leftFeed}, {rightFeed}) produced [{string.Join(", ", actualCodes)}] "
            + $"but expected [{string.Join(", ", expectedCodes)}].\n{outcome.Detail}");
    }

    private readonly record struct Prediction(string Expectation, string Family);

    /// <summary>
    /// What the cell must be, as the codes the pair earns and the family that
    /// earned them. Three readings compose, in the order the pipeline applies
    /// them.
    /// <para>
    /// FIRST the operands are read as the pipeline reads them. A value-fed
    /// number is a LITERAL, and a literal denotes its own kind — <c>42</c> is
    /// an <c>Integer</c> whatever width the cell names — while a value-fed
    /// <c>Uuid</c> or <c>Zone</c> is a constructor spelling that denotes its
    /// name. At a comparison a bare literal then TARGET-TYPES against a
    /// non-literal other operand (#794): a number reads as the other's numeric
    /// type where the constant fits it, and a string literal reads as the
    /// other's scalar where that scalar has a literal spelling — and what is
    /// left to refuse is its TEXT, not the operation.
    /// </para>
    /// <para>
    /// THEN the pair is judged. A documented combination is clean. Equality
    /// over two different names is TRULIC2116 (#789). <c>String + T</c> is
    /// TRULIC2106, whose refusal is about rendering. Everything else is
    /// TRULIC2117 — including an ordering over two <c>Uuid</c> values a string
    /// literal target-typed into, which is a second fault beside the text's.
    /// </para>
    /// <para>
    /// LAST, a <c>/</c> cell also carries TRULIC2053 when the divisor is one the
    /// zero rule still answers for: a numeric parameter, or a value-fed
    /// spelling that is not a numeric constant written in place. The zero rule
    /// declines a governed non-numeric PARAMETER (#789, one cause), and a
    /// numeric constant in place already proves non-zero.
    /// </para>
    /// </summary>
    private static Prediction Predict(
        string left, string op, string right, string leftFeed, string rightFeed)
    {
        var codes = new SortedSet<string>(StringComparer.Ordinal);
        var families = new List<string>();

        var l = LiteralKindOf(left, leftFeed);
        var r = LiteralKindOf(right, rightFeed);
        if (Comparisons.Contains(op, StringComparer.Ordinal))
        {
            // A bare literal on ONE side target-types against the other.
            if (IsBareLiteral(left, leftFeed) && !IsBareLiteral(right, rightFeed))
                (l, codes, families) = TargetType(l, r, codes, families);
            else if (IsBareLiteral(right, rightFeed) && !IsBareLiteral(left, leftFeed))
                (r, codes, families) = TargetType(r, l, codes, families);
        }

        if (Documented(l, op, r))
        {
            families.Add("documented");
        }
        else if (op is "==" or "!=")
        {
            codes.Add(DiagnosticCodes.MismatchedScalarEquality);
            families.Add("mismatched-scalar-equality");
        }
        else if (op == "+" && (l == "String") != (r == "String"))
        {
            codes.Add(DiagnosticCodes.ImplicitRendering);
            families.Add("rendering-not-arithmetic");
        }
        else
        {
            codes.Add(DiagnosticCodes.UndefinedScalarArithmetic);
            families.Add("undefined-scalar");
        }

        if (op == "/" && !(rightFeed == "value" && IsNumericConstant(right)))
        {
            if (rightFeed != "parameter" || Numeric.Contains(right))
            {
                codes.Add(DiagnosticCodes.DivisionByZeroNotGuarded);
                families.Add("unguarded-division");
            }
        }

        var family = string.Join("+", families);
        return codes.Count == 0
            ? new Prediction("clean", family)
            : new Prediction("rejected " + string.Join(" ", codes), family);
    }

    /// <summary>
    /// The type a bare literal reads as when it target-types against an
    /// operand of <paramref name="other"/>'s type, with the text refusal it
    /// then earns. Unchanged where nothing target-types. The fit and text
    /// tables are the slot grid's, so the grids cannot drift on what
    /// <c>"abc"</c> means at a <c>Uuid</c>.
    /// </summary>
    private static (string Type, SortedSet<string> Codes, List<string> Families) TargetType(
        string literal, string other, SortedSet<string> codes, List<string> families)
    {
        if (literal == "String")
        {
            if (!CommonEmitter.StringLiteralScalarNames.Contains(other, StringComparer.Ordinal))
                return (literal, codes, families);
            if (OperandTypeGridTests.LiteralTextRefusalFor("String", other) is { } text)
            {
                codes.Add(text.Split(' ')[1]);
                families.Add(OperandTypeGridTests.LiteralTextFamily(text));
            }
            return (other, codes, families);
        }
        return Numeric.Contains(other) && OperandTypeGrid.ConstantTargetTypes(literal, other)
            ? (other, codes, families)
            : (literal, codes, families);
    }

    /// <summary>
    /// The type a value-fed operand DENOTES before any target-typing: a number
    /// is the literal kind its sample spells, and every other spelling names
    /// its own type.
    /// </summary>
    private static string LiteralKindOf(string type, string feed) =>
        feed == "value" && type is "Int32" or "Int64" or "Integer" ? "Integer" : type;

    /// <summary>A value-fed operand that is a BARE literal rather than a constructor spelling.</summary>
    private static bool IsBareLiteral(string type, string feed) =>
        feed == "value" && type is "Int32" or "Int64" or "Integer" or "Decimal" or "String";

    private static readonly string[] Comparisons = ["<", "<=", ">", ">=", "==", "!="];

    private static bool IsNumericConstant(string type) =>
        OperandTypeGrid.ConstantTargetTypes(type, "Decimal");

    /// <summary>
    /// The exact size of every family, and of the grid. The oracle above is a
    /// RULE, so a value added to the axis lands on a rule that already exists
    /// and passes cell by cell — the population moved and nothing else here
    /// can see it. The figures are written down rather than derived: counting
    /// a family from the oracle would compare the set with itself.
    /// </summary>
    [Fact]
    public void TheGrid_HasExactlyTheseFamilyCounts()
    {
        var expected = new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            // Every numeric pairing at every operator, `String` joined with and
            // ordered against `String`, and same-name equality — with a
            // value-fed number reading as the literal it spells, so `42 == b`
            // over an `Int64` is one name against itself.
            ["documented"] = 628,
            // A documented `/` whose divisor is a numeric parameter, which the
            // zero rule still answers for.
            ["documented+unguarded-division"] = 32,
            // A string literal target-typed into a `Uuid` at a comparison: the
            // text is refused, and the equality it then forms is same-name.
            ["literal-text-" + DiagnosticCodes.ScalarLiteralNamesNoValue + "+documented"] = 8,
            // The same literal at an ORDERING: the text is refused, and the
            // ordering over two identifiers is refused beside it.
            ["literal-text-" + DiagnosticCodes.ScalarLiteralNamesNoValue + "+undefined-scalar"] = 16,
            ["mismatched-scalar-equality"] = 664,
            ["rendering-not-arithmetic"] = 72,
            ["undefined-scalar"] = 2412,
            // A refused `/` whose divisor the zero rule still asks about: a
            // numeric parameter, or a value-fed constructor spelling.
            ["undefined-scalar+unguarded-division"] = 168,
        };

        var actual = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (left, op, right, leftFeed, rightFeed) in EveryCell())
        {
            var family = Predict(left, op, right, leftFeed, rightFeed).Family;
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
                $"{x.Family} {(x.Got > x.Want ? "GREW above" : "SHRANK below")} {x.Want} (got {x.Got})"))
            + "\nA family that grew absorbed a cell that used to be somewhere else. Move the "
            + "rule and the count together, with the issue that explains the move.\n"
            + OperandTypeGridTests.NewTotalsWithheld);

        var total = actual.Values.Sum();
        Assert.True(total == ExpectedTotalCells,
            $"The grid's total cell count {(total > ExpectedTotalCells ? "GREW above" : "SHRANK below")} "
            + $"{ExpectedTotalCells}. An axis gained or lost a value; cross it deliberately and "
            + "move this figure with the reason.\n" + OperandTypeGridTests.NewTotalsWithheld);
    }

    private const int ExpectedTotalCells = 4000;

    /// <summary>
    /// One expression, bound to a <c>let</c> and then used, so no cell can pass
    /// by the emitted local being unreachable. The operator appears once, so a
    /// refusal is one diagnostic rather than two spellings of one. The
    /// <c>verify</c> row makes each cell a program the pipeline would run;
    /// its claim is about the SHAPE of the signature, and <c>r == r</c> holds
    /// for whatever the operator denotes.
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
            module Test.ScalarGrid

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
    /// The two arithmetic grids cover every governed pair exactly once. The
    /// seam is the temporal predicate, read from its owner on both sides, so a
    /// name that changes side changes grid — and a name that is on neither
    /// side, or both, fails here rather than falling between them.
    /// </summary>
    [Fact]
    public void TheTwoArithmeticGrids_PartitionTheGovernedPairs()
    {
        var here = EveryCell().Select(c => $"{c.Left}|{c.Right}").ToHashSet(StringComparer.Ordinal);
        var there = TemporalArithmeticGridTests.EveryCell()
            .Select(c => $"{c.Left}|{c.Right}").ToHashSet(StringComparer.Ordinal);
        var all = TemporalArithmeticGridTests.Types
            .SelectMany(l => TemporalArithmeticGridTests.Types.Select(r => $"{l}|{r}"))
            .ToHashSet(StringComparer.Ordinal);

        Assert.True(here.Count > 0 && there.Count > 0, "a grid generated no pairs at all");
        Assert.Empty(here.Intersect(there, StringComparer.Ordinal));
        Assert.Equal(
            all.OrderBy(p => p, StringComparer.Ordinal),
            here.Union(there, StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal));
    }

    /// <summary>
    /// Unary negation is the axis's one-operand end. A number negates; every
    /// other name here is not a quantity and has no sign to flip. The host
    /// agrees about most of them (CS0023), which is exactly why a refusal in
    /// Trulic vocabulary has to be pinned rather than left to it.
    /// </summary>
    [Theory]
    [MemberData(nameof(TypeAxis))]
    public void NegatingAnOperand_IsRefusedUnlessItIsANumber(string type)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", $$"""
            module Test.ScalarNegation

            pure Op(a: {{type}}): Boolean
              verify "the shape of the signature, not its values" {
                ({{Sample(type)}}) == true
              }
            {
              let r = -a;
              return r == r;
            }
            """)]);

        var expected = Numeric.Contains(type)
            ? "clean"
            : $"rejected [{DiagnosticCodes.UndefinedScalarArithmetic}]";
        Assert.True(string.Equals(expected, outcome.Render(), StringComparison.Ordinal),
            $"`-{type}` is '{outcome.Render()}' but expected '{expected}'.\n{outcome.Detail}");
    }

    public static TheoryData<string> TypeAxis()
    {
        var data = new TheoryData<string>();
        foreach (var type in Types) data.Add(type);
        return data;
    }

    // -------------------------------------------------------------------------
    // The silence corpus: every adjacent legal program stays green. TRULIC2117
    // is not overridable, so an over-fire is an error the author cannot
    // suppress.
    // -------------------------------------------------------------------------

    public static TheoryData<string, string, string> SilenceRows()
    {
        var data = new TheoryData<string, string, string>();
        // Mixed numeric widths, in both orders and at every operator the
        // numbers define.
        data.Add("int32-plus-int64", "a: Int32, b: Int64", "(a + b) == (a + b)");
        data.Add("integer-times-decimal", "a: Integer, b: Decimal", "(a * b) == (a * b)");
        data.Add("decimal-minus-int32", "a: Decimal, b: Int32", "(a - b) == (a - b)");
        data.Add("int64-over-constant", "a: Int64", "(a / 2) == (a / 2)");
        data.Add("int32-orders-decimal", "a: Int32, b: Decimal", "a < b");
        // Text joins with text and orders by code point, through an alias too.
        data.Add("string-concat", "a: String, b: String", "(a + b) == (a + b)");
        data.Add("string-order", "a: String, b: String", "a < b || a >= b");
        data.Add("string-order-literal", "a: String", "a >= \"m\"");
        // A component of a temporal value is an Integer, and it stays one.
        data.Add("component-add", "a: Date, b: Date", "(a.Year + 1) > b.Year");
        // A number negates.
        data.Add("negate-decimal", "a: Decimal", "(-a) == (-a)");
        return data;
    }

    [Theory]
    [MemberData(nameof(SilenceRows))]
    public void TheSilenceCorpus(string id, string parameters, string body)
    {
        var outcome = InvariantClassifier.ClassifySources([("Cell.trulic", $$"""
            module Test.ScalarSilence

            pure Op({{parameters}}): Boolean
              verify "the shape of the signature, not its values" {
                ({{Samples(parameters)}}) == true
              }
            {
              return {{body}};
            }
            """)]);

        Assert.True(outcome.Render() == "clean",
            $"Silence row '{id}' — `{body}` over ({parameters}) — is '{outcome.Render()}' but "
            + "must stay legal. TRULIC2117 is not overridable, so an over-fire here is an error "
            + "the author cannot suppress.\n" + outcome.Detail);
    }

    private static string Samples(string parameters) =>
        string.Join(", ", parameters.Split(',').Select(p =>
            SilenceSample(p.Trim().Split(':')[^1].Trim())));

    private static string SilenceSample(string type) => type switch
    {
        "Date" => "\"2026-01-20\"",
        _ => Sample(type),
    };
}
