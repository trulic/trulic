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
    public void Trx_Export_Encodes_Each_Result_State_Distinctly()
    {
        var trx = TrxExporter.ToTrx(SampleResults);
        var doc = XDocument.Parse(trx);
        var ns = doc.Root!.Name.Namespace;

        var unitTestResults = doc.Descendants(ns + "UnitTestResult").ToList();

        Assert.Equal(4, unitTestResults.Count);
        // Verified → "Passed"; Failed/Unverified → "Failed" (TRX has no
        // four-state vocabulary so collapse to its binary plus the message
        // detail surfaces the actual state).
        var outcomes = unitTestResults
            .Select(e => (string?)e.Attribute("outcome"))
            .ToList();
        Assert.Contains("Passed", outcomes);
        Assert.Contains("Failed", outcomes);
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
