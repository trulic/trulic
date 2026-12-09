using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Testing;
using Trulic.Verification.Coverage;
using Xunit;
using Trulic.Compiler.Lowering;

namespace Trulic.Verification.Tests.Coverage;

public class ExternMetadataCoverageTests
{
    public static IEnumerable<object[]> Cells =>
        from kind in Enum.GetValues<FunctionKind>()
        from checks in new[] { false, true }
        from state in Enum.GetValues<VerificationState>()
        from rejected in checks ? new[] { false, true } : new[] { false }
        select new object[] { kind, checks, state, rejected };

    [Theory]
    [MemberData(nameof(Cells))]
    public void SourceOwnersAgreeWithoutInventingHostEvidence(FunctionKind kind, bool checks, VerificationState state, bool rejected)
    {
        Assert.Equal(new[] { "Contextual", "Extern", "Pure" }, Enum.GetNames<FunctionKind>().Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "Failed", "Refused", "Unverified", "Verified" }, Enum.GetNames<VerificationState>().Order(StringComparer.Ordinal));
        Assert.Equal(36, Cells.Count());
        var external = kind == FunctionKind.Extern;
        var source = $$"""
            {{(external ? "extern module Test.Metadata impl \"Host.impl.cs\"" : "module Test.Metadata")}}
            error Fault { Bad }
            {{(external ? "" : "type Pick: Integer check value >= 1 rejects Fault.Bad verify \"alias\" { (1) == 1 }")}}
            {{kind.ToString().ToLowerInvariant()}} Pick(n: Integer): {{(external ? "Result<Integer, Fault>" : "Integer")}}
              {{(!external && checks ? "rejects Fault" : "")}}
              {{(checks ? "check n >= 1 rejects Fault.Bad" : "")}}
              verify "row" { (1) == 1 {{(checks ? "\n (0) rejects Fault.Bad" : "")}} }
              {{(external ? "" : "{ return if (n > 0) { n } else { 0 }; }")}}
            """;
        var module = TrulicParser.Parse(source);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var expected = external ? checks ? new[] { "Test.Metadata.Pick" } : Array.Empty<string>()
            : new[] { "Test.Metadata.Pick", "check:Test.Metadata.Pick" };
        var call = new CallRecord("Test.Metadata.Pick", [rejected ? "0" : "1"], [], checks ? 1 : 0,
            !external && !rejected, 0, rejected ? Trulic.Runtime.Internal.Verification.CallExit.Rejected : Trulic.Runtime.Internal.Verification.CallExit.Returned,
            rejected ? "Bad" : "1", 0, 0);
        var rows = new[] { new VerificationResult("row", "Metadata.trulic", 1, 1, state,
            TargetFunction: "Test.Metadata.Pick", Calls: [call], Subject: new CallSpan(0, 1)) };
        var coverage = TrulicCoverage.Compute([module], ["Metadata.trulic"], rows, new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(), semantic: analysis);
        Assert.Equal(expected, coverage.Select(c => c.Target).Order(StringComparer.Ordinal));
        using var json = System.Text.Json.JsonDocument.Parse(DocRender.Json([module], analysis));
        Assert.Equal(expected, json.RootElement.GetProperty("modules")[0].GetProperty("outcomeOwners").EnumerateArray()
            .Select(o => o.GetProperty("target").GetString()).Order(StringComparer.Ordinal));
        var xml = XDocument.Parse(CoberturaExporter.ToCoberturaXml(coverage, System.IO.Directory.GetCurrentDirectory()));
        var classes = xml.Descendants("class").ToArray();
        Assert.Equal(expected, classes.Select(c => (string)c.Attribute("name")!).Order(StringComparer.Ordinal));
        Assert.Equal(coverage.Sum(c => c.CyclomaticComplexity), (int)xml.Root!.Attribute("complexity")!);
        foreach (var package in xml.Descendants("package"))
            Assert.Equal(package.Descendants("class").Sum(c => (int)c.Attribute("complexity")!), (int)package.Attribute("complexity")!);
        if (!external)
        {
            Assert.All(coverage, c => Assert.False(c.IsMetadataOnly));
            return;
        }
        Assert.All(coverage, c =>
        {
            Assert.True(c.IsMetadataOnly);
            Assert.Equal(1, c.CyclomaticComplexity);
            Assert.Empty(c.Lines);
            Assert.Empty(c.Outcomes);
            Assert.Empty(c.Runs);
            Assert.Empty(c.UnmetObligations());
            Assert.Equal(0, c.RowsThatRanBody);
            Assert.Equal(new EvidenceMix(0, 0, 0, 0, 0, 0), c.Mix);
            Assert.Empty(CallerRows.Quotes(c, [module]));
        });
        Assert.Empty(OutcomeObligationRule.Check([module], coverage));
        Assert.All(classes, c => Assert.Equal(new XElement("class",
            new XAttribute("name", "Test.Metadata.Pick"), new XAttribute("filename", "Metadata.trulic"),
            new XAttribute("line-rate", "1"), new XAttribute("branch-rate", "1"), new XAttribute("complexity", 1),
            new XElement("methods"), new XElement("lines")).ToString(), c.ToString()));
        Assert.Equal(new[] { 0, 0, 0, 0 }, new[] { "lines-covered", "lines-valid", "branches-covered", "branches-valid" }
            .Select(name => (int)xml.Root.Attribute(name)!));
        var expectedClasses = checks ? new[] { new XElement("class",
            new XAttribute("name", "Test.Metadata.Pick"), new XAttribute("filename", "Metadata.trulic"),
            new XAttribute("line-rate", "1"), new XAttribute("branch-rate", "1"), new XAttribute("complexity", 1),
            new XElement("methods"), new XElement("lines")) } : Array.Empty<XElement>();
        var expectedPackages = checks ? new[] { new XElement("package", new XAttribute("name", "Test.Metadata"),
            new XAttribute("line-rate", "1"), new XAttribute("branch-rate", "1"), new XAttribute("complexity", 1),
            new XElement("classes", expectedClasses)) } : Array.Empty<XElement>();
        var expectedRoot = new XElement("coverage", new XAttribute("line-rate", "1"), new XAttribute("branch-rate", "1"),
            new XAttribute("lines-covered", 0), new XAttribute("lines-valid", 0), new XAttribute("branches-covered", 0),
            new XAttribute("branches-valid", 0), new XAttribute("complexity", checks ? 1 : 0),
            new XAttribute("version", "trulic"), new XAttribute("timestamp", 0),
            new XElement("sources", new XElement("source", System.IO.Directory.GetCurrentDirectory())),
            new XElement("packages", expectedPackages));
        Assert.Equal(expectedRoot.ToString(), xml.Root.ToString());
    }
}
