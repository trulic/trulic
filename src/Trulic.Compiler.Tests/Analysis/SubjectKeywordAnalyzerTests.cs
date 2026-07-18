using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="SubjectKeywordAnalyzer"/> (ADR-0012, TRULIC2069): the
/// subject keyword <c>it</c> is valid only inside a function's own verify /
/// proof / conjecture rows; anywhere else it is an unresolved reference and must
/// be a diagnostic, not a codegen crash.
/// </summary>
public class SubjectKeywordAnalyzerTests
{
    private static List<Diagnostic> Analyze(string source) =>
        SubjectKeywordAnalyzer.Analyze(TrulicParser.Parse(source)).ToList();

    [Fact]
    public void ItInFunctionBody_IsRejected_WithTRULIC2069()
    {
        var diags = Analyze("""
            module Test
            pure F(n: Integer): Integer {
              return it() + n;
            }
            """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.SubjectKeywordOutsideVerify, d.Code);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.True(d.Location.Line > 1);
    }

    [Fact]
    public void ItInCheckClause_IsRejected()
    {
        var diags = Analyze("""
            module Test
            error E { Bad }
            pure F(n: Integer): Integer
              rejects E
              check it() > 0 rejects E.Bad
            {
              return n;
            }
            """);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.SubjectKeywordOutsideVerify);
    }

    [Fact]
    public void ItInFunctionVerifyRow_IsAccepted()
    {
        var diags = Analyze("""
            module Test
            pure Sum(a: Integer, b: Integer): Integer
              verify "concrete" {
                it(2, 3) == 5
              }
              proof "commutes" forall (a, b) {
                it(a, b) == it(b, a)
              }
            {
              return a + b;
            }
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void EveryStrayIt_IsReported_NotJustTheFirst()
    {
        var diags = Analyze("""
            module Test
            pure F(n: Integer): Integer {
              let x = it();
              return it() + x;
            }
            """);
        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticCodes.SubjectKeywordOutsideVerify, d.Code));
    }
}
