using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class DeclaredCallTests
{
    [Fact]
    public void OnlyDeclaredMethodsMoveAndCommentsStayInOrder()
    {
        const string library = """
            module Rates
            pure Less(a: Integer, b: Integer): Integer { return a - b; verify "difference" { (4, 1) == 3 } }
            """;
        const string source = """
            module Use
            import Rates as R { Less }
            pure Twice(n: Integer): Integer { return n + n; verify "twice" { (3) == 6 } }
            pure Price(s: String): Integer {
              return s.Length.Less(1).Twice() + R.Less(s.Length, 1)
              verify "price" { ("abc") == 6 }
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(library), TrulicParser.Parse(source)]);
        var errors = analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).OrderBy(d => d.Location.Column);
        Assert.Equal(["TRULIC2230@5:19", "TRULIC2230@5:27"],
            errors.Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column}"));
        Assert.All(errors, d => Assert.Contains(d.Location.Column == 19 ? "Less" : "Twice", d.Message));

        var input = source.Replace(".Less(1)", ". /* before */ Less /* after */ (1)");
        var fixedSource = QualifierSpellingRewriter.Rewrite([library, input])[1];
        Assert.Equal(2, fixedSource.Applied);
        Assert.Equal(source.Replace("s.Length.Less(1).Twice()", "Twice(Less(s.Length, /* before */  /* after */ 1))"), fixedSource.Output);
        Assert.Equal(0, QualifierSpellingRewriter.Rewrite([library, fixedSource.Output])[1].Applied);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([TrulicParser.Parse(library), TrulicParser.Parse(fixedSource.Output)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void AmbiguousImportsGiveNoEdit()
    {
        const string source = """
            module Use
            import A
            import B
            pure Price(n: Integer): Integer { return n.Twice() }
            """;
        const string helper = "pure Twice(n: Integer): Integer { return n + n }";
        var result = QualifierSpellingRewriter.Rewrite(["module A\n" + helper, "module B\n" + helper, source]);
        Assert.Equal(new QualifierSpellingRewriter.RewriteResult(source, 0), result[2]);
    }
}
