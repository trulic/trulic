using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class RationalMigrationTests
{
    [Fact]
    public void DefaultLiteralTypes_CoverTheWholeAstVocabulary()
    {
        var expected = new Dictionary<string, string?>
        {
            ["String"] = "String", ["Integer"] = "Integer", ["Decimal"] = "Rational",
            ["Boolean"] = "Boolean", ["None"] = null, ["HexByte"] = "Integer",
        };
        var actual = Enum.GetValues<LiteralKind>().ToDictionary(kind => kind.ToString(),
            Trulic.Compiler.Analysis.Binding.ExpressionTypes.DefaultLiteralTypeName);
        Assert.Equal(6, actual.Count);
        Assert.Equal(expected.OrderBy(pair => pair.Key), actual.OrderBy(pair => pair.Key));
        Assert.Null(Trulic.Compiler.Analysis.Binding.ExpressionTypes.DefaultLiteralTypeName((LiteralKind)999));
    }

    public static TheoryData<string, string> DefaultWholeLiteralCells()
    {
        var cells = new TheoryData<string, string>();
        foreach (var literal in new[] { "9223372036854775808", "20000000000000000000", "0x8000000000000000", "0x1158e460913d00000" })
        foreach (var route in new[] { "decimal", "integer", "round", "arithmetic", "comparison" })
            cells.Add(literal, route);
        return cells;
    }

    [Theory]
    [MemberData(nameof(DefaultWholeLiteralCells))]
    public void AnUncapturedWholeLiteral_MustFitItsOwnIntegerRepresentation(string literal, string route)
    {
        var value = route switch
        {
            "decimal" => $"({literal}).toDecimalExact()",
            "integer" => $"({literal}).toIntegerExact()",
            "round" => $"{literal} rounded Floor to 0",
            "arithmetic" => $"{literal} + 0",
            "comparison" => $"if ({literal} == 0.0) {{ 0 }} else {{ 1 }}",
            _ => throw new ArgumentOutOfRangeException(nameof(route)),
        };
        var module = TrulicParser.Parse($$"""
            module LiteralRepresentation
            pure F(): Rational
              verify "declared" { () == 0 }
            { return {{value}}; }
            """);
        var error = Assert.Single(SemanticAnalyzer.Analyze([module]).Diagnostics,
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, error.Code);
    }

    [Theory]
    [InlineData("let exact: Rational = 20000000000000000000; return exact;")]
    [InlineData("let exact: Decimal = 20000000000000000000; return exact;")]
    [InlineData("let exact: Rational = -20000000000000000000; return exact;")]
    [InlineData("let exact: Decimal = -20000000000000000000; return exact;")]
    [InlineData("return (-9223372036854775808).toDecimalExact();")]
    [InlineData("return 20000000000000000000.0;")]
    public void ExactCaptureAndTheSignedIntegerMinimum_RemainLegal(string body)
    {
        var module = TrulicParser.Parse($$"""
            module LiteralCapture
            pure F(): Rational
              verify "declared" { () == 0 }
            { {{body}} }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void DecimalPatternPrecisionRefusal_NamesExactRepresentation()
    {
        var module = TrulicParser.Parse("""
            module PrecisionRefusal
            pure Pick(x: Decimal): Integer
              verify "zero" { (0.0) == 0 }
            { return match x { 0.00000000000000000000000000001 => 1, _ => 0 }; }
            """);
        var diagnostic = Assert.Single(SemanticAnalyzer.Analyze([module]).Diagnostics,
            diagnostic => diagnostic.Code == DiagnosticCodes.LiteralPatternTypeMismatch);
        Assert.Equal("Match arm 1 uses a literal that 'x' cannot represent exactly, which has type Decimal and holds values with a coefficient below 2^96 and a scale from 0 to 28 — the arm can never match. Use an exactly representable value, a comparison pattern, a guard (`_ when … < …`), or a wildcard (`_`).", diagnostic.Message);
    }

    [Theory]
    [InlineData("E", "Inner(x)", 1)]
    [InlineData("E", "x.Inner()", 1)]
    [InlineData("E.A", "Inner(x)", 0)]
    [InlineData("E.A", "x.Inner()", 0)]
    public void CarriedRejection_IsUsedForWholeAndMemberChannels(string channel, string call, int unusedCount)
    {
        var module = TrulicParser.Parse($$"""
            module CarriedRejection
            error E { A, B }
            pure Inner(x: Integer): Integer
              rejects E.A
              check x >= 0 rejects E.A
              verify "boundary" {
                (0) == 0
                (-1) rejects E.A
              }
            { return x; }
            pure Outer(x: Integer): Integer
              rejects {{channel}}
              verify "forwarded" {
                (0) == 0
                (-1) rejects E.A
              }
            { return {{call}}; }
            """);
        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error
            && diagnostic.Code != DiagnosticCodes.DeadContractMember);
        var unused = diagnostics.Where(diagnostic => diagnostic.Code == DiagnosticCodes.DeadContractMember).ToArray();
        Assert.Equal(unusedCount, unused.Length);
        Assert.All(unused, diagnostic =>
        {
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Contains("'B'", diagnostic.Message, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("Decimal", "0.1234567890123456789012345678901", true)]
    [InlineData("Decimal", "0.5000000000000000000000000000000", false)]
    [InlineData("Rational", "0.1234567890123456789012345678901", false)]
    public void PatternRepresentation_DoesNotRoundDigits(string subject, string literal, bool outside)
    {
        Assert.Equal(outside, TransitionAnalyzer.LiteralOutsideHostRepresentation(subject,
            TrulicParser.ParseExpression(literal), out _));
    }

    [Theory]
    [InlineData("Decimal", "Integer", "toIntegerExact()")]
    [InlineData("Rational", "Integer", "toIntegerExact()")]
    [InlineData("Rational", "Decimal", "toDecimalExact()")]
    public void NumericRemedies_NameAnExplicitExactOperation(string value, string slot, string method)
    {
        Assert.Contains(method, TypeProse.Remedy(value, slot), StringComparison.Ordinal);
        Assert.Contains(method, TypeProse.PayloadRemedy(value, slot), StringComparison.Ordinal);
        Assert.DoesNotContain("annotation", TypeProse.Remedy(value, slot), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FractionalPatternCollision_UsesAllExactDigits(bool duplicate)
    {
        var second = duplicate ? "0.123456789012345678901234567890100" : "0.1234567890123456789012345678902";
        var module = TrulicParser.Parse($$"""
            module ExactPattern
            pure Classify(x: Rational): Integer
              verify "first" { (0.1234567890123456789012345678901) == 1 }
            { return match x { 0.1234567890123456789012345678901 => 1, {{second}} => 2, _ => 0 }; }
            """);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(diagnostic => diagnostic.Code == DiagnosticCodes.LiteralPatternHostCollision).ToArray();
        Assert.Equal(duplicate ? 1 : 0, errors.Length);
    }

    [Theory]
    [InlineData("Decimal")]
    [InlineData("Rational")]
    public void Negation_IsFractionalArithmetic(string operand)
    {
        var module = TrulicParser.Parse($"module Negation\npure F(x: {operand}): Decimal {{ return -x; }}");
        Assert.Contains(SemanticAnalyzer.Analyze([module]).Diagnostics,
            d => d.Code == DiagnosticCodes.ScalarSlotTypeMismatch);
    }

    [Theory]
    [InlineData(29)]
    [InlineData(100)]
    public void Precision_IsIndependentOfDecimalStorage(int places)
    {
        var expression = Assert.IsType<RoundedExpr>(TrulicParser.ParseExpression($"x rounded Floor to {places}"));
        Assert.Equal(places, expression.DecimalPlaces);
    }

    [Fact]
    public void NarrowingRemedy_RequiresAnExplicitRepresentationConversion()
    {
        var module = TrulicParser.Parse("module Narrowing\npure F(): Integer { return 4 / 2; }");
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var diagnostic = Assert.Single(NumericNarrowingAnalyzer.Analyze(module, symbols));
        Assert.Contains("Rational", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("toIntegerExact()", diagnostic.Help, StringComparison.Ordinal);
    }
}
