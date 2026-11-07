using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Trulic.Compiler.Ast;
using Trulic.Runtime;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The pure parts of the landing gate's text (#751): a Z3 numeral as an
/// author writes it (<see cref="Z3Values"/>), the host's rounding as the gate
/// reads it (<see cref="Rational.Round"/>), a node as the gate spells it
/// (<see cref="LandingProofGenerator.Describe"/>) and the remedies of a landing
/// (<see cref="LandingProofGenerator.Remedies"/>). The nodes are built by hand:
/// each is the shape the parser gives, and these functions read nothing else.
/// </summary>
public class LandingGateTextTests
{
    private static readonly SourceLocation At = new(1, 1);

    [Theory]
    [InlineData("10", "10")]
    [InlineData("(- 1)", "-1")]
    [InlineData("2.5", "2.5")]
    [InlineData("(/ 1.0 4.0)", "0.25")]
    [InlineData("(- (/ 1 8))", "-0.125")]
    [InlineData("(/ 1 (- 4))", "-0.25")]
    [InlineData("-1/4", "-0.25")]
    [InlineData("3/4", "0.75")]
    [InlineData("(/ 1 3)", "1/3")]
    [InlineData("1/10000000000000000000000000000000", "1/10000000000000000000000000000000")]
    [InlineData("(/ 1 10000)", "0.0001")]
    // Anything that is no numeral comes back as Z3 wrote it.
    [InlineData("(/ 1 0)", "(/ 1 0)")]
    [InlineData("1/0", "1/0")]
    [InlineData("a/b", "a/b")]
    [InlineData("(+ 1 2)", "(+ 1 2)")]
    [InlineData("(- 1 x)", "(- 1 x)")]
    [InlineData("-x", "-x")]
    [InlineData("x!1", "x!1")]
    [InlineData("1 2", "1 2")]
    [InlineData("(", "(")]
    [InlineData("", "")]
    public void AZ3Numeral_IsRenderedAsATrulicLiteral(string z3, string expected) =>
        Assert.Equal(expected, Z3Values.Render(z3));

    [Theory]
    [InlineData("0.50", 1, 2)]
    [InlineData("(- 6)", -6, 1)]
    [InlineData("(/ 6 4)", 3, 2)]
    public void AZ3Numeral_IsAReducedRational(string z3, long num, long den) =>
        Assert.Equal(((BigInteger)num, (BigInteger)den), Z3Values.Rational(z3));

    [Theory]
    [InlineData("abc")]
    [InlineData("(- 1")]
    public void AnythingElse_IsNoRational(string z3) => Assert.Null(Z3Values.Rational(z3));

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", true)]
    [InlineData("-1.5", true)]
    [InlineData("1/3", true)]
    [InlineData("", false)]
    [InlineData("x!1", false)]
    [InlineData("(- 1)", false)]
    public void ALiteral_IsANumberOrABoolean(string rendered, bool literal) =>
        Assert.Equal(literal, Z3Values.IsLiteral(rendered));

    public static IEnumerable<object[]> RoundingCases()
    {
        string[] values = ["1.005", "-1.005", "1.015", "-1.015", "0.125", "-0.125", "1.2345", "-1.2345", "2.5", "-2.5", "3.5", "7", "0.001", "-0.001"];
        foreach (var mode in Enum.GetNames<TrulicRounding>())
            foreach (var value in values)
                foreach (var places in new[] { 0, 2 })
                    yield return [value, places, mode];
    }

    [Theory]
    [MemberData(nameof(RoundingCases))]
    public void ARoundedValue_IsTheOneTheHostComputes(string value, int places, string mode)
    {
        var expected = TrulicMath.Round(decimal.Parse(value, CultureInfo.InvariantCulture), places, Enum.Parse<TrulicRounding>(mode));
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse($$"""
            module RoundingDifferential
            pure Round(x: Rational): Rational
              verify "zero" { (0.0) == 0.0 }
              verify "point" forall (x) where x == {{value}} {
                (x) == {{expected.Numerator}}.0 / {{expected.Denominator}}.0
              }
            { return x rounded {{mode}} to {{places}}; }
            """);
        Assert.DoesNotContain(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics,
            diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var function = Assert.Single(module.Declarations.OfType<Trulic.Compiler.Ast.FunctionDecl>());
        Assert.Equal(ProofDischargeEngine.Outcome.Verified,
            ProofDischargeEngine.Discharge(function.ForallBlocks[0], function, module).Outcome);
    }

    [Fact]
    public void AModeTheHostDoesNotHave_GivesNoValue() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new Rational(1, 3).Round(new Rational(1, 100), (TrulicRounding)99));

    [Theory]
    [InlineData("0.25", null, true)]
    [InlineData("0.12", 2, true)]
    [InlineData("0.125", 2, false)]
    // Not a value of 2s and 5s, past 28 places, or past 96 bits.
    [InlineData("(/ 1 3)", null, false)]
    [InlineData("1/100000000000000000000000000000", null, false)]
    [InlineData("79228162514264337593543950336", null, false)]
    [InlineData("79228162514264337593543950335", null, true)]
    [InlineData("x", null, false)]
    public void ARoundingKeeps_OnlyAValueTheHostHolds(string z3, int? places, bool kept)
    {
        var representable = false;
        if (Z3Values.Rational(z3) is { } fraction)
        {
            var value = new Rational(fraction.Num, fraction.Den);
            try
            {
                _ = value.ToDecimalExact();
                representable = places is null || value.IsOnGrid(new Rational(1, BigInteger.Pow(10, places.Value)));
            }
            catch (InvalidOperationException) { }
            catch (OverflowException) { }
        }
        Assert.Equal(kept, representable);
    }

    private static IdentifierExpr Name(string name) => new(name, At);

    private static LiteralExpr Whole(string value) => new(LiteralKind.Integer, value, At);

    [Fact]
    public void AMatch_IsSpelledArmByArm()
    {
        var match = new MatchExpr(Name("k"),
        [
            new MatchArm(Whole("0"), new BinaryExpr(Name("i"), ">=", Whole("0"), At), new ExprStatement(Name("i"), At), At),
            new MatchArm(Name("_"), null, new ExprStatement(Whole("0"), At), At),
        ], At);

        Assert.Equal("match k { 0 when i >= 0 => i  _ => 0 }", LandingProofGenerator.Describe(match));
    }

    [Fact]
    public void AnIf_SpellsABlockWithAStatementAsAnEllipsis()
    {
        var conditional = new IfExpr(Name("b"),
            new Block([], Whole("1"), At),
            new Block([new ExprStatement(Name("x"), At)], Whole("2"), At),
            At);

        Assert.Equal("if (b) { 1 } else { … }", LandingProofGenerator.Describe(conditional));
    }

    [Fact]
    public void ATable_IsSpelledByItsColumns() =>
        Assert.Equal("table (k, j) { … }", LandingProofGenerator.Describe(new TableExpr([Name("k"), Name("j")], [], At)));

    [Fact]
    public void ANodeTheFormatterCannotPrint_IsAnEllipsis_EvenInsideAnother()
    {
        var row = new TableRow([Whole("1")], Whole("2"), At);

        Assert.Equal("{ … }", LandingProofGenerator.Describe(new Block([], null, At)));
        Assert.Equal("…", LandingProofGenerator.Describe(row));
        Assert.Equal("a + …", LandingProofGenerator.Describe(new BinaryExpr(Name("a"), "+", row, At)));
    }

    [Fact]
    public void ALandingInALambda_ListsNoClauseRemedy_AndNamesAValueThatIsNoName()
    {
        // A lambda raises through no clause, and a value that is no name is
        // no parameter to retype.
        var check = new CheckClause(null, new BinaryExpr(Name("value"), ">=", Whole("0"), At), Name("OutOfRange"), null, At);
        var alias = new TypeAliasDecl("WireId", new TypeRef("Integer", [], At), [check], null, At);
        var module = new ModuleDecl("Text.Remedies", [], [alias], null, At);
        var value = new BinaryExpr(Name("x"), "-", Whole("1"), At);
        var landing = new LandingProofGenerator.Owed(value, value, Trulic.Compiler.Analysis.CheckedType.Of(alias), module, [check], InLambda: true, Function: null, Ordinal: 0);

        Assert.Equal(
            "Remedies, in order: 1) take the value as a `WireId` parameter, so the caller lands it; "
            + "2) guard the landing with `if (x - 1 >= 0) { … }`; "
            + "3) handle it with `match WireId(x - 1) { WireId.OutOfRange => …  w => … }`.",
            LandingProofGenerator.Remedies(landing));
    }
}
