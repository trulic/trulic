using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Tests for TRX and JUnit XML exporters that <c>compile verify --logger</c>
/// drives (ADR-0002 amendment). They replace xUnit's TRX/JUnit output
/// directly from the unified-runtime's <see cref="VerificationResult"/>
/// records, so CI integrations (Azure DevOps Test Results, GitHub Actions
/// test-summary, etc.) keep working post-cutover.
/// </summary>
public class ResultExportersTests
{
    private static readonly IReadOnlyList<VerificationResult> SampleResults = new[]
    {
        new VerificationResult("Order_Submit_HappyPath", "examples/Core.trulic", 10, 5,
            VerificationState.Verified, Message: "Submit", Actual: null, Expected: null, TraceHashes: null),
        new VerificationResult("Order_Submit_NegativeTotal_Rejects", "examples/Core.trulic", 20, 5,
            VerificationState.Failed, Message: "wrong rejection", Actual: "InvalidPayment", Expected: "NegativeTotal", TraceHashes: null),
        new VerificationResult("Money_Add_Refused", "stdlib/Money.trulic", 30, 5,
            VerificationState.Refused, Message: "Decimal rounding refused", Actual: null, Expected: null, TraceHashes: null),
        new VerificationResult("Stuck_Verify", "examples/Slow.trulic", 40, 5,
            VerificationState.Unverified, Message: "Timeout", Actual: null, Expected: null, TraceHashes: null),
    };

    [Fact]
    public void Trx_Export_Produces_Valid_Xml_With_Run_And_Definitions_Sections()
    {
        var trx = TrxExporter.ToTrx(SampleResults);
        var doc = XDocument.Parse(trx);

        Assert.NotNull(doc.Root);
        Assert.Equal("TestRun", doc.Root!.Name.LocalName);
        Assert.Contains(doc.Descendants().Select(d => d.Name.LocalName), n => n == "Results");
        Assert.Contains(doc.Descendants().Select(d => d.Name.LocalName), n => n == "TestDefinitions");
    }

    [Fact]
    public void Trx_Export_Encodes_Each_Result_State_With_CLI_Aligned_Outcome()
    {
        var trx = TrxExporter.ToTrx(SampleResults);
        var doc = XDocument.Parse(trx);
        var ns = doc.Root!.Name.Namespace;

        var byOutcome = doc.Descendants(ns + "UnitTestResult")
            .GroupBy(e => (string?)e.Attribute("outcome"))
            .ToDictionary(g => g.Key!, g => g.Count());

        // Verified → Passed; Failed + Unverified → Failed (CLI-failure);
        // Refused → NotExecuted (warning-level per ADR-0002).
        Assert.Equal(1, byOutcome["Passed"]);
        Assert.Equal(2, byOutcome["Failed"]);        // Failed + Unverified
        Assert.Equal(1, byOutcome["NotExecuted"]);   // Refused
    }

    [Fact]
    public void Trx_Summary_Counters_Match_Per_Test_Outcomes()
    {
        // The per-test outcome and the summary must agree on Refused:
        // marking it Failed per test while counting it notExecuted in the
        // summary leaves the TRX internally inconsistent and breaks CI
        // builds on refusals.
        var trx = TrxExporter.ToTrx(SampleResults);
        var doc = XDocument.Parse(trx);
        var ns = doc.Root!.Name.Namespace;
        var counters = doc.Descendants(ns + "Counters").Single();

        Assert.Equal("4", (string?)counters.Attribute("total"));
        Assert.Equal("1", (string?)counters.Attribute("passed"));
        Assert.Equal("2", (string?)counters.Attribute("failed"));        // Failed + Unverified
        Assert.Equal("1", (string?)counters.Attribute("notExecuted"));   // Refused only
    }

    [Fact]
    public void Trx_Summary_Outcome_Is_Passed_When_Only_Refusals_Present()
    {
        // Refused must NOT flip TRX summary to Failed — matches the CLI
        // policy where refused is warning-level and exit code stays 0.
        var refusalsOnly = new[]
        {
            new VerificationResult("OK", "f.trulic", 1, 1, VerificationState.Verified),
            new VerificationResult("Skipped", "f.trulic", 2, 1, VerificationState.Refused, Message: "decimal rounding"),
        };

        var trx = TrxExporter.ToTrx(refusalsOnly);
        var doc = XDocument.Parse(trx);
        var ns = doc.Root!.Name.Namespace;
        var summary = doc.Descendants(ns + "ResultSummary").Single();

        Assert.Equal("Passed", (string?)summary.Attribute("outcome"));
    }

    [Fact]
    public void JUnit_Export_Produces_Valid_Xml_With_TestSuite_And_TestCases()
    {
        var junit = JUnitExporter.ToJUnitXml(SampleResults);
        var doc = XDocument.Parse(junit);

        Assert.NotNull(doc.Root);
        Assert.Equal("testsuite", doc.Root!.Name.LocalName);
        var cases = doc.Descendants("testcase").ToList();
        Assert.Equal(4, cases.Count);
    }

    [Fact]
    public void JUnit_Export_Encodes_Failed_And_Skipped_Distinctly()
    {
        var junit = JUnitExporter.ToJUnitXml(SampleResults);
        var doc = XDocument.Parse(junit);

        // Failed/Unverified → <failure>; Refused → <skipped>; Verified → no child
        var withFailure = doc.Descendants("testcase").Count(tc => tc.Element("failure") is not null);
        var withSkipped = doc.Descendants("testcase").Count(tc => tc.Element("skipped") is not null);

        Assert.Equal(2, withFailure);  // Failed + Unverified
        Assert.Equal(1, withSkipped);  // Refused
    }

    [Fact]
    public void JUnit_Export_TestSuite_Counts_Match_Result_Counts()
    {
        var junit = JUnitExporter.ToJUnitXml(SampleResults);
        var doc = XDocument.Parse(junit);
        var root = doc.Root!;

        Assert.Equal("4", (string?)root.Attribute("tests"));
        Assert.Equal("2", (string?)root.Attribute("failures"));
        Assert.Equal("1", (string?)root.Attribute("skipped"));
    }

    [Fact]
    public void Empty_Results_Produce_Valid_Empty_Documents()
    {
        var trx = TrxExporter.ToTrx(System.Array.Empty<VerificationResult>());
        var junit = JUnitExporter.ToJUnitXml(System.Array.Empty<VerificationResult>());

        Assert.NotNull(XDocument.Parse(trx).Root);
        Assert.NotNull(XDocument.Parse(junit).Root);
    }
}
