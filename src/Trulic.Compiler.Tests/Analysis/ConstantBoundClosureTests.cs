using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>A comparison pattern whose bound is a module constant closes, leaves a gap in, and shadows the arms of a
/// <c>match</c> as its literal does (#1987), when the constant's source states its value. A constant the build must
/// compute stays no bound, so the check stays conservative.</summary>
public sealed class ConstantBoundClosureTests
{
    private const string Limits = """
        module Test.Limits

        const Limit: Integer = 10

        const Same: Integer = Limit

        const Doubled: Integer = Limit * 1
        """;

    private static IReadOnlyList<string> Codes(string first, string second, string? third = null, string subject = "Integer")
    {
        var arms = $"    {first} => 1\n    {second} => 2\n" + (third is null ? "" : $"    {third} => 3\n");
        var reader = $$"""
            module Test.Band

            import Test.Limits as L { Limit, Same, Doubled }

            const Local: Integer = 10

            const Rate: Decimal = 10.00

            const Third: Rational = 0.3333333333333333333333333333333333

            pure Band(n: {{subject}}): Integer
            {
              return match n {
            {{arms}}  }
            }
            """;
        return SemanticAnalyzer.Analyze([TrulicParser.Parse(Limits), TrulicParser.Parse(reader)]).Diagnostics
            .Where(d => d.Code is DiagnosticCodes.NonExhaustiveMatch or DiagnosticCodes.UnreachableMatchArm
                || d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Code).ToList();
    }

    [Theory]
    [InlineData("10")]
    [InlineData("Local")]
    [InlineData("Limit")]
    [InlineData("L.Limit")]
    [InlineData("Same")]
    public void ANamedBound_ClosesTheArms_AsItsLiteralDoes(string bound)
    {
        Assert.Empty(Codes($"< {bound}", $">= {bound}"));
        Assert.Empty(Codes($"< (-{bound})", $">= (-{bound})"));
    }

    [Fact]
    public void ADecimalConstant_ClosesADecimalSubject()
    {
        Assert.Empty(Codes("< Rate", ">= Rate", subject: "Decimal"));
    }

    [Theory]
    [InlineData("10")]
    [InlineData("L.Limit")]
    public void AGapBetweenTheBounds_StillWarns(string bound)
    {
        Assert.Equal([DiagnosticCodes.NonExhaustiveMatch], Codes($"< {bound}", $"> {bound}"));
        Assert.Equal([DiagnosticCodes.NonExhaustiveMatch], Codes($"< 10", $"> {bound}"));
    }

    [Theory]
    [InlineData("10")]
    [InlineData("L.Limit")]
    public void AnArmAfterTheClosingBound_IsUnreachable(string bound)
    {
        Assert.Equal([DiagnosticCodes.UnreachableMatchArm], Codes($"< {bound}", $">= {bound}", "_"));
        Assert.Equal([DiagnosticCodes.UnreachableMatchArm], Codes($"< {bound}", $"< 5", "_"));
    }

    [Fact]
    public void AComputedConstant_IsNoBound()
    {
        Assert.Equal([DiagnosticCodes.NonExhaustiveMatch], Codes("< Doubled", ">= Doubled"));
    }

    /// <summary>`Third` has more digits than a <see cref="decimal"/> holds. Read as a rounded bound, it would shadow the
    /// second arm, and lowering would drop an arm that 0.33333333333333333333333333331 takes.</summary>
    [Fact]
    public void AConstantADecimalWouldRound_IsNoBound()
    {
        Assert.Empty(Codes("> Third", "> 0.3333333333333333333333333333", "_", subject: "Rational"));
    }
}
