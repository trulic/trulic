using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config.ConfigSeverityPolicy;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class TableRowWidthTests
{
    [Theory]
    [InlineData("", "_", "Table row has 1 cell, but the table has 0 columns.")]
    [InlineData("a", "", "Table row has 0 cells, but the table has 1 column.")]
    [InlineData("a", "_, _", "Table row has 2 cells, but the table has 1 column.")]
    [InlineData("a, b", "_", "Table row has 1 cell, but the table has 2 columns.")]
    [InlineData("a, b", "_, _, _", "Table row has 3 cells, but the table has 2 columns.")]
    public void WrongWidth_ReportsBothCountsAtTheRow(string columns, string cells, string message)
    {
        var source = $$"""
            module Test.Tables
            pure Pick(a: Boolean, b: Boolean): Integer
              verify "output" { (true, false) == 1 }
            {
              return table ({{columns}}) {
                ({{cells}}) => 1
              };
            }
            """;

        AssertWidthError(Assert.Single(Errors(source)), message, 6);
    }

    [Fact]
    public void WrongWidth_ReportsEveryRowIncludingRowsAfterTheCatchAll()
    {
        var errors = Errors("""
            module Test.Tables
            pure Pick(a: Boolean, b: Boolean): Integer
              verify "output" { (true, false) == 0 }
            {
              return table (a, b) {
                (_, _) => 0
                (true) => 1
                (true, false, _) => 2
              };
            }
            """);

        Assert.Collection(errors,
            error => AssertWidthError(error, "Table row has 1 cell, but the table has 2 columns.", 7),
            error => AssertWidthError(error, "Table row has 3 cells, but the table has 2 columns.", 8));
    }

    [Fact]
    public void WrongWidth_IsNonOverridable()
    {
        const string code = DiagnosticCodes.TableRowWidthMismatch;
        Assert.StartsWith("TRULIC2", code, StringComparison.Ordinal);
        Assert.False(ConfigSeverityPolicyFunctions.IsOverridable(2, code));
    }

    private static void AssertWidthError(Diagnostic diagnostic, string message, int line)
    {
        Assert.Equal(DiagnosticCodes.TableRowWidthMismatch, diagnostic.Code);
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(new SourceLocation(line, 5), diagnostic.Location);
    }

    private static Diagnostic[] Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToArray();
}
