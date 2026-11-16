using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class LockedMatchCoverageTests
{
    [Theory]
    [InlineData("A => 1\nB => 2")]
    [InlineData("A => 1\n_ => 2")]
    public void CompleteMatches_AreLegal(string arms)
    {
        var module = TrulicParser.Parse($$"""
            module Test.CompleteCoverage
            union State { A, B }
            pure Pick(s: State): Integer
              verify "a" { (State.A) == 1 }
            { return match s { {{arms}} }; }
            """);
        Assert.Empty(SemanticAnalyzer.Analyze([module]).Diagnostics);
    }

    [Theory]
    [InlineData("return match s { A => 1 };", "Match on 'State' does not cover variant 'B'")]
    [InlineData("return match Read(n) { Fault.Bad => 0\nv => v };", "Match on 'Fault' does not cover variant 'Other'")]
    [InlineData("return match Read(n) { Fault.Bad => 0\nFault.Other => 1 };", "Match on 'Read(n)' does not cover its success value: add an arm that binds it (`v => …`) or an unguarded wildcard (_)")]
    public void IncompleteMatches_AreErrors(string body, string message)
    {
        var module = TrulicParser.Parse($$"""
            module Test.LockedCoverage
            union State { A, B }
            error Fault { Bad, Other }
            pure Read(n: Integer): Integer rejects Fault {
              if (n < 0) { reject Fault.Bad; }
              if (n == 0) { reject Fault.Other; }
              return n;
            }
            pure Pick(s: State, n: Integer): Integer { {{body}} }
            """);
        var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch).ToList();
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.True(diagnostic.Location.Line > 0 && diagnostic.Location.Column > 0);
    }
}
