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
    public void OnlyTheRecordedExampleCanSupplyASearchResult()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["html"]}}""");
        File.WriteAllText(Path.Combine(_root, "Fees.trulic"), """
            module Shop.Fees
            /// The fee in `cents`, see [the spec](https://example.com/spec).
            ///
            /// - first point
            pure Fee(input: String): Integer
              /// [Example link](https://example.com/rates) in `cents`. Use `a|b`. <a id="/functions/Fee/verify/1/row/2"></a>
              verify "rates" {
                ("a") == 12
                ("ab`c") == 11
              }
            { return 12 }
            """);
        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.Equal(1, exit);
        var html = File.ReadAllText(Path.Combine(_root, "docs", "generated", "index.html"));
        Assert.Single(html.Split('\n'), line => line.Contains("id=\"m-Shop.Fees/functions/Fee/verify/1/row/2\"", StringComparison.Ordinal));
        var rows = html.Split('\n').Where(line => line.StartsWith("<li><a id=\"m-Shop.Fees/functions/Fee/verify/", StringComparison.Ordinal))
            .Select(line => XElement.Parse(line)).ToList();
        Assert.Equal(new[] { "\"a\"", "\"ab`c\"" }, rows.Select(r => r.Element("a")!.Attribute("data-input")?.Value));
        Assert.Equal(new[] { "verified", "failed" }, rows.Select(r => r.Element("a")!.Attribute("data-result")?.Value));
        Assert.Equal(new[] { "verified", "failed" }, rows.Select(r => r.Element("span")!.Value));
        Assert.Equal(new[] { "\"a\"", "\"ab`c\"" }, rows.Select(r => r.Element("code")!.Value));
        Assert.Contains("<p>The fee in <code>cents</code>, see <a href=\"https://example.com/spec\">the spec</a>.</p>", html);
        Assert.Contains("<li>first point</li>", html);
        Assert.Contains("<a href=\"https://example.com/rates\">Example link</a> in <code>cents</code>. Use <code>a|b</code>.", html);
    }

    [Fact]
    public void RefusedCommandsRetainEveryArgument()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["markdown","html"]}}""");
        File.WriteAllText(Path.Combine(_root, "Orders.trulic"), """
            module Shop.Orders
            union Status {
              Draft
              Pending
              Done
              transitions {
                Pay(n: Integer): [Draft, Pending] => Done
                Pay(n: Integer, m: Integer): Pending => Draft
                Start: Draft => Pending
                verify "payments" {
                  Pay(Draft, 1) == Done
                  Pay(Done, 12345) rejects NotAllowed
                  Pay(Done, 67890) rejects NotAllowed
                  Pay(Draft, 1, 2) rejects NotAllowed
                  Pay(Pending, 1, 2) == Draft
                  Start(Draft) == Pending
                }
              }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(exit == 0, output);
        var html = File.ReadAllText(Path.Combine(_root, "docs", "generated", "index.html"));
        var rows = html.Split('\n').Where(line => line.StartsWith("<li><a id=\"m-Shop.Orders/unions/Status/verify/", StringComparison.Ordinal))
            .Select(line => XElement.Parse(line)).ToList();
        string[] calls = ["Pay(Draft, 1)", "Pay(Done, 12345)", "Pay(Done, 67890)", "Pay(Draft, 1, 2)", "Pay(Pending, 1, 2)", "Start(Draft)"];
        Assert.Equal(calls, rows.Select(row => row.Element("a")!.Attribute("data-input")!.Value));
        Assert.Equal(calls, rows.Select(row => row.Element("code")!.Value));
        const string warning = "<p class=\"gap\">This command has multiple signatures. The state table groups them by name. Check each example for the arguments used.</p>";
        var routes = html.Split("<section class=\"route\">").Skip(1).Select(part => part.Split("</section>")[0]).ToList();
        Assert.Equal(2, routes.Count);
        Assert.Single(routes, route => route.Contains("data-command=\"Pay\"") && route.Contains(warning));
        Assert.Single(routes, route => route.Contains("data-command=\"Start\"") && !route.Contains(warning));
        string[] refusals = ["Pay(Done, 12345) is not allowed while Done", "Pay(Done, 67890) is not allowed while Done",
            "Pay(Draft, 1, 2) is not allowed while Draft"];
        var md = File.ReadAllLines(Path.Combine(_root, "docs", "generated", "Shop.Orders.md"));
        Assert.Equal(refusals, md.Where(line => line.Contains("is not allowed while"))
            .Select(line => line.Split(" _(")[0].Trim()[2..].Replace("`", "")));
        Assert.Equal(refusals, rows.Skip(1).Take(3).Select(row => row.Value.Split("(assumed start)")[0].TrimEnd()));
    }

    [Fact]
    public void WholeRecordOverloadsHaveDistinctSearchDestinations()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["html"]}}""");
        File.WriteAllText(Path.Combine(_root, "Meter.trulic"), """
            module Shop.Meter
            shape Counter {
              Count: Integer
              transitions {
                Bump: _ => with { Count: Count + 1 }
                Bump(n: Integer): _ => with { Count: Count + n }
                verify "increments" {
                  Bump(Counter { Count: 1 }) is { Count: 2 }
                  Bump(Counter { Count: 1 }, 3) is { Count: 4 }
                }
              }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(exit == 0, output);
        var html = File.ReadAllText(Path.Combine(_root, "docs", "generated", "index.html"));
        var commands = html.Split('\n').Where(line => line.StartsWith("<tr><td><a id=", StringComparison.Ordinal))
            .Select(line => XElement.Parse(line).Descendants("a").Single()).ToList();
        Assert.Equal(new[] { "Bump/1", "Bump/2" }.Select(s => "m-Shop.Meter/shapes/Counter/command/" + s),
            commands.Select(a => a.Attribute("id")!.Value));
        Assert.Equal(new[] { "Bump", "Bump(n: Integer)" }, commands.Select(a => a.Attribute("data-command")?.Value));
    }

    [Fact]
    public void SameNameAndLabelKeepSeparateExamplesOnAFailedBuild()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["html","json"]}}""");
        foreach (var (module, op) in new[] { ("West", ">"), ("East", ">=") })
            File.WriteAllText(Path.Combine(_root, module + ".trulic"), $$"""
                module Shop.{{module}}
                /// The author expects 5 at 20.
                pure Fee(weight: Integer): Integer
                  verify "rates" {
                    (20) == 5
                    (30) == 12
                  }
                { return weight {{op}} 20 ? 12 : 5 }
                """);

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.Equal(1, exit);
        var html = File.ReadAllText(Path.Combine(_root, "docs", "generated", "index.html"));
        var lines = html.Split('\n');
        Assert.Equal(new[]
        {
            "20 == 5 failed — returned 12", "30 == 12 verified — returned 12",
            "20 == 5 verified — returned 5", "30 == 12 verified — returned 12",
        }, lines.Where(line => line.StartsWith("<li><a id=\"m-Shop.", StringComparison.Ordinal))
            .Select(line => XElement.Parse(line, LoadOptions.PreserveWhitespace).Value));
        Assert.Equal(2, lines.Count(line => line == "<aside class=\"author\"><strong>Author’s description</strong>"));
        foreach (var module in new[] { "East", "West" })
        {
            var id = $"m-Shop.{module}/functions/Fee/verify/1/row/";
            var expected = new[] { module == "East" ? "20 · failed" : "20 · verified", "30 · verified" };
            for (var i = 0; i < expected.Length; i++)
            {
                var anchor = id + (i + 1);
                Assert.Single(lines, line => line.Contains($"id=\"{anchor}\"", StringComparison.Ordinal));
                Assert.Single(lines, line => line.StartsWith("<tr>", StringComparison.Ordinal)
                    && line.Contains($"href=\"#{anchor}\">{expected[i]}</a>", StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public void TheCommandShowsItsOwnChecksAndRunsAndTheUnexercisedArrow()
    {
        var html = File.ReadAllText(Path.Combine(Build("Checks"), "index.html"));
        var routes = html.Split('\n').Where(line => line.StartsWith("<section class=\"route\">", StringComparison.Ordinal))
            .Select(line => XElement.Parse(line.Replace("<br>", "<br/>", StringComparison.Ordinal), LoadOptions.PreserveWhitespace)).ToArray();
        Assert.Equal(new[] { "Pay", "Close" }, routes.Select(route => route.Element("h4")!.Value));
        Assert.Equal(new[] { "Pay(n: Integer, s: String)", "Close" },
            routes.Select(route => route.Element("pre")!.Value));
        Assert.Equal(new[] { "Draft → Paid when n > 0", "Draft → Paid" },
            routes[0].Elements("p").Select(p => string.Concat(p.Nodes().TakeWhile(n => n is not XElement { Name.LocalName: "br" })
                .Select(n => n is XElement e ? e.Value : ((XText)n).Value))));
        Assert.Equal(new[] { "n > 0", "s != \"x\"", "Fault.Bad", "s != \"`\"", "Fault.Bad" },
            routes[0].Descendants("code").Select(e => e.Value));
        Assert.Equal(Enumerable.Range(1, 4).Select(n => $"#m-Demo.Checks/unions/State/verify/1/row/{n}"),
            routes[0].Descendants("a").Select(a => a.Attribute("href")!.Value));
        Assert.Equal("Draft → ClosedAllowed by the rule · no verified example", routes[1].Element("p")!.Value);
        Assert.Empty(routes[1].Descendants("a"));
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
        Assert.Equal("Author label · result proven — " + scope + " — forall (n)", XElement.Parse(claim + "</li>", LoadOptions.PreserveWhitespace).Value);
    }
}
