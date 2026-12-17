using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class DocsReviewRegressionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-doc-review-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Build(string fixture, string? literal = null)
    {
        Directory.CreateDirectory(_root);
        var source = File.ReadAllText(Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Cli.Tests", "TestData", "DocsReview", fixture + ".trulic.txt"));
        if (literal is not null)
            source = source.Replace("\"`\"", "\"" + literal + "\"", StringComparison.Ordinal).Replace("\"x\"", "\"x|y\"", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(_root, "Probe.trulic"), source);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["markdown","html","json"]}}""");
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(exit == 0, output);
        return Path.Combine(_root, "docs", "generated");
    }

    [Theory]
    [InlineData("`", "``")]
    [InlineData("``", "```")]
    [InlineData("`|``", "```")]
    public void CoverageChecks_PreserveLiteralRunsCellsAndEvidence(string literal, string fence)
    {
        var output = Build("Checks", literal);
        var md = File.ReadAllText(Path.Combine(output, "Demo.Checks.md"));
        var row = md.Split('\n').Single(l => l.StartsWith("| `Draft` |", StringComparison.Ordinal));
        string References(int first) => "\\[" + string.Join(", ", Enumerable.Range(first, 2).Select(i => $"[\"pay\", row {i}](Demo.Checks.md#/unions/State/verify/1/row/{i})")) + "\\]";
        Assert.Equal("| `Draft` | → `Paid` when `n > 0` `check s != \"x\\|y\" rejects Fault.Bad` " + References(1)
            + $"; → `Paid` {fence}check s != \"{literal.Replace("|", "\\|", StringComparison.Ordinal)}\" rejects Fault.Bad{fence} " + References(3)
            + " | → `Closed` (plain arrow; no row owed) |", row);
        var html = File.ReadAllText(Path.Combine(output, "index.html"));
        var htmlRow = html.Split('\n').Single(l => l.StartsWith("<tr><td><code>Draft</code>", StringComparison.Ordinal));
        string Links(int first) => "[" + string.Join(", ", Enumerable.Range(first, 2).Select(i => $"<a href=\"#m-Demo.Checks/unions/State/verify/1/row/{i}\">\"pay\", row {i}</a>")) + "]";
        Assert.Equal("<tr><td><code>Draft</code></td><td>→ <code>Paid</code> when <code>n &gt; 0</code> <code>check s != \"x|y\" rejects Fault.Bad</code> " + Links(1)
            + $"; → <code>Paid</code> <code>check s != \"{literal}\" rejects Fault.Bad</code> " + Links(3)
            + "</td><td>→ <code>Closed</code> (plain arrow; no row owed)</td></tr>", htmlRow);
        var parsed = XElement.Parse(htmlRow);
        Assert.Equal(3, parsed.Elements("td").Count());
        Assert.Equal(4, parsed.Descendants("a").Count());
        using var artifact = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "docs.json")));
        var union = artifact.RootElement.GetProperty("modules")[0].GetProperty("unions")[0];
        var checks = union.GetProperty("transitionCoverage").GetProperty("cells").EnumerateArray()
            .Single(c => c.GetProperty("state").GetString() == "Draft" && c.GetProperty("command").GetString() == "Pay")
            .GetProperty("arrows").EnumerateArray().SelectMany(a => a.GetProperty("checks").EnumerateArray()).ToArray();
        Assert.Equal(new[]
        {
            "#/unions/State/transitions/Pay/Draft-Paid/arrow/1/check/0",
            "#/unions/State/transitions/Pay/Draft-Paid/arrow/2/check/0",
        }, checks.Select(c => c.GetProperty("anchor").GetString()));
        Assert.Equal(union.GetProperty("transitionGraph").GetProperty("transitions").EnumerateArray()
            .Where(e => e.GetProperty("name").GetString() == "Pay")
            .SelectMany(e => e.GetProperty("checks").EnumerateArray()).Select(c => JsonSerializer.Serialize(c)), checks.Select(c => JsonSerializer.Serialize(c)));
    }

    [Theory]
    [InlineData("Dispatch", "Review.Dispatch", "check label == \"`priority`\" rejects Fault.Wrong")]
    [InlineData("Tick", "Test.Tick", "check note != \"`\" rejects Fault.Bad")]
    public void SavedChecks_PreserveTheirLiteralValue(string fixture, string module, string expected)
    {
        var output = Build(fixture);
        var html = File.ReadAllText(Path.Combine(output, "index.html"));
        var row = XElement.Parse(html.Split('\n').Single(l => l.StartsWith("<tr><td><code>Draft</code>", StringComparison.Ordinal)));
        Assert.Equal(2, row.Elements("td").Count());
        Assert.Equal(new[] { "Draft", fixture == "Dispatch" ? "Sent" : "Paid", expected }, row.Descendants("code").Select(c => c.Value));
        Assert.Equal(new[] { 1, 2 }.Select(i => $"#m-{module}/unions/State/verify/1/row/{i}"), row.Descendants("a").Select(a => a.Attribute("href")!.Value));
    }

    [Fact]
    public void ProvenValueComparisons_KeepCalleePreconditionsAndRejectionRows()
    {
        var output = Build("Scope");
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "docs.json")));
        var function = json.RootElement.GetProperty("modules")[0].GetProperty("functions").EnumerateArray().Single(f => f.GetProperty("name").GetString() == "Nonnegative");
        Assert.Equal("proven", function.GetProperty("forallClaims")[0].GetProperty("result").GetProperty("kind").GetString());
        Assert.Equal("verified", function.GetProperty("verifications")[0].GetProperty("result").GetProperty("kind").GetString());
        var md = File.ReadAllText(Path.Combine(output, "Review.Scope.md"));
        const string scope = "proved for every input in the stated scope; value comparisons assume applicable preconditions";
        Assert.Equal("- **result** _[proven]_ — " + scope + " — `forall (n)`", md.Split('\n').Single(l => l.Contains("**result**", StringComparison.Ordinal)));
        Assert.Equal(new[] { "Admit", "Nonnegative" }.Select(name =>
                $"  - <a id=\"/functions/{name}/verify/1/row/2\"></a>`-1` rejects Fault.Negative _[verified]_ — rejected"),
            md.Split('\n').Where(line => line.Contains("`-1` rejects", StringComparison.Ordinal)));
        var html = File.ReadAllText(Path.Combine(output, "index.html"));
        var claim = html.Split('\n').Single(l => l.Contains("<strong>result</strong>", StringComparison.Ordinal));
        Assert.Equal("result proven — " + scope + " — forall (n)", XElement.Parse(claim + "</li>", LoadOptions.PreserveWhitespace).Value);
    }
}
