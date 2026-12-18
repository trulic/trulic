using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public sealed class IfRejectPreconditionAnalyzerTests
{
    /// <summary>A guard that calls a function gets the same advice whether it calls it as <c>Twice(n)</c> or as
    /// <c>n.Twice()</c>, private or not; a guard that reads only the parameter gets TRULIC6001.</summary>
    [Theory]
    [InlineData("Twice(n) < 0", "private ", "")]
    [InlineData("n.Twice() < 0", "private ", "")]
    [InlineData("Twice(n) < 0", "", "")]
    [InlineData("n.Twice() < 0", "", "")]
    [InlineData("n < 0", "private ", "TRULIC6001 17:3 this `if`-reject can be expressed as a precondition: `check n >= 0 rejects E.Neg`")]
    public void AReceiverCallInAGuard_GetsTheAdviceOfTheCallItSpells(string condition, string visibility, string expected)
    {
        var source = $$"""
            module Test.Guard

            error E {
              Neg
            }

            {{visibility}}pure Twice(n: Integer): Integer
            {
              return n * 2

              verify "t" { (2) == 4 }
            }

            pure Run(n: Integer): Integer
              rejects E
            {
              if ({{condition}}) {
                reject E.Neg
              }
              return n

              verify "ok" { (1) == 1 }
              verify "neg" { (-1) rejects E.Neg }
            }
            """;

        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

        Assert.Equal(expected, string.Join("\n", diagnostics.Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}")));
    }
}
