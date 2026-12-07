using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A table in a function's <c>verify</c> row drops each row after its closing
/// row, as a table in the body does, so <c>TRULIC2013</c> reports each such row
/// there too (#1518). The rows still run with the rows that stay.
/// </summary>
public class VerifyRowTableReachabilityE2ETests
{
    private const string Source = """
        module Test.RowTables

        pure F(n: Integer): Integer
          verify "expectation" { (1) == match 5 { x => table (x) { (_) => 1, (3) => 2 } } }
          verify "input" { (match 5 { x => table (x) { (_) => 1, (3) => 2 } }) == 1 }
          verify "nested" { (1) == match 5 { x => match x { y => table (y) { (_) => 1, (3) => 2 } } } }
          verify "lambda" { (1) == [5].map(x => table (x) { (_) => 1, (3) => 2 }).Length }
          verify "cover" { (1) == match true { b => table (b) { (true) => 1, (false) => 2, (_) => 3 } } }
          verify "live" { (2) == match 3 { x => table (x) { (3) => 2, (_) => 1 } } }
        {
          return match n { x => table (x) { (_) => x, (3) => 2 } };
        }
        """;

    /// <summary>The warning on the row <paramref name="row"/> spells on
    /// <paramref name="line"/>, at the column the source puts it.</summary>
    private static string Dead(int line, string row, int index, string reason)
    {
        var text = Source.Split('\n')[line - 1].TrimEnd('\r');
        var column = text.IndexOf(row, StringComparison.Ordinal) + 1;
        Assert.True(column > 0, $"line {line} spells no `{row}`");
        return $"{line}:{column} Warning Table row {index} is unreachable because {reason}";
    }

    [Fact]
    public void EachRowAfterTheClosingRow_IsTRULIC2013_InTheRowAndInTheBody()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(Source)]);

        var warnings = analysis.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.UnreachableTableRow)
            .Select(d => $"{d.Location.Line}:{d.Location.Column} {d.Severity} {d.Message}")
            .Order(StringComparer.Ordinal);

        Assert.Equal(
            new[]
            {
                Dead(4, "(3) => 2", 2, "row 1 matches all cases"),
                Dead(5, "(3) => 2", 2, "row 1 matches all cases"),
                Dead(6, "(3) => 2", 2, "row 1 matches all cases"),
                Dead(7, "(3) => 2", 2, "row 1 matches all cases"),
                Dead(8, "(_) => 3", 3, "rows 1-2 cover every case"),
                Dead(11, "(3) => 2", 2, "row 1 matches all cases"),
            }.Order(StringComparer.Ordinal),
            warnings);
    }

    [Fact]
    public void TheRows_RunWithTheRowsThatStay()
    {
        var rows = ListSlotElementGridTests.RunRows([Source], withActual: true);

        Assert.Equal(
            ["expectation: Pass", "input: Pass", "nested: Pass", "lambda: Pass", "cover: Pass", "live: Pass"],
            rows);
    }
}
