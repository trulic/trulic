using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Trulic.Cli.Commands;
using Trulic.Testing;
using Xunit;

namespace Trulic.Cli.Tests;

public sealed partial class GuideStatementTests
{
    private void WriteProject(string source, string settings = "{}")
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), settings);
        File.WriteAllText(Path.Combine(_root, "Rule.trulic"), source);
    }

    private static string Example(string guide, string language = "trulic emit")
    {
        var text = File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "docs", "guide", guide + ".md")).ReplaceLineEndings("\n");
        var blocks = Regex.Matches(text, $"^```{language}\n(.*?)^```", RegexOptions.Multiline | RegexOptions.Singleline);
        return Assert.Single(blocks.Cast<Match>()).Groups[1].Value;
    }

    private JsonElement ReadDocumentation() =>
        JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(_root, "docs", "generated", "docs.json")));

    [Theory]
    [InlineData(true, 3, 0)]
    [InlineData(false, 2, 1)]
    public void FullBranchCoverageCanMissThePriceAtTheLimit(bool includeLimit, int hits, int expectedExit)
    {
        var rule = Printed("coverage", "Shop.Freight");
        WriteProject(includeLimit ? rule : rule.Replace("        (20) == 5\n", "", StringComparison.Ordinal));
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--report", "cobertura=coverage.xml");
        Assert.Equal(expectedExit, exit);
        var report = XDocument.Load(Path.Combine(_root, "coverage.xml")).Root!;
        Assert.Equal(1, (int)report.Attribute("lines-valid")!);
        Assert.Equal(1, (int)report.Attribute("lines-covered")!);
        Assert.Equal(2, (int)report.Attribute("branches-valid")!);
        Assert.Equal(2, (int)report.Attribute("branches-covered")!);
        var line = Assert.Single(report.Descendants("line"));
        Assert.Equal("100% (2/2)", (string?)line.Attribute("condition-coverage"));
        Assert.Equal(hits, (int)line.Attribute("hits")!);
        if (!includeLimit)
            Assert.Contains("ERR TRULIC3017 Rule.trulic(4,12): The checks missed a change to 'Shop.Freight.Cost'", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 0)]
    public void TheReturnRuleHasThreePathsAndSixOutcomes(int limit, int expectedExit)
    {
        var settings = Example("complexity", "json").Replace("\"max\": 2", $"\"max\": {limit}", StringComparison.Ordinal);
        WriteProject(Example("complexity"), settings);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--report", "cobertura=coverage.xml");
        Assert.Equal(expectedExit, exit);
        if (expectedExit == 1)
            Assert.Contains("ERR TRULIC3023 Rule.trulic(3,1): Function 'Shop.ReturnWindow.Eligible' has cyclomatic complexity 3, above the configured maximum of 2.", output, StringComparison.Ordinal);
        else
            Assert.DoesNotContain("TRULIC3023", output, StringComparison.Ordinal);
        var rule = Assert.Single(XDocument.Load(Path.Combine(_root, "coverage.xml")).Descendants("class"));
        Assert.Equal("Shop.ReturnWindow.Eligible", (string?)rule.Attribute("name"));
        Assert.Equal(3, (int)rule.Attribute("complexity")!);
        var condition = Assert.Single(rule.Descendants("line"), line => (bool)line.Attribute("branch")!);
        Assert.Equal("100% (6/6)", (string?)condition.Attribute("condition-coverage"));
    }

    [Fact]
    public void PickupSettingsCompareEnginesAndReportComplexityWithoutFailingTheBuild()
    {
        WriteProject(Example("configuration"), Example("configuration", "json"));
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(exit == 0, output);
        Assert.Contains("WRN TRULIC3023 Rule.trulic(3,1): Function 'Shop.PickupFee.Fee' has cyclomatic complexity 2, above the configured maximum of 1.", output, StringComparison.Ordinal);
        Assert.Contains("Exploration: 100/100 inputs, seed 42, engines both, 0 failures.", output, StringComparison.Ordinal);
        var module = Assert.Single(ReadDocumentation().GetProperty("modules").EnumerateArray());
        var owner = Assert.Single(module.GetProperty("outcomeOwners").EnumerateArray());
        Assert.Equal("Shop.PickupFee.Fee", owner.GetProperty("target").GetString());
        Assert.Equal(2, owner.GetProperty("cc").GetInt32());
    }

    [Theory]
    [InlineData("false", 0, "passed", "verified")]
    [InlineData("true", 1, "failed", "failed")]
    public void DispatchRequirementTracksTheBlockAndEachRow(string expected, int expectedExit, string outcome, string verdict)
    {
        var source = Example("json").Replace("(false) == false", $"(false) == {expected}", StringComparison.Ordinal);
        WriteProject(source, """{"docs":{"formats":["markdown","json"]}}""");
        Assert.Equal(expectedExit, CliCommandHarness.RunIn<CompileCommand>(_root, "compile").ExitCode);
        var report = ReadDocumentation();
        Assert.Equal(outcome, report.GetProperty("build").GetProperty("outcome").GetString());
        var requirement = Assert.Single(report.GetProperty("requirements").EnumerateArray());
        Assert.Equal("dispatch-ready", requirement.GetProperty("id").GetString());
        var link = Assert.Single(requirement.GetProperty("fulfilledBy").EnumerateArray());
        Assert.Equal("Shop.Dispatch", link.GetProperty("module").GetString());
        Assert.Equal("CanSend", link.GetProperty("function").GetString());
        Assert.Equal("pack before dispatch", link.GetProperty("verification").GetString());
        Assert.Equal(verdict, link.GetProperty("result").GetProperty("kind").GetString());

        var module = Assert.Single(report.GetProperty("modules").EnumerateArray());
        var function = Assert.Single(module.GetProperty("functions").EnumerateArray());
        var block = Assert.Single(function.GetProperty("verifications").EnumerateArray());
        Assert.Equal(link.GetProperty("verification").GetString(), block.GetProperty("name").GetString());
        Assert.Equal(verdict, block.GetProperty("result").GetProperty("kind").GetString());
        Assert.Equal([verdict, "verified"], block.GetProperty("assertions").EnumerateArray()
            .Select(row => row.GetProperty("example").GetProperty("result").GetProperty("kind").GetString()));
    }
}
