using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Analysis;

public class RationalDivisorGuardGridTests
{
    public static TheoryData<string, string, bool> Cases()
    {
        var result = new TheoryData<string, string, bool>();
        foreach (var op in new[] { "==", "!=", "<", "<=", ">", ">=" })
        foreach (var bound in new[] { "-0.0000000000000000000000000000001", "0.0", "0.0000000000000000000000000000001" })
        foreach (var mirrored in new[] { false, true }) result.Add(op, bound, mirrored);
        return result;
    }

    [Fact]
    public void Population_IsTheCompleteComparisonCross() => Assert.Equal(36, Cases().Count);

    [Theory]
    [MemberData(nameof(Cases))]
    public void Guard_DistinguishesZeroFromTinyRationals(string op, string bound, bool mirrored)
    {
        var order = default(Rational).CompareTo(Rational.ParseExact(bound));
        if (mirrored) order = -order;
        var admitsZero = op switch
        {
            "==" => order == 0, "!=" => order != 0, "<" => order < 0,
            "<=" => order <= 0, ">" => order > 0, ">=" => order >= 0,
            _ => throw new InvalidOperationException(),
        };
        var comparison = mirrored ? $"{bound} {op} d" : $"d {op} {bound}";
        var module = TrulicParser.Parse($$"""
            module GuardGrid
            pure Divide(d: Rational): Rational
              verify "zero" { (0.0) == 0.0 }
            { if ({{comparison}}) { return 1 / d; } return 0.0; }
            """);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Equal(admitsZero ? new[] { DiagnosticCodes.DivisionByZeroNotGuarded } : [], errors.Select(d => d.Code));
        foreach (var error in errors)
        {
            Assert.Contains("d", error.Message, StringComparison.Ordinal);
            Assert.True(error.Location.Line > 0 && error.Location.Column > 0);
        }
    }
}
