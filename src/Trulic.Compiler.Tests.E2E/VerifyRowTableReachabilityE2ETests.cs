using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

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

    [Fact]
    public void EachRowAfterTheClosingRow_IsTRULIC2013_InTheRowAndInTheBody()
    {
        const string AfterWildcard = "Warning Table row 2 is unreachable because row 1 matches all cases";
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(Source)]);

        var warnings = analysis.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.UnreachableTableRow)
            .OrderBy(d => d.Location.Line)
            .Select(d => $"{d.Location.Line}:{d.Location.Column} {d.Severity} {d.Message}");

        Assert.Equal(
            [
                $"4:70 {AfterWildcard}",
                $"5:58 {AfterWildcard}",
                $"6:80 {AfterWildcard}",
                $"7:63 {AfterWildcard}",
                "8:84 Warning Table row 3 is unreachable because rows 1-2 cover every case",
                $"11:47 {AfterWildcard}",
            ],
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
