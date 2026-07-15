using System;
using System.IO;
using System.Linq;
using Trulic.Verification.Coverage;
using Xunit;

namespace Trulic.Verification.Tests.Coverage;

/// <summary>
/// Source-level coverage: pins the join between the runtime branch path
/// (recorded per verify row) and the emission-time branch table. The
/// partial-coverage fixture is the alignment test — if the emitter's branch
/// ids and the table ever drifted, hits would land on the wrong arms and the
/// exact per-line assertions here would fail.
/// </summary>
public class TrulicCoverageTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-coverage-").FullName;

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    private VerifyRun RunSource(string fileName, string source)
    {
        var path = Path.Combine(_dir, fileName);
        File.WriteAllText(path, source);
        return VerifyRunner.RunFiles(new[] { path });
    }

    // Line numbers are load-bearing: assertions below reference them.
    private const string PartialSource = """
        module Test.CoveragePartial

        pure Classify(n: Integer): String
          verify "one arm" {
            (10) == "big"
          }
        {
          return match n {
            >= 10 => "big"
            >= 0 => "small"
            _ => "negative"
          };
        }
        """;

    [Fact]
    public void PartiallyVerifiedMatch_ReportsExactlyTheTakenArm()
    {
        var run = RunSource("Partial.trulic", PartialSource);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);

        var coverage = TrulicCoverage.Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables);
        var fn = Assert.Single(coverage);
        Assert.Equal("Test.CoveragePartial.Classify", fn.Target);

        // Full line map — every executable line, not a sample. Line 8 is the
        // match decision (1 of 3 outcomes taken), line 9 the taken arm,
        // lines 10-11 the untaken arms.
        var byLine = fn.Lines.ToDictionary(l => l.Line);
        Assert.Equal(new[] { 8, 9, 10, 11 }, fn.Lines.Select(l => l.Line));

        Assert.True(byLine[8].IsBranchLine);
        Assert.Equal(1, byLine[8].Hits);
        Assert.Equal(1, byLine[8].CoveredOutcomes);
        Assert.Equal(3, byLine[8].TotalOutcomes);

        Assert.Equal(1, byLine[9].Hits);
        Assert.Equal(0, byLine[10].Hits);
        Assert.Equal(0, byLine[11].Hits);
        Assert.All(new[] { 9, 10, 11 }, l => Assert.False(byLine[l].IsBranchLine));
    }

    [Fact]
    public void ExecutedRows_CarryTheRawBranchPath()
    {
        var run = RunSource("Partial.trulic", PartialSource);

        var row = Assert.Single(run.Results, r => r.State == VerificationState.Verified);
        var step = Assert.Single(row.BranchPath!);
        // One match decision (branch id 0), first arm (outcome 0).
        Assert.Equal(new BranchStep(0, 0), step);
    }

    [Fact]
    public void CoberturaReport_PinsTheWholeDocument()
    {
        var run = RunSource("Partial.trulic", PartialSource);
        var coverage = TrulicCoverage.Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables);

        var xml = CoberturaExporter.ToCoberturaXml(coverage, _dir);

        // Whole-output pin (with the machine-specific sources root
        // normalized): any change to structure, attributes, rates, or line
        // rows is an intentional, reviewed diff — not a silent mutation.
        var expected = """
            <?xml version="1.0" encoding="utf-8"?>
            <coverage line-rate="0.5" branch-rate="0.3333" lines-covered="2" lines-valid="4" branches-covered="1" branches-valid="3" complexity="0" version="trulic" timestamp="0">
              <sources>
                <source>SOURCES_ROOT</source>
              </sources>
              <packages>
                <package name="Test.CoveragePartial" line-rate="0.5" branch-rate="0.3333" complexity="0">
                  <classes>
                    <class name="Test.CoveragePartial.Classify" filename="Partial.trulic" line-rate="0.5" branch-rate="0.3333" complexity="0">
                      <methods />
                      <lines>
                        <line number="8" hits="1" branch="true" condition-coverage="33% (1/3)" />
                        <line number="9" hits="1" branch="false" />
                        <line number="10" hits="0" branch="false" />
                        <line number="11" hits="0" branch="false" />
                      </lines>
                    </class>
                  </classes>
                </package>
              </packages>
            </coverage>
            """.Replace("SOURCES_ROOT", _dir, StringComparison.Ordinal).ReplaceLineEndings("\n");

        Assert.Equal(expected, xml.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void IfAndTable_ReportPerOutcomeCoverage()
    {
        // An if statement with only the then-branch exercised, and a table
        // with two of three rows exercised: condition coverage must count
        // outcomes per decision, and untaken outcome lines must stay at 0.
        var run = RunSource("Mixed.trulic", """
            module Test.CoverageMixed

            pure Cap(n: Integer): Integer
              verify "then only" {
                (15) == 10
              }
            {
              if (n > 10) {
                return 10;
              }
              return n;
            }

            pure Fee(zone: Integer): Integer
              verify "two rows" {
                (1) == 5
                (2) == 5
              }
            {
              return table (zone) {
                (1) => 5
                (2) => 5
                (_) => 12
              };
            }
            """);
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);

        var coverage = TrulicCoverage.Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables);

        var cap = coverage.Single(f => f.Target == "Test.CoverageMixed.Cap");
        var capByLine = cap.Lines.ToDictionary(l => l.Line);
        // Line 8: if decision — then taken, implicit else never taken (the
        // lone verify input 15 satisfies n > 10), so 1 of 2 outcomes.
        Assert.Equal(1, capByLine[8].CoveredOutcomes);
        Assert.Equal(2, capByLine[8].TotalOutcomes);
        Assert.Equal(1, capByLine[9].Hits);   // return 10; inside then
        Assert.Equal(0, capByLine[11].Hits);  // return n; only reachable via else

        var fee = coverage.Single(f => f.Target == "Test.CoverageMixed.Fee");
        var feeByLine = fee.Lines.ToDictionary(l => l.Line);
        // Line 20: table decision — rows 1 and 2 taken, wildcard row not.
        Assert.Equal(2, feeByLine[20].CoveredOutcomes);
        Assert.Equal(3, feeByLine[20].TotalOutcomes);
        Assert.Equal(1, feeByLine[21].Hits);
        Assert.Equal(1, feeByLine[22].Hits);

        Assert.Equal(0, feeByLine[23].Hits);
    }
}
