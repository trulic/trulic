using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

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
    public void SettledRefundHasNoBranchOutcomesToCover()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["markdown","html"]}}""");
        File.WriteAllText(Path.Combine(_root, "Refunds.trulic"), """
            module Refunds
            pure Eligible(days: Integer): Boolean {
              return days <= 14 [#Window]
              verify "refund window" {
                (14) == true [#Window]
                (15) == false
              }
            }
            [#Window]: "How long can a customer claim a refund?" {
              decision "Accept a claim through day 14."
              date "2026-12-12"
              because "The contract includes the last day."
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(exit == 0, output);
        foreach (var file in new[] { "Refunds.md", "index.html" })
        {
            var page = File.ReadAllText(Path.Combine(_root, "docs", "generated", file));
            Assert.Contains(" · Settled ", page);
            var lines = page.Split('\n').Where(line => line.StartsWith("- **Outcomes:**", StringComparison.Ordinal)
                || line.StartsWith("<li><strong>Outcomes:</strong>", StringComparison.Ordinal)
                || line.StartsWith("**Evidence:**", StringComparison.Ordinal)
                || line.StartsWith("<p><strong>Evidence:</strong>", StringComparison.Ordinal));
            var evidence = lines.Select(line => Regex.Replace(line, "<[^>]*>", "").Replace("**", "").TrimStart('-', ' '));
            var expected = new[] { "Outcomes: no branch outcomes to cover", "Evidence: no branch outcomes to cover · CC 1",
                "Evidence: no branch outcomes to cover · CC 1" };
            Assert.Equal(expected, evidence.TakeLast(3));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BusinessShowsTheBoundaryAndOnlyCreditsAnActualRun(bool pinned)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["html","markdown"]}}""");
        File.WriteAllText(Path.Combine(_root, "Fees.trulic"), $$"""
            module Depot
            /// Always charge 99.
            pure DailyRate(unitCount: Integer): Integer
            {
              return unitCount > 20 ? 12 : 5

              verify "rates" {
                (10) == 5
                {{(pinned ? "(20) == 5" : "")}}
                (30) == 12
              }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(exit == (pinned ? 0 : 1), output);
        var html = File.ReadAllText(Path.Combine(_root, "docs", "generated", "index.html"));
        var markdown = File.ReadAllLines(Path.Combine(_root, "docs", "generated", "Depot.md"));
        Assert.Equal(pinned ? Array.Empty<string>() : ["- The checks missed a change · `> -> >=` · What result does the policy require? `(20) == ___`"],
            markdown.Where(line => line.StartsWith("- The checks missed", StringComparison.Ordinal)));
        var policy = XElement.Parse(Assert.Single(html.Split('\n'), line => line.StartsWith("<section class=\"policy\"", StringComparison.Ordinal)));
        Assert.Equal(new[] { "Unit count", "Result", "Verified examples" }, policy.Descendants("th").Select(el => el.Value));
        Assert.Equal(new[] { "20 or less", "5", pinned ? "10, 20" : "10", "Over 20", "12", "30" },
            policy.Descendants("td").Select(el => el.Value));
        var root = "#m-Depot/functions/DailyRate/verify/1/row/";
        Assert.Equal(Enumerable.Range(1, pinned ? 3 : 2).Select(i => root + i),
            policy.Descendants("table").Descendants("a").Select(a => a.Attribute("href")!.Value));
        Assert.Equal(pinned ? new[] { root + 2 } : Array.Empty<string>(),
            policy.Elements("p").Descendants("a").Select(a => a.Attribute("href")!.Value));
        Assert.Equal(pinned ? "3 examples passed. Both outcomes ran." : "2 examples passed. Both outcomes ran.",
            policy.Element("p")!.Value);
        Assert.DoesNotContain("99", policy.Value);
        Assert.Equal(pinned ? "The example at 20 caught a deliberate change. With “20 or more”, the result at 20 would change from 5 to 12." : null,
            policy.Elements("p").SingleOrDefault(p => p.Attribute("class")?.Value == "boundary")?.Value);
        Assert.Equal(!pinned, html.Contains("The checks missed a deliberate change", StringComparison.Ordinal));
        Assert.Contains("With “20 or more”, the result at 20 would change from <strong>5</strong> to <strong>12</strong>.", html);
        var change = XElement.Parse(Assert.Single(html.Split('\n'), line => line.StartsWith("<section class=\"catches\">", StringComparison.Ordinal)));
        Assert.Equal("Which changes did the checks catch?", change.Element("h4")!.Value);
        Assert.Equal("Trulic tests one deliberate change at a time on a copy of the rule.", change.Element("p")!.Value);
        Assert.Equal("Include the boundary > -> >=", change.Descendants("strong").First().Value);
        Assert.Equal(pinned ? new[] { root + 2 } : Array.Empty<string>(), change.Descendants("a").Select(a => a.Attribute("href")!.Value));
        Assert.Equal(pinned ? "An example passed on the original rule and caught this change." : "No independent example caught the change.",
            change.Descendants("p").Single(p => p.Attribute("class")?.Value == "change-result").Value);
        Assert.Equal(!pinned, html.Contains("What result does the policy require? · <code>(20) == ___</code>", StringComparison.Ordinal));
        Assert.Contains("<summary>Author’s description</summary>", html);
        Assert.Contains("<summary>Example details</summary>", html);
    }

    [Fact]
    public void BusinessShowsTheWholeRangeForEitherOperandOrder()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["html"]}}""");
        var cases = new[]
        {
            ("n > 20", "20 or less", "Over 20", "5", "12", "19, 20", "21"),
            ("20 >= n", "20 or less", "Over 20", "12", "5", "19, 20", "21"),
            ("n >= 20", "Under 20", "20 or more", "5", "12", "19", "20, 21"),
            ("20 > n", "Under 20", "20 or more", "12", "5", "19", "20, 21"),
            ("n == 20", "Exactly 20", "Except 20", "12", "5", "20", "19, 21"),
            ("20 != n", "Exactly 20", "Except 20", "5", "12", "20", "19, 21"),
        };
        var functions = cases.Select((c, i) =>
        {
            var rows = string.Join("\n", new[] { "19", "20", "21" }
                .Select(n => $"    ({n}) == {(c.Item6.Split(", ").Contains(n) ? c.Item4 : c.Item5)}"));
            return $$"""
                pure Rate{{i}}(n: Integer): Integer
                {
                  return {{c.Item1}} ? 12 : 5

                    verify "bands" {
                  {{rows}}
                    }
                }
                """;
        });
        File.WriteAllText(Path.Combine(_root, "Rates.trulic"),
            "module Depot\n" + string.Join("\n", functions) + """

            pure Cost(active: Boolean): Integer
            {
              return !active ? 1 : 2

              verify "flags" {
                (false) == 1
                (true) == 2
              }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(exit == 0, output);
        var html = File.ReadAllText(Path.Combine(_root, "docs", "generated", "index.html"));
        var tables = html.Split('\n').Where(line => line.StartsWith("<section class=\"policy\"", StringComparison.Ordinal))
            .Select(line => XElement.Parse(line).Descendants("td").Select(cell => cell.Value).ToArray()).ToArray();
        Assert.Equal(7, tables.Length);
        Assert.Equal(new[]
        {
            "The example at 20 caught a deliberate change. With “20 or more”, the result at 20 would change from 5 to 12.",
            "The example at 20 caught a deliberate change. With “under 20”, the result at 20 would change from 12 to 5.",
            "The example at 20 caught a deliberate change. With “over 20”, the result at 20 would change from 12 to 5.",
            "The example at 20 caught a deliberate change. With “20 or less”, the result at 20 would change from 5 to 12.",
        }, html.Split('\n').Where(line => line.StartsWith("<section class=\"policy\"", StringComparison.Ordinal))
            .SelectMany(line => XElement.Parse(line).Elements("p")).Where(el => (string?)el.Attribute("class") == "boundary")
            .Select(el => el.Value));
        foreach (var (_, left, right, low, high, first, second) in cases)
            Assert.Contains(tables, cells => cells.SequenceEqual(new[] { left, low, first, right, high, second }));
        Assert.Contains(tables, cells => cells.SequenceEqual(new[] { "True", "2", "true", "False", "1", "false" }));
    }

    [Fact]
    public void LongExampleListsKeepFailuresVisibleAndPreviewsLocalToTheirModule()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["html"]}}""");
        foreach (var name in new[] { "East", "West" })
        {
            var rows = Enumerable.Range(1, 10).Select(n =>
                $"    ({n}, extraDays: 2) == {(name == "East" && n is 4 or 10 ? 99 : n + 2)}");
            File.WriteAllText(Path.Combine(_root, name + ".trulic"), $$"""
                module Rentals.{{name}}
                pure Duration(days: Integer, extraDays: Integer): Integer
                {
                  return days + extraDays

                    verify "duration" {
                  {{string.Join("\n", rows)}}
                    }
                }
                """);
        }

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(exit == 1, output);
        var html = File.ReadAllText(Path.Combine(_root, "docs", "generated", "index.html"));
        var lines = html.Split('\n');
        var failures = Assert.Single(lines, line => line.StartsWith("<p class=\"business gap\">", StringComparison.Ordinal));
        var issues = XElement.Parse(failures.Replace("<br>", "<br/>", StringComparison.Ordinal));
        Assert.Equal(new[] { 4, 10 }.Select(n => $"#m-Rentals.East/functions/Duration/verify/1/row/{n}"),
            issues.Descendants("a").Select(a => a.Attribute("href")!.Value));
        Assert.Equal(new[] { "Days 4 · Extra days 2 · expected 99 · failed", "Days 10 · Extra days 2 · expected 99 · failed" },
            issues.Descendants("a").Select(a => a.Value));
        Assert.Equal(2, lines.Count(line => line.Contains("<summary>All 10 examples</summary>", StringComparison.Ordinal)));
        var preview = Assert.Single(lines, line => line.StartsWith("<table class=\"business checked\">", StringComparison.Ordinal));
        var table = XElement.Parse(preview.Replace("<br>", "<br/>", StringComparison.Ordinal), LoadOptions.PreserveWhitespace);
        Assert.Equal(Enumerable.Range(1, 3).Select(n => $"#m-Rentals.West/functions/Duration/verify/1/row/{n}"),
            table.Descendants("a").Select(a => a.Attribute("href")!.Value));
        Assert.Equal(new[] { "Days 1Extra days 2", "3", "Days 2Extra days 2", "4", "Days 3Extra days 2", "5" },
            table.Descendants("td").Select(cell => cell.Value));
    }

    [Fact]
    public void TypeHintsKeepDomainNamesAndSourceSpellings()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["html","markdown"]}}""");
        File.WriteAllText(Path.Combine(_root, "Rates.trulic"), """
            module Billing
            type Rate: Rational
            shape Quote {
              UnitCount: Integer
              Title: String
              Prices: List<Decimal>
              Charge: Rate
            }
            pure Count(items: List<String>): Integer
            {
              return items.Length

              verify "count" { (["a", "b"]) == 2 }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(exit == 0, output);
        var folder = Path.Combine(_root, "docs", "generated");
        var html = File.ReadAllText(Path.Combine(folder, "index.html"));
        Assert.Contains("An exact number that can include fractions such as 1/3", html);
        var fields = Assert.Single(html.Split("<table>").Skip(1), part => part.Contains("<th>Field</th>", StringComparison.Ordinal));
        var parsed = XElement.Parse("<table>" + fields.Split("</table>")[0] + "</table>");
        Assert.Equal(new[] { "Whole number (Integer)", "Text (String)", "List of decimal numbers (List<Decimal>)", "Rate" },
            parsed.Descendants("tr").Skip(1).Select(tr => tr.Elements("td").ElementAt(1).Value));
        Assert.Single(parsed.Descendants("a"));
        Assert.Contains("Items · list of text values → whole number", html);
        Assert.Contains("**Base type:** `Rational`", File.ReadAllText(Path.Combine(folder, "Billing.md")));
    }

    [Fact]
    public void ContextualExamplesSeparateHostInputsFromVerificationDefaults()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["html","json","markdown"]}}""");
        File.WriteAllText(Path.Combine(_root, "Deadlines.trulic"), """
            module Orders.Deadlines
            contextual Late(deadline: Instant): Boolean
              using [Moment]
            {
              return Moment > deadline

              verify "time" {
                ("2000-01-01T00:00:00Z") == true
                ("2026-03-01T00:00:00Z", Moment: "2026-03-01T00:00:00Z") == false
                ("2026-03-02T00:00:00Z", Moment: "2026-03-03T00:00:00Z") == true
              }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(exit == 0, output);
        var html = File.ReadAllText(Path.Combine(_root, "docs", "generated", "index.html"));
        var folder = Path.Combine(_root, "docs", "generated");
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "docs.json")));
        var markdown = File.ReadAllText(Path.Combine(folder, "Orders.Deadlines.md"));
        Assert.Equal(1, markdown.Split("`Moment` verification default `2026-01-01T00:00:00Z`").Length - 1);
        var rows = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0]
            .GetProperty("verifications")[0].GetProperty("assertions");
        Assert.Equal(
            [
                """[{"name":"Moment","verificationDefault":"2026-01-01T00:00:00Z"}]""",
                """[{"name":"Moment","input":1}]""",
                """[{"name":"Moment","input":1}]""",
            ],
            rows.EnumerateArray().Select(row => JsonSerializer.Serialize(row.GetProperty("capabilities"))));
        Assert.Contains("The host supplies <strong>Moment</strong> (a fixed instant)", html);
        var table = Assert.Single(html.Split("<table class=\"business checked contextual\">").Skip(1));
        var parsed = XElement.Parse("<table>" + table.Split("</table>")[0] + "</table>");
        Assert.Equal(new[] { "Deadline", "Moment", "Verified expectation" },
            parsed.Descendants("th").Select(cell => cell.Value));
        Assert.Equal(new[] {
            "\"2000-01-01T00:00:00Z\"", "2026-01-01T00:00:00Z · verification default", "true",
            "\"2026-03-01T00:00:00Z\"", "\"2026-03-01T00:00:00Z\"", "false",
            "\"2026-03-02T00:00:00Z\"", "\"2026-03-03T00:00:00Z\"", "true",
        }, parsed.Descendants("td").Select(cell => cell.Value));
    }

    /// <summary>A listing that is the function's only rule stands before its examples, as the rule does in Markdown
    /// (#1946). A listing beside a formula, and a withheld listing, stay after the evidence.</summary>
    [Fact]
    public void OneGuideShowsASourceRuleBeforeItsExamples()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"source":"embedded","formats":["html"]}}""");
        File.WriteAllText(Path.Combine(_root, "Rates.trulic"), """
            module Rental.Rates

            pure Total(days: Integer): Integer {
              let base = match days {
                1 => 2
                _ => 4
              }
              return base + 1

              verify "totals" {
                (1) == 3
                (2) == 5
              }
            }

            pure Charge(days: Integer): Integer {
              return days * 2

              verify "rates" { (1) == 2 }
            }
            """);
        File.WriteAllText(Path.Combine(_root, "Fees.trulic"), """
            module Rental.Fees
            import Rental.Vault

            pure Fee(n: Integer): Integer {
              let kept = Rental.Vault.Keep(n)
              return kept

              verify "fee" { (1) == 3 }
            }
            """);
        File.WriteAllText(Path.Combine(_root, "Vault.trulic"), """
            module Rental.Vault
            tag Restricted propagates redacts
            pure Keep(n: @Restricted Integer): Integer {
              return 3

              verify "vault" { (7) == 3 }
            }
            """);
        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--no-explore");
        Assert.Equal(0, exit);
        var html = File.ReadAllText(Path.Combine(_root, "docs", "generated", "index.html"));

        // The order of the rule, the examples and the listing in each function, as the static page gives it.
        // Parts that one element holds share a position, such as a listing that is the rule.
        string Decl(string module, string function)
        {
            var start = html.IndexOf($"<div class=\"decl\" id=\"d-{module}.{function}\"", StringComparison.Ordinal);
            var end = html.IndexOf("<div class=\"decl\"", start + 1, StringComparison.Ordinal);
            return html[start..(end < 0 ? html.Length : end)];
        }
        string Order(string module, string function)
        {
            var decl = Decl(module, function);
            var rule = decl.IndexOf($"id=\"m-{module}/functions/{function}/rule\"", StringComparison.Ordinal);
            return string.Join(" > ", new[]
            {
                (Name: "rule", At: rule < 0 ? -1 : decl.LastIndexOf('<', rule)),
                (Name: "examples", At: Regex.Match(decl, "<table class=\"business|<details class=\"fold examples\"") is { Success: true } examples ? examples.Index : -1),
                (Name: "listing", At: decl.IndexOf("<details class=\"fold listing\"", StringComparison.Ordinal)),
            }.Where(part => part.At >= 0).GroupBy(part => part.At).OrderBy(group => group.Key)
                .Select(group => string.Join("+", group.Select(part => part.Name))));
        }
        Assert.Equal("rule+listing > examples", Order("Rental.Rates", "Total"));
        Assert.Equal("rule > examples > listing", Order("Rental.Rates", "Charge"));
        Assert.Equal("rule > examples > listing", Order("Rental.Fees", "Fee"));
        Assert.Contains("Full code withheld.", Decl("Rental.Fees", "Fee"), StringComparison.Ordinal);
    }

    [Fact]
    public void OneGuideQuotesDeclarationsWithoutCommentsOrProtectedDependencies()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"source":"embedded","formats":["html","json"]}}""");
        const string rule = """
            pure Charge(days: Integer): Integer
            {
              return days

              verify "rates" {
                (1) == 1
                (2) == 2
              }
              verify "identity" forall (days) {
                (days) == days
              }
            }
            """;
        File.WriteAllText(Path.Combine(_root, "Public.trulic"), "module Rental.Public\n" +
            rule.Replace("return days", "return days // INTERNAL_NOTE", StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(_root, "Vault.trulic"), """
            module Rental.Vault
            tag Restricted propagates redacts
            pure Keep(n: @Restricted Integer): Integer
            {
              return 3

              verify "vault" { (7845123) == 3 }
            }
            """);
        File.WriteAllText(Path.Combine(_root, "Caller.trulic"), """
            module Rental.Caller
            import Rental.Vault
            pure Fee(n: Integer): Integer
            {
              return Rental.Vault.Keep(9614723)

              verify "fee" { (1) == 3 }
            }
            """);
        var (_, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        var html = File.ReadAllText(Path.Combine(_root, "docs", "generated", "index.html"));
        Assert.DoesNotContain("compilation errors", output);
        var code = Assert.Single(html.Split("<pre class=\"trulic\">").Skip(1));
        var listing = XElement.Parse("<pre>" + code.Split("</pre>")[0] + "</pre>", LoadOptions.PreserveWhitespace);
        Assert.Equal(rule.ReplaceLineEndings("\n"), listing.Value);
        Assert.NotEmpty(listing.Descendants("b"));
        Assert.Single(html.Split("<label class=\"show-verify\"><input type=\"checkbox\"> Show verification blocks</label>").Skip(1));
        listing.Descendants("span").Where(span => span.Attribute("class")?.Value == "verify-block").Remove();
        Assert.Equal("""
            pure Charge(days: Integer): Integer
            {
              return days
            }
            """.ReplaceLineEndings("\n"), listing.Value);
        Assert.DoesNotContain("INTERNAL_NOTE", html);
        Assert.DoesNotContain("7845123", html);
        Assert.DoesNotContain("9614723", html);
        Assert.DoesNotContain("id=\"views\"", html);
        Assert.Contains("Expand all evidence", html);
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
            {
              return 12

              /// [Example link](https://example.com/rates) in `cents`. Use `a|b`. <a id="/functions/Fee/verify/1/row/2"></a>
              verify "rates" {
                ("a") == 12
                ("ab`c") == 11
              }
            }
            """);
        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.Equal(1, exit);
        var html = File.ReadAllText(Path.Combine(_root, "docs", "generated", "index.html"));
        Assert.Single(html.Split('\n'), line => line.Contains("id=\"m-Shop.Fees/functions/Fee/verify/1/row/2\"", StringComparison.Ordinal));
        var rows = html.Split('\n').Where(line => line.StartsWith("<li><a id=\"m-Shop.Fees/functions/Fee/verify/", StringComparison.Ordinal) && line.Contains("data-input=", StringComparison.Ordinal))
            .Select(line => XElement.Parse(line)).ToList();
        Assert.Equal(new[] { "\"a\"", "\"ab`c\"" }, rows.Select(r => r.Element("a")!.Attribute("data-input")?.Value));
        Assert.Equal(new[] { "verified", "failed" }, rows.Select(r => r.Element("a")!.Attribute("data-result")?.Value));
        Assert.Equal(new[] { "verified", "failed" }, rows.Select(r => r.Element("span")!.Value));
        Assert.Equal(new[] { "\"a\"", "\"ab`c\"" }, rows.Select(r => r.Element("code")!.Value));
        Assert.Contains("<p>The fee in <code>cents</code>, see <a href=\"https://example.com/spec\">the spec</a>.</p>", html);
        Assert.Contains("<li>first point</li>", html);
        Assert.Contains("<a href=\"https://example.com/rates\">Example link</a> in <code>cents</code>. Use <code>a|b</code>.", html);
    }

    internal static XElement[] CommandRoutes(string html) =>
        html.Split('\n').Where(line => line.StartsWith("<section class=\"route\">", StringComparison.Ordinal))
            .Select(line => XElement.Parse(line.Replace("<br>", "<br/>", StringComparison.Ordinal), LoadOptions.PreserveWhitespace)).ToArray();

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
        var rows = html.Split('\n').Where(line => line.StartsWith("<li><a id=\"m-Shop.Orders/unions/Status/verify/", StringComparison.Ordinal) && line.Contains("data-input=", StringComparison.Ordinal))
            .Select(line => XElement.Parse(line)).ToList();
        string[] calls = ["Pay(Draft, 1)", "Pay(Done, 12345)", "Pay(Done, 67890)", "Pay(Draft, 1, 2)", "Pay(Pending, 1, 2)", "Start(Draft)"];
        Assert.Equal(calls, rows.Select(row => row.Element("a")!.Attribute("data-input")!.Value));
        Assert.Equal(calls, rows.Select(row => row.Element("code")!.Value));
        var routes = CommandRoutes(html);
        Assert.Equal(new[] { "Pay(Integer)", "Pay(Integer, Integer)", "Start" },
            routes.Select(route => route.Element("h4")!.Attribute("data-command")!.Value));
        Assert.Equal(new[] { "Pay(Integer)", "Pay(Integer,-Integer)", "Start" }.Select(key => "m-Shop.Orders/unions/Status/command/" + key),
            routes.Select(route => route.Element("h4")!.Attribute("id")!.Value));
        Assert.Equal(new[] { "Pay(n: Integer)", "Pay(n: Integer, m: Integer)", "Start" },
            routes.Select(route => route.Element("pre")!.Value));
        Assert.Equal(new[] { calls[0], calls[4], calls[5] }, routes.Select(route => route.Descendants("a").Single().Value));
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
            .Select(line => XElement.Parse(line).Descendants("a").Single(a => a.Attribute("data-command") is not null)).ToList();
        Assert.Equal(new[] { "Bump/1", "Bump/2" }.Select(s => "m-Shop.Meter/shapes/Counter/command/" + s),
            commands.Select(a => a.Attribute("id")!.Value));
        Assert.Equal(new[] { "Bump", "Bump(n: Integer)" }, commands.Select(a => a.Attribute("data-command")?.Value));
    }

    [Fact]
    public void ShownByKeepsLocalExamplesAndFailedCallersVisible()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["html"]}}""");
        File.WriteAllText(Path.Combine(_root, "Prices.trulic"), """
            module Shop.Prices

            pure Rate(n: Integer): Integer
            {
              return n > 0 ? 5 : 0

              verify "rate" {
                (0) == 0
                (1) == 5
              }
            }

            pure Quote(n: Integer): Integer
            {
              return Rate(n)

              verify "rate" {
                (1) == 5
                (2) == 6
                (3) == 5
              }
            }

            pure Estimate(n: Integer): Integer
            {
              return Rate(n)

              verify "rate" { (4) == 5 }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(exit == 1, output);
        var html = File.ReadAllText(Path.Combine(_root, "docs", "generated", "index.html"));
        var cells = html.Split('\n').Where(line => line.StartsWith("<tr><td>", StringComparison.Ordinal))
            .Select(line => XElement.Parse(line).Elements("td").Last())
            .Where(cell => cell.Element("div")?.Attribute("class")?.Value == "shown-by").ToArray();
        Assert.Equal(2, cells.Length);
        var more = Assert.Single(cells[0].Descendants("details"));
        Assert.Null(more.Attribute("open"));
        Assert.Equal("3 verified examples from other rules", more.Element("summary")!.Value);
        Assert.Equal(new[] { "Estimate", "Quote" }, more.Elements("div").Elements("strong").Select(name => name.Value));
        const string prefix = "#m-Shop.Prices/functions/";
        Assert.Equal(new[]
        {
            (prefix + "Rate/verify/1/row/2", "1 → 5", "1", false),
            (prefix + "Quote/verify/1/row/2", "2 · expected 6 · failed", "2", false),
            (prefix + "Estimate/verify/1/row/1", "4 → 5", "4", true),
            (prefix + "Quote/verify/1/row/1", "1 → 5", "1", true),
            (prefix + "Quote/verify/1/row/3", "3 → 5", "3", true),
            (prefix + "Rate/verify/1/row/1", "0 → 0", "0", false),
        }, cells.SelectMany(cell => cell.Descendants("a")).Select(a =>
            (a.Attribute("href")!.Value, a.Value, a.Attribute("title")!.Value, a.Ancestors("details").Any())));
    }

    [Fact]
    public void ExampleLinksShowTheMapLookupAndRespectWithheldInputs()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["html"]}}""");
        File.WriteAllText(Path.Combine(_root, "Ledger.trulic"), """
            module Shop.Ledger

            tag Restricted redacts

            pure Lookup(totals: Map<String, Integer>, key: String): Integer
            {
              return match totals.get(key) {
                Some(total) => total
                None => 0
              }

              verify "always 99" {
                (Map<String, Integer> {}, "a") == 0
                (Map<String, Integer> { "a": 7 }, "a") == 7
              }
            }

            pure Discount(pin: @Restricted Integer, member: Boolean): Integer
            {
              return member ? 1 : 0

              verify "members" {
                (7845123, true) == 1
                (7845124, false) == 0
              }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(exit == 0, output);
        var html = File.ReadAllText(Path.Combine(_root, "docs", "generated", "index.html"));
        Assert.DoesNotContain("7845123", html);
        Assert.DoesNotContain("7845124", html);
        var links = html.Split('\n').Where(line => line.StartsWith("<tr><td>", StringComparison.Ordinal))
            .SelectMany(line => XElement.Parse(line).Descendants("a"))
            .Where(a => (string?)a.Attribute("class") == "example-link verified");
        Assert.Equal(new[]
        {
            "Totals { \"a\": 7 } · Key \"a\" → 7", "Totals {} · Key \"a\" → 0",
            "Pin [redacted] · Member true → 1 · Example 1.1", "Pin [redacted] · Member false → 0 · Example 1.2",
        }, links.Select(a => a.Value));
    }

    [Fact]
    public void MultilineDecisionsKeepTheExactInputsAndGroupOnlyExtraVerifiedExamples()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["html"]}}""");
        File.WriteAllText(Path.Combine(_root, "Rates.trulic"), """
            module Shop.Fees
            pure Rate(active: Boolean, tier: String): Integer
            {
              return active ? match tier {
                "basic" => 5
                _ => 12
              } : 0

              verify "rates" {
                (true, "basic") == 5
                (true, "plus") == 12
                (true, "A") == 12
                (true, "B") == 12
                (true, "a|b<high>") == 12
                (false, "basic") == 0
              }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(exit == 0, output);
        var html = File.ReadAllText(Path.Combine(_root, "docs", "generated", "index.html"));
        var blocks = html.Split('\n').Where(line => line.StartsWith("<div class=\"shown-by\">", StringComparison.Ordinal))
            .Select(line => XElement.Parse(line)).ToArray();
        Assert.Equal(new[] { "Shown by", "Shown by" }, blocks.Select(b => b.Element("span")!.Value));
        Assert.Equal(new[] { "Active true · Tier \"basic\" → 5", "Active true · Tier \"plus\" → 12", "Active true · Tier \"A\" → 12" }, blocks[0].Elements("a").Select(a => a.Value));
        var more = Assert.Single(blocks[0].Elements("details"));
        Assert.Equal("2 more verified examples", more.Element("summary")!.Value);
        Assert.Equal(new[] { "Active true · Tier \"B\" → 12", "Active true · Tier \"a|b<high>\" → 12" }, more.Elements("a").Select(a => a.Value));
        Assert.Equal("(true, \"a|b<high>\")", more.Elements("a").Last().Attribute("title")!.Value);
        Assert.Equal("Active false · Tier \"basic\" → 0", Assert.Single(blocks[1].Elements("a")).Value);
        Assert.Equal(Enumerable.Range(1, 6).Select(n => $"#m-Shop.Fees/functions/Rate/verify/1/row/{n}"),
            blocks.Descendants("a").Select(a => a.Attribute("href")!.Value));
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
                {
                  return weight {{op}} 20 ? 12 : 5

                  verify "rates" {
                    (20) == 5
                    (30) == 12
                  }
                }
                """);

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.Equal(1, exit);
        var html = File.ReadAllText(Path.Combine(_root, "docs", "generated", "index.html"));
        var lines = html.Split('\n');
        Assert.Equal(new[]
        {
            "20 == 5 failed — returned 12", "30 == 12 verified — returned 12",
            "20 == 5 verified — returned 5", "30 == 12 verified — returned 12",
        }, lines.Where(line => line.StartsWith("<li><a id=\"m-Shop.", StringComparison.Ordinal) && line.Contains("data-input=", StringComparison.Ordinal))
            .Select(line => XElement.Parse(line, LoadOptions.PreserveWhitespace).Value));
        Assert.Single(lines, line => line.Contains("Examples · 1 failed · 1 verified"));
        Assert.Single(lines, line => line.StartsWith("<section class=\"policy\"", StringComparison.Ordinal));
        Assert.Equal(2, lines.Count(line => line.StartsWith("<details class=\"fold note\"><summary>Author’s description</summary><aside class=\"author\"", StringComparison.Ordinal)));
        foreach (var module in new[] { "East", "West" })
        {
            var id = $"m-Shop.{module}/functions/Fee/verify/1/row/";
            var expected = module == "East" ? new[] { "20 · expected 5 · failed", "30 → 12" } : ["20", "30"];
            for (var i = 0; i < expected.Length; i++)
            {
                var anchor = id + (i + 1);
                Assert.Single(lines, line => line.Contains($"id=\"{anchor}\"", StringComparison.Ordinal));
                var prefix = module == "East" ? "<tr>" : "<section class=\"policy\"";
                var link = Assert.Single(lines.Where(line => line.StartsWith(prefix, StringComparison.Ordinal))
                    .SelectMany(line => XElement.Parse(line).Descendants("td").Descendants("a"))
                    .Where(a => (string?)a.Attribute("href") == "#" + anchor));
                Assert.Equal(expected[i], link.Value);
            }
        }
    }

    [Fact]
    public void TheCommandShowsItsOwnChecksAndRunsAndTheUnexercisedArrow()
    {
        var html = File.ReadAllText(Path.Combine(Build("Checks"), "index.html"));
        var routes = CommandRoutes(html);
        Assert.Contains("<option>Draft</option>", html);
        Assert.Equal(new[] { "Draft", "Draft", "Draft" },
            routes.SelectMany(route => route.Elements("p")).Select(p => p.Attribute("data-from")?.Value));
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
        Assert.Equal(2, routes[0].Value.Split("verified · rejected with Fault.Bad").Length - 1);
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
        Assert.Equal("- <a id=\"/functions/Nonnegative/forall/1\"></a>**result** _[proven]_ — " + scope + " — `forall (n)`",
            md.Split('\n').Single(l => l.Contains("**result**", StringComparison.Ordinal)));
        Assert.Equal(new[] { "Admit", "Nonnegative" }.Select(name =>
                $"  - <a id=\"/functions/{name}/verify/1/row/2\"></a>`-1` rejects Fault.Negative _[verified]_ — rejected"),
            md.Split('\n').Where(line => line.Contains("`-1` rejects", StringComparison.Ordinal)));
        var html = File.ReadAllText(Path.Combine(output, "index.html"));
        Assert.Contains("<summary>Proofs and their scope</summary>", html);
        var claim = html.Split('\n').Single(l => l.Contains("<strong>result</strong>", StringComparison.Ordinal));
        Assert.Equal("Author label · result proven — " + scope + " — forall (n)", XElement.Parse(claim + "</li>", LoadOptions.PreserveWhitespace).Value);
    }
}
