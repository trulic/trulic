using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>A verify row observes the value its call returns (#1673). A tag claim on a row checks nothing a run can
/// see, so it is TRULIC2221, and its fix, which drops a claim, is opt-in. <c>is v</c> and <c>is not v</c> are retired
/// spellings of <c>== v</c> and <c>!= v</c>, TRULIC2220, which <c>trulic compile fix</c> rewrites.</summary>
public sealed class RetiredRowFormTests
{
    private static Diagnostic[] Analyze(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics];

    private static string Module(string row) => $$"""
        module Review.Tag

        tag Sensitive propagates

        pure Echo(x: @Sensitive String): String
        {
          return x

          verify "row" {
            {{row}}
          }
        }

        tag Owner { Team: String }
        """;

    /// <summary>Both contradictory rows of #1673 passed and the guide marked both verified.</summary>
    [Fact]
    public void ContradictoryTagClaims_AreEachAnError_NotAVerdict()
    {
        var source = """
            module Review.Tag

            tag Sensitive propagates

            pure Echo(x: @Sensitive String): String
            {
              return x

              verify "contains" {
                ("yes") is "yes" tagged [@Sensitive]
              }
              verify "does not contain" {
                ("yes") is "yes" not tagged [@Sensitive]
              }
            }
            """;

        static string Message(string claim) =>
            $"a verify row checks the value its call returns; `{claim}` states where a tag flows, which the run cannot "
            + "observe, so the row checks nothing about it";
        Assert.Equal(
            [
                (DiagnosticCodes.RowTagClaim, 10, 22, Message("tagged [@Sensitive]")),
                (DiagnosticCodes.RowTagClaim, 13, 22, Message("not tagged [@Sensitive]")),
            ],
            Analyze(source).Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => (d.Code, d.Location.Line, d.Location.Column, d.Message)));
        Assert.Equal(
            "the guide lists each tag's static flow; to have the compiler check a result, give the function a return tag, "
            + "as in `: @Public String` (TRULIC2046). Write `== \"yes\"`",
            Analyze(source).First(d => d.Code == DiagnosticCodes.RowTagClaim).Help);
    }

    [Theory]
    [InlineData("(\"yes\") is \"yes\" tagged [@Sensitive]", "(\"yes\") == \"yes\"")]
    [InlineData("(\"yes\") is \"yes\" not tagged [@Sensitive]", "(\"yes\") == \"yes\"")]
    [InlineData("(\"yes\") is not \"no\" tagged [@Sensitive]", "(\"yes\") != \"no\"")]
    [InlineData("(\"yes\") == \"yes\" tagged [@Sensitive]", "(\"yes\") == \"yes\"")]
    [InlineData("(\"yes\") != \"no\" not tagged [@Sensitive]", "(\"yes\") != \"no\"")]
    [InlineData("(\"yes\") > \"a\" tagged [@Sensitive]", "(\"yes\") > \"a\"")]
    [InlineData("(\"yes\") == \"yes\" tagged [@Sensitive, @Owner(Team: \"x\")]", "(\"yes\") == \"yes\"")]
    [InlineData("(\"yes\") is { it(\"yes\") == \"yes\" } not tagged [@Sensitive]", "(\"yes\") is { it(\"yes\") == \"yes\" }")]
    public void EachTagClaim_IsOneError_WhoseOptInFixKeepsTheValueCheck(string row, string fixedRow)
    {
        var source = Module(row);
        var diagnostic = Assert.Single(Analyze(source), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.RowTagClaim, diagnostic.Code);
        var fix = Assert.IsType<SourceFix>(diagnostic.Fix);
        Assert.Equal(("Remove the tag claim and keep only the value check", true), (fix.Title, fix.OptIn));

        var repaired = Apply(source, fix);
        Assert.Equal(Module(fixedRow), repaired);
        Assert.DoesNotContain(Analyze(repaired), d => d.Severity == DiagnosticSeverity.Error);
        // `trulic compile fix` removes no claim: neither its rewrite nor its formatter.
        Assert.Equal((source, 0), RetiredRowForms.Rewrite(source));
        Assert.Contains("{ " + row + " }", Trulic.Compiler.Formatting.Formatter.Format(source).Output, System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("(\"yes\") is \"yes\"", "is", "==", "(\"yes\") == \"yes\"")]
    [InlineData("(\"yes\") is not \"no\"", "is not", "!=", "(\"yes\") != \"no\"")]
    public void IsValue_IsARetiredSpelling_ThatTheFixAndCompileFixRewrite(string row, string written, string replacement, string fixedRow)
    {
        var source = Module(row);
        var value = row.Contains("not", System.StringComparison.Ordinal) ? "\"no\"" : "\"yes\"";
        var diagnostic = Assert.Single(Analyze(source), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(
            (DiagnosticCodes.RetiredIsComparison, 10, 13, $"`{written} {value}` is a retired spelling; write `{replacement} {value}`"),
            (diagnostic.Code, diagnostic.Location.Line, diagnostic.Location.Column, diagnostic.Message));
        var fix = Assert.IsType<SourceFix>(diagnostic.Fix);
        Assert.Equal(($"Write `{replacement}`", false), (fix.Title, fix.OptIn));
        Assert.Equal(Module(fixedRow), Apply(source, fix));
        Assert.Equal((Module(fixedRow), 1), RetiredRowForms.Rewrite(source));
    }

    [Fact]
    public void ATransitionRow_WritesItsTargetWithEquals()
    {
        var source = """
            module Test.Lights

            union Light {
              Off
              On

              transitions {
                init Off
                Flip: Off => On

                verify "flip" {
                  Flip(Off) is On
                }
              }
            }
            """;
        var diagnostic = Assert.Single(Analyze(source), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal((DiagnosticCodes.RetiredIsComparison, 12, 17), (diagnostic.Code, diagnostic.Location.Line, diagnostic.Location.Column));
        Assert.Equal((source.Replace("Flip(Off) is On", "Flip(Off) == On", System.StringComparison.Ordinal), 1), RetiredRowForms.Rewrite(source));
    }

    [Theory]
    [InlineData("(\"yes\") == \"yes\"")]
    [InlineData("(\"yes\") != \"no\"")]
    [InlineData("(\"yes\") is { it(\"yes\") == \"yes\" }")]
    public void TheCurrentForms_AreNoError(string row) =>
        Assert.DoesNotContain(Analyze(Module(row)), d => d.Severity == DiagnosticSeverity.Error);

    internal static string Apply(string source, SourceFix fix)
    {
        var lines = source.Split('\n');
        int Offset(SourceLocation at) => lines.Take(at.Line - 1).Sum(line => line.Length + 1) + at.Column - 1;
        foreach (var change in fix.Changes.OrderByDescending(c => Offset(c.Start)))
            source = source[..Offset(change.Start)] + change.Replacement + source[Offset(change.End)..];
        return source;
    }
}
