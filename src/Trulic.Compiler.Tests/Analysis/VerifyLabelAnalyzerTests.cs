using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A function's <c>verify</c> labels, with or without <c>forall</c>, are one
/// namespace (<c>TRULIC2156</c>, #922): a label names the block's verification
/// entry, so a duplicate would merge two claims into one entry.
/// </summary>
public class VerifyLabelAnalyzerTests
{
    private static List<Diagnostic> Duplicates(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.DuplicateVerifyLabel)
            .ToList();

    [Fact]
    public void TwoForallBlocksWithOneLabel_AreReportedOnEachBlock()
    {
        var diags = Duplicates("""
            module Test.Labels

            pure Double(n: Integer): Integer
              verify "concrete" { (2) == 4 }
              verify "doubles" forall (n) where n >= 0 && n <= 100 {
                (n) == n + n
              }
              verify "doubles" forall (n) where n >= 0 && n <= 100 {
                (n) >= n
              }
            {
              return n * 2;
            }
            """);

        Assert.Equal(2, diags.Count);
        Assert.All(diags, d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.Equal(
                "verify label 'doubles' is declared more than once on function `Double`; a function's "
                + "verify labels, with or without `forall`, must be unique because each names one "
                + "verification entry — rename one",
                d.Message);
        });
        Assert.Equal([(5, 3), (8, 3)], diags.Select(d => (d.Location.Line, d.Location.Column)));
    }

    [Fact]
    public void TwoVerifyBlocksWithOneLabel_AreReported()
    {
        var diags = Duplicates("""
            module Test.Labels

            pure Double(n: Integer): Integer
              verify "rows" { (2) == 4 }
              verify "rows" { (3) == 6 }
            {
              return n * 2;
            }
            """);

        Assert.Equal([(4, 3), (5, 3)], diags.Select(d => (d.Location.Line, d.Location.Column)));
    }

    [Fact]
    public void AVerifyAndAForallWithOneLabel_ShareTheNamespace()
    {
        var diags = Duplicates("""
            module Test.Labels

            pure Double(n: Integer): Integer
              verify "shared" { (2) == 4 }
              verify "shared" forall (n) where n >= 0 && n <= 100 {
                (n) == n + n
              }
            {
              return n * 2;
            }
            """);

        Assert.Equal([(4, 3), (5, 3)], diags.Select(d => (d.Location.Line, d.Location.Column)));
    }

    [Fact]
    public void DistinctLabels_AndOneLabelOnTwoFunctions_AreClean()
    {
        var diags = Duplicates("""
            module Test.Labels

            pure Double(n: Integer): Integer
              verify "concrete" { (2) == 4 }
              verify "doubles" forall (n) where n >= 0 && n <= 100 {
                (n) == n + n
              }
            {
              return n * 2;
            }

            pure Triple(n: Integer): Integer
              verify "concrete" { (2) == 6 }
              verify "doubles" forall (n) where n >= 0 && n <= 100 {
                (n) >= n
              }
            {
              return n * 3;
            }
            """);

        Assert.Empty(diags);
    }
}
