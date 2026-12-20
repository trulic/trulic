using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public sealed class ListReadTests
{
    [Fact]
    public void DirectReadsRequireAnAuthorDecisionAtEachIndex()
    {
        const string source = """
            module Test.Read
            type Rows: List<List<Integer>>
            pure Pick(xs: Rows, i: Integer): Integer {
              return xs[i].filter(n => n > 0)[0]
              verify "first" { ([[1]], 0) == [1][0] }
            }
            error Gap { Bad(Value: Integer) }
            shape Box {
              N: Integer
              check N != 7 rejects Gap.Bad([0][N])
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var errors = analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .OrderBy(d => d.Location.Line).ThenBy(d => d.Location.Column).ToArray();
        Assert.Equal([new SourceLocation(4, 12), new SourceLocation(4, 34),
            new SourceLocation(5, 37), new SourceLocation(10, 35)],
            errors.Select(d => d.Location));
        Assert.All(errors, d =>
        {
            Assert.Equal("TRULIC2213", d.Code);
            Assert.Equal("Use `.get(i)` to read a list element. Handle `Some` and `None`.", d.Message);
            Assert.Equal(1, d.Length);
            Assert.Null(d.Fix);
        });
    }
}
