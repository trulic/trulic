using System.Globalization;
using System.Numerics;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class WholeNumberConstantsTests
{
    [Theory]
    [InlineData("", "42", LiteralKind.Integer)]
    [InlineData("+", "42", LiteralKind.Integer)]
    [InlineData("-", "42", LiteralKind.Integer)]
    [InlineData("", "0x2A", LiteralKind.HexByte)]
    [InlineData("+", "0x2A", LiteralKind.HexByte)]
    [InlineData("-", "0x2A", LiteralKind.HexByte)]
    public void FoldedPatternLiterals_PreserveSignAndMagnitude(string sign, string digits, LiteralKind kind)
    {
        var literal = new LiteralExpr(kind, sign + digits, new SourceLocation(1, 1));
        AstNode[] forms = [literal, new ExprStatement(literal, literal.Location)];
        foreach (var form in forms)
            Assert.Equal(new BigInteger(sign == "-" ? -42 : 42), WholeNumberConstants.Fold(form));
    }

    [Theory]
    [InlineData("0", "0")]
    [InlineData("-42", "-42")]
    [InlineData("0x2A", "42")]
    [InlineData("(17 - 23) * -7", "42")]
    [InlineData("-(9223372036854775808 + 7 * 3)", "-9223372036854775829")]
    [InlineData("9223372036854775808 * 9223372036854775808", "85070591730234615865843651857942052864")]
    public void Fold_PreservesTheExactIntegerValue(string source, string expected)
    {
        foreach (var node in Forms(source))
            Assert.Equal(BigInteger.Parse(expected, CultureInfo.InvariantCulture), WholeNumberConstants.Fold(node));
    }

    [Theory]
    [InlineData("value")]
    [InlineData("1 + value")]
    [InlineData("7 / 2")]
    [InlineData("2.5")]
    [InlineData("true")]
    public void Fold_DeclinesValuesOutsideWholeNumberConstants(string source)
    {
        foreach (var node in Forms(source))
            Assert.Null(WholeNumberConstants.Fold(node));
    }

    [Theory]
    [InlineData("42", false)]
    [InlineData("-42", false)]
    [InlineData("-(-42)", true)]
    [InlineData("(17 - 23) * -7", true)]
    [InlineData("1 + 2", true)]
    [InlineData("1.5 + 2", false)]
    [InlineData("7 / 2", false)]
    [InlineData("1 + value", false)]
    [InlineData("-value", false)]
    public void IsArithmetic_RequiresConstantOperatorsBeyondALiteralsSpelling(string source, bool expected)
    {
        foreach (var node in Forms(source))
            Assert.Equal(expected, WholeNumberConstants.IsArithmetic(node));
    }

    [Theory]
    [InlineData("42", true)]
    [InlineData("if (flag) { 1 } else { -2 }", true)]
    [InlineData("if (flag) { 1 } else { value }", false)]
    [InlineData("if (flag) { value } else { 2 }", false)]
    [InlineData("if (flag) { value } else { other }", false)]
    [InlineData("if (flag) { 1 } else { if (other) { 2 } else { 3 } }", true)]
    [InlineData("if (flag) { 1 } else { if (other) { 2 } else { value } }", false)]
    public void AllResultsFold_RequiresAConstantOnEveryResultPath(string source, bool expected)
    {
        foreach (var node in Forms(source))
            Assert.Equal(expected, WholeNumberConstants.AllResultsFold(node));
    }

    private static IEnumerable<AstNode> Forms(string source)
    {
        var expression = TrulicParser.ParseExpression(source);
        return [expression, new ExprStatement(expression, expression.Location)];
    }
}
