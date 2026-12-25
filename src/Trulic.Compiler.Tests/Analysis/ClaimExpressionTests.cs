using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public sealed class ClaimExpressionTests
{
    /// <summary>A mistake in an expression has one answer, whether a body or a claim holds the expression.</summary>
    [Theory]
    [InlineData("match t { A => true }", "TRULIC2077")]
    [InlineData("match t { A when b => true, B => false }", "TRULIC2077 TRULIC2097")]
    [InlineData("match t { _ => true, A => false }", "TRULIC2049")]
    [InlineData("match t { A => true, A => false, _ => true }", "TRULIC2086")]
    [InlineData("match n { > 1 => true, 0 => false }", "TRULIC2030")]
    [InlineData("match n { 1 => true }", "TRULIC2102")]
    [InlineData("match o { Some(_) => true }", "TRULIC2102")]
    [InlineData("match o { Some(_) => true, None => false }", "")]
    [InlineData("Same(n, n) == n", "TRULIC2128")]
    [InlineData("Small(20) == m", "TRULIC2173")]
    [InlineData("ls.sort(x => x) == ls", "TRULIC2125")]
    [InlineData("Same(n) == n", "")]
    public void AMistake_IsReportedInABodyAndInAClaim(string expression, string codes)
    {
        const string parameters = "t: Two, b: Boolean, n: Integer, m: Small, o: Option<Integer>, ls: List<List<Integer>>";
        const string arguments = "t, b, n, m, o, ls";
        string Claim(string where, string row) =>
            $$"""
            pure Subject({{parameters}}): Boolean {
              return b
              verify "claim" forall ({{parameters}}) {{where}} {
                {{row}}
              }
            }
            """;

        Assert.All(
            new[]
            {
                $"pure Subject({parameters}): Boolean {{ return {expression} }}",
                Claim("", $"({arguments}) == ({expression})"),
                Claim($"where {expression}", $"({arguments}) == true"),
                Claim("", $"assert it({arguments}) == ({expression})"),
                $$"""
                union Machine {
                  Off
                  On

                  transitions {
                    Start({{parameters}}): Off => On

                    verify "claim" forall ({{parameters}}) where {{expression}} {
                      Start(Off, {{arguments}}) == On
                    }
                  }
                }
                """,
            },
            declaration => Assert.Equal(codes, string.Join(" ", Reported(declaration))));
    }

    private static IEnumerable<string> Reported(string declaration)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Claims
            error Err { Bad }
            enum Two { A, B }
            type Small: Integer
              check value < 10 rejects Err.Bad
            pure Same(n: Integer): Integer { return n }
            {{declaration}}
            """);
        return SemanticAnalyzer.Analyze([module]).Diagnostics
            .Select(diagnostic => diagnostic.Code)
            .Where(code => code != DiagnosticCodes.UnusedParameter && string.CompareOrdinal(code, "TRULIC3000") < 0)
            .Distinct()
            .Order(StringComparer.Ordinal);
    }
}
