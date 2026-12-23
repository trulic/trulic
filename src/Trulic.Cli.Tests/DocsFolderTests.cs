using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Trulic.Cli.Build;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// The build owns <c>docs/generated</c> (#922): each build replaces the folder
/// whole with what it renders, in the formats <c>docs.formats</c> names.
/// </summary>
[Collection("CliConsole")]
public sealed class DocsFolderTests : IDisposable
{
    private readonly List<string> _roots = [];

    public void Dispose()
    {
        foreach (var root in _roots)
        {
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private const string Module = """
        module Test.Docs.Page

        pure Twice(n: Rational): Rational
        {
          return n * 2

          verify "doubles its input" {
            (3) == 6
          }
        }
        """;

    private string Workspace(string config)
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-docs-" + Guid.NewGuid().ToString("N"));
        _roots.Add(root);
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "trulic.json"), config);
        File.WriteAllText(Path.Combine(root, "M.trulic"), Module);
        return root;
    }

    private static string[] Entries(string directory) =>
        Directory.GetFileSystemEntries(directory)
            .Select(p => Path.GetFileName(p)!)
            .Order(StringComparer.Ordinal)
            .ToArray();

    [Fact]
    public void WorkspaceRequestRespectsExplicitMemberLimits()
    {
        var root = Workspace("""{"projects":["A","B","C","D"],"docs":{"formats":["json","html"],"source":"none"}}""");
        File.Delete(Path.Combine(root, "M.trulic"));
        foreach (var (member, config) in new[]
        {
            ("A", """{"docs":{"formats":["html"]}}"""),
            ("B", """{"docs":{"source":"none"}}"""),
            ("C", """{"docs":{"source":"links"}}"""),
            ("D", """{"docs":{"source":"embedded"}}"""),
        })
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, member)).FullName;
            File.WriteAllText(Path.Combine(dir, "trulic.json"), config);
            File.WriteAllText(Path.Combine(dir, "M.trulic"), Module.Replace("Test.Docs.Page", "Policy." + member, StringComparison.Ordinal)
                .Replace("Twice", "Double" + member, StringComparison.Ordinal));
        }

        void Check(string mode, bool[] links, bool[] listings)
        {
            var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile", "--docs-source", mode);
            Assert.True(exit == 0, output);
            var folder = Path.Combine(root, "docs", "generated");
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "docs.json")));
            var modules = json.RootElement.GetProperty("modules").EnumerateArray().OrderBy(m => m.GetProperty("project").GetString()).ToArray();
            Assert.Equal(links, modules.Select(m => m.TryGetProperty("sourceFile", out _)));
            var html = File.ReadAllText(Path.Combine(folder, "index.html"));
            var declarations = html.Split("<pre class=\"trulic\">").Skip(1)
                .Select(code => System.Xml.Linq.XElement.Parse("<pre>" + code.Split("</pre>")[0] + "</pre>").Value)
                .ToArray();
            Assert.Equal(listings.Count(include => include), declarations.Length);
            Assert.Equal(listings, modules.Select(m => declarations.Any(text =>
                text.Contains("Double" + m.GetProperty("project").GetString() + "(", StringComparison.Ordinal))));
        }
        Check("embedded", [true, false, true, true], [true, false, false, true]);
        Check("links", [true, false, true, true], [false, false, false, false]);
        Check("none", [false, false, false, false], [false, false, false, false]);
    }

    [Theory]
    [InlineData("Secret", true)]
    [InlineData("TradeSecret", true)]
    [InlineData("MissingTag", false)]
    public void ImportedImplementationHidesQuotesAndKeepsThePublicRule(string tag, bool declare)
    {
        var root = Workspace("""{"docs":{"formats":["markdown","html","json"],"source":"embedded"}}""");
        File.WriteAllText(Path.Combine(root, "Lib.trulic"), $$"""
            module Policy.Fraud
            {{(declare ? $"tag {tag} redacts" : "")}}
            private pure Above(n: Integer, threshold: Integer): Boolean {
              return n > threshold
            }

            @{{tag}}
            pure Review(n: Integer): Boolean {
              return Above(n: n, threshold: 583721)
              verify "PrivateCase583" fulfills("SPEC-104") {
                (583721) == false
                (583722) == true
              }
            }
            """);
        File.WriteAllText(Path.Combine(root, "M.trulic"), """
            module Policy.Payment
            import Policy.Fraud { Review }

            pure CheckPay(n: Integer): Boolean {
              return Review(n)
              verify "public" {
                (23) == false
                (900000) == true
              }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.True(exit == 0, output);
        if (!declare) Assert.Contains("TRULIC2047", output, StringComparison.Ordinal);
        var folder = Path.Combine(root, "docs", "generated");
        foreach (var file in Directory.GetFiles(folder))
        {
            var text = File.ReadAllText(file);
            foreach (var withheld in new[] { "583721", "583722", "PrivateCase583", "Lib.trulic", "M.trulic" })
                Assert.DoesNotContain(withheld, text, StringComparison.Ordinal);
        }
        using var docs = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "docs.json")));
        var functions = docs.RootElement.GetProperty("modules").EnumerateArray()
            .SelectMany(m => m.GetProperty("functions").EnumerateArray()).ToDictionary(f => f.GetProperty("name").GetString()!);
        Assert.Equal("Review(n)", functions["CheckPay"].GetProperty("rule").GetProperty("text").GetProperty("text").GetString());
        Assert.False(functions["Review"].TryGetProperty("rule", out _));
        Assert.False(functions["Above"].TryGetProperty("callers", out _));
    }

    [Fact]
    public void GeneratedEvidenceDoesNotPublishACalleesBoundary()
    {
        var root = Workspace("""{"docs":{"formats":["markdown","html","json"],"source":"embedded"}}""");
        File.WriteAllText(Path.Combine(root, "Lib.trulic"), """
            module Policy.Fraud
            tag Secret
            @Secret
            pure Review(n: Integer): Boolean {
              return n > 77123
              verify "threshold" {
                (77123) == false
                (77124) == true
              }
            }
            """);
        File.WriteAllText(Path.Combine(root, "M.trulic"), """
            module Policy.Payment
            import Policy.Fraud { Review }

            pure Fee(n: Integer): Integer {
              if (Review(n) || n > 90000) { return 1 }
              return 2
              verify "fee" {
                (5) == 2
                (900000) == 1
              }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.Equal(1, exit);
        Assert.Contains("TRULIC3017", output, StringComparison.Ordinal);
        var folder = Path.Combine(root, "docs", "generated");
        Assert.Contains("90000", File.ReadAllText(Path.Combine(folder, "Policy.Payment.md")), StringComparison.Ordinal);
        foreach (var file in Directory.GetFiles(folder))
            foreach (var value in new[] { "77122", "77123", "77124" })
                Assert.DoesNotContain(value, File.ReadAllText(file), StringComparison.Ordinal);
    }

    [Fact]
    public void AFailedImportCannotExposeATaggedBody()
    {
        var root = Workspace("""{"docs":{"formats":["markdown","html","json"]}}""");
        File.WriteAllText(Path.Combine(root, "Tags.trulic"), """
            module Policy.Tags
            tag TradeSecret redacts
            pure Broken(n: Integer): Integer {
              return n +
            }
            """);
        File.WriteAllText(Path.Combine(root, "M.trulic"), """
            module Policy.Fraud
            import Policy.Tags { TradeSecret }
            type Small: Integer check value < 1000 rejects TooBig("Limit")
            @TradeSecret
            pure Review(n: Integer): Small {
              let limit: Small = 583721
              return limit
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.Equal(1, exit);
        Assert.Contains("TRULIC1001", output, StringComparison.Ordinal);
        var folder = Path.Combine(root, "docs", "generated");
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "docs.json")));
        var diagnostics = json.RootElement.GetProperty("build").GetProperty("diagnostics").EnumerateArray().ToArray();
        Assert.Contains(diagnostics, d => d.GetProperty("file").GetString() == "M.trulic");
        Assert.All(Directory.GetFiles(folder), file =>
            Assert.DoesNotContain("583721", File.ReadAllText(file), StringComparison.Ordinal));
        Assert.All(diagnostics.Where(d => d.GetProperty("code").GetString() == "TRULIC1001"),
            d => Assert.NotEqual("[redacted]", d.GetProperty("message").GetString()));
    }

    [Fact]
    public void AFailedPublicRowKeepsItsOwnEvidenceAndOmitsTheProtectedBranch()
    {
        var root = Workspace("""{"docs":{"formats":["markdown","html","json"]}}""");
        File.WriteAllText(Path.Combine(root, "Lib.trulic"), """
            module Policy.Fraud
            tag Secret
            private pure Above(n: Integer, threshold: Integer): Boolean {
              if (n > threshold) { return true }
              return false
            }
            @Secret
            pure Review(n: Integer): Boolean {
              let limit = 583721
              return Above(n: n, threshold: limit)
              verify "threshold" {
                (583721) == false
                (583722) == true
              }
            }
            """);
        File.WriteAllText(Path.Combine(root, "M.trulic"), """
            module Policy.Payment
            import Policy.Fraud { Review }
            pure Fee(n: Integer): Integer {
              if (Review(n)) { return 1 }
              return 2
              verify "fee" {
                (5) == 3
                (900000) == 1
              }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile", "--report", "junit=cases.xml");
        Assert.Equal(1, exit);
        Assert.Contains("row 1 (n = 5)", output, StringComparison.Ordinal);
        Assert.Contains("expected 3", output, StringComparison.Ordinal);
        Assert.Contains("actual   2", output, StringComparison.Ordinal);
        Assert.Contains("Fee selected the false side of `if (Review(n))`", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Above selected", output, StringComparison.Ordinal);
        var report = File.ReadAllText(Path.Combine(root, "cases.xml"));
        Assert.Contains("actual: 2", report, StringComparison.Ordinal);
        Assert.Contains("expected: 3", report, StringComparison.Ordinal);
        foreach (var text in Directory.GetFiles(Path.Combine(root, "docs", "generated")).Select(File.ReadAllText).Concat([output, report]))
            Assert.DoesNotContain("583721", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PreviousCoverageWithholdsProtectedRowNames(bool initiallyProtected)
    {
        var root = Workspace("""{"docs":{"formats":["markdown","html","json"]}}""");
        File.WriteAllText(Path.Combine(root, "Review.trulic"), """
            module Gate.Policy
            tag Secret
            @Secret
            pure Review(n: Integer): Boolean {
              return n < 0
              verify "check" {
                (-1) == true
                (0) == false
              }
            }
            """);
        File.WriteAllText(Path.Combine(root, "Clamp.trulic"), """
            module Gate.Lib
            import Gate.Policy { Review }
            pure Clamp(n: Integer): Integer {
              if (Review(n)) { return 0 }
              return n
              verify "own" { (5) == 5 }
            }
            """);
        void Price(bool protect, string row) => File.WriteAllText(Path.Combine(root, "Price.trulic"), $$"""
            module Gate.App
            import Gate.Lib { Clamp }
            tag Secret
            {{(protect ? "@Secret" : "")}}
            pure Price(n: Integer): Integer {
              return Clamp(n)
              verify "privatePriceCase" { {{row}} }
            }
            """);
        Price(initiallyProtected, "(-3) == 0");
        var first = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.DoesNotContain("TRULIC3005", first.Output, StringComparison.Ordinal);
        var history = Path.Combine(root, ".trulic", "caller-context.json");
        Assert.Equal(!initiallyProtected, File.ReadAllText(history).Contains("privatePriceCase", StringComparison.Ordinal));
        Price(true, "(5) == 5");
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.Equal(1, exit);
        Assert.Contains("TRULIC3005", output, StringComparison.Ordinal);
        Assert.Contains("Previously reached through a protected example", output, StringComparison.Ordinal);
        var cache = File.ReadAllText(history);
        foreach (var text in Directory.GetFiles(Path.Combine(root, "docs", "generated")).Select(File.ReadAllText).Concat([output, cache]))
            Assert.DoesNotContain("privatePriceCase", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ProtectedClaimReplayWithholdsTheCounterexample()
    {
        var root = Workspace("""{"docs":{"formats":["markdown","html","json"]}}""");
        File.WriteAllText(Path.Combine(root, "M.trulic"), """
            module Policy.Fraud
            tag Secret
            @Secret
            pure IsPin(n: Integer): Boolean {
              return n == 917333 + 5
              verify "is" { (1) == false }
              verify "private replay" forall (n) {
                (n) == false
              }
            }
            error E { Bad }
            @Secret
            const Threshold: Integer = 53951
            type Big: Integer
              check value >= Threshold rejects E.Bad
              verify "big" {
                (60000) == 60000
                (1) rejects E.Bad
              }
            pure Rate(n: Integer): Integer {
              return n
              verify "identity" { (1) == 1 }
              verify "bound" forall (n: Big) { (n) == n + 1 }
            }
            union Stage {
              Draft
              Paid
              transitions {
                init Draft
                Pay(amount: Big) { Draft => Paid }
                verify "pay" { Pay(Draft, 200000) == Paid }
                verify "bound" forall (amount) { Pay(Draft, amount) == Draft }
              }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile", "--verbose",
            "--report", "junit=cases.xml", "--report", "trx=cases.trx");
        Assert.Equal(1, exit);
        var lines = output.ReplaceLineEndings("\n").Split('\n');
        Assert.Equal(["  FAIL M.trulic(7,3) Policy.Fraud.IsPin", "  FAIL M.trulic(23,3) forall_Rate_bound",
            "  FAIL M.trulic(32,5) forall_Stage_bound"], lines.Where(line => line.StartsWith("  FAIL ", StringComparison.Ordinal)));
        foreach (var (claim, at) in new[] { ("Rate", 23), ("Stage", 32) })
            Assert.Equal([$"       assertion row 1 (line {at}) is falsifiable — counter-example: [redacted]",
                "       cross-checked: Z3's counterexample fails when run: [redacted]"],
                lines.SkipWhile(line => !line.EndsWith($" forall_{claim}_bound", StringComparison.Ordinal)).Skip(1).Take(2));
        var folder = Path.Combine(root, "docs", "generated");
        foreach (var text in Directory.GetFiles(folder).Select(File.ReadAllText).Concat(
            [output, File.ReadAllText(Path.Combine(root, "cases.xml")), File.ReadAllText(Path.Combine(root, "cases.trx"))]))
        {
            Assert.DoesNotContain("917338", text, StringComparison.Ordinal);
            Assert.DoesNotContain("private replay", text, StringComparison.Ordinal);
            Assert.DoesNotContain("53951", text, StringComparison.Ordinal);
        }
        Assert.Contains("class=\"open-claims\"", File.ReadAllText(Path.Combine(folder, "index.html")), StringComparison.Ordinal);
    }

    [Fact]
    public void ProtectedFailuresKeepTheirLocationAndHideTheRowInReports()
    {
        var root = Workspace("""{"docs":{"formats":["markdown","html","json"]}}""");
        File.WriteAllText(Path.Combine(root, "M.trulic"), """
            module Policy.Fraud
            tag TradeSecret redacts
            @TradeSecret
            pure Other(n: Integer): Boolean {
              return n > 10
              verify "missed boundary" {
                (1) == false
                (100) == true
              }
            }
            @TradeSecret
            pure Review(n: Integer): Boolean {
              return n > 583721
              verify "PrivateCase583" {
                (11) == false
                (583721) == true
              }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile", "--verbose",
            "--report", "junit=cases.xml", "--report", "trx=cases.trx");
        Assert.Equal(1, exit);
        Assert.Contains("FAIL", output, StringComparison.Ordinal);
        var folder = Path.Combine(root, "docs", "generated");
        using var docs = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "docs.json")));
        var counts = docs.RootElement.GetProperty("modules")[0].GetProperty("evidence").GetProperty("partialMutation");
        Assert.Equal(1, counts.GetProperty("survivors").GetInt32());
        var markdown = File.ReadAllText(Path.Combine(folder, "Policy.Fraud.md"));
        Assert.Equal(1, counts.GetProperty("variants").GetInt32());
        Assert.Contains("[1 variant]", markdown, StringComparison.Ordinal);
        Assert.Contains("1 unresolved (1 survivor): [Other]", markdown, StringComparison.Ordinal);
        Assert.Contains("class=\"gap missed\"", File.ReadAllText(Path.Combine(folder, "index.html")), StringComparison.Ordinal);
        foreach (var text in new[] { output, File.ReadAllText(Path.Combine(root, "cases.xml")), File.ReadAllText(Path.Combine(root, "cases.trx")) })
        {
            Assert.DoesNotContain("PrivateCase583", text, StringComparison.Ordinal);
            Assert.DoesNotContain("583721", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void InvalidSourceModeNeverPublishesAGuide()
    {
        var root = Workspace("""{"docs":{"source":"everything"}}""");
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.Equal(1, exit);
        Assert.Contains("TRULIC4001", output, StringComparison.Ordinal);
        Assert.Contains("docs.source", output, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(root, "trulic.json"), "{}");
        (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile", "--docs-source", "everything");
        Assert.Equal(1, exit);
        Assert.Contains("--docs-source requires none, links or embedded", output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(root, "docs", "generated")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RebuildPublishesOnlyTheCurrentGuide(bool workspace)
    {
        const string formats = """{"docs":{"formats":["markdown","html","json"]}}""";
        const string source = """
            module Demo.Limits

            tag TradeSecret redacts

            pure Charge(n: Integer): Integer {
              if (n == 583721) { return 1 }
              if (n == 2) { return 2 }
              let residualFee = 593723
              return residualFee

              verify "PrivateCase583" fulfills("SPEC-104") {
                (583721) == 1
                (2) == 2
                (3) == 593723
              }
            }
            """;
        var root = Workspace(formats);
        var member = root;
        if (workspace)
        {
            member = Directory.CreateDirectory(Path.Combine(root, "rules")).FullName;
            File.Move(Path.Combine(root, "M.trulic"), Path.Combine(member, "M.trulic"));
            File.WriteAllText(Path.Combine(member, "trulic.json"), "{}");
            File.WriteAllText(Path.Combine(root, "trulic.json"), """{"projects":["rules"],"docs":{"formats":["markdown","html","json"]}}""");
        }
        var file = Path.Combine(member, "M.trulic");
        var generated = Path.Combine(root, "docs", "generated");
        File.WriteAllText(file, source);
        void Compile(int expected, params string[] args)
        {
            var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile", args);
            Assert.True(exit == expected, output);
            Assert.Contains("Docs: ", output, StringComparison.Ordinal);
        }
        Dictionary<string, string> Snapshot() => Directory.GetFiles(generated, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(generated, path), File.ReadAllText, StringComparer.Ordinal);
        void CompareFresh(int exit, params string[] args)
        {
            var reused = Snapshot();
            Directory.Delete(generated, recursive: true);
            Compile(exit, args);
            Assert.Equal(reused.OrderBy(p => p.Key), Snapshot().OrderBy(p => p.Key));
        }

        Compile(0, "--docs-source", "embedded");
        var internalGuide = Snapshot();
        foreach (var name in new[] { "Demo.Limits.md", "docs.json", "index.html" })
            Assert.Contains("residualFee", internalGuide[name], StringComparison.Ordinal);
        Compile(0);
        Assert.DoesNotContain("Full code withheld.", Snapshot()["index.html"], StringComparison.Ordinal);
        Assert.All(Snapshot().Values, text =>
        {
            Assert.DoesNotContain("residualFee", text, StringComparison.Ordinal);
            Assert.DoesNotContain("M.trulic", text, StringComparison.Ordinal);
        });
        CompareFresh(0);
        Compile(0, "--docs-source", "links");
        Assert.All(Snapshot().Values, text => Assert.DoesNotContain("residualFee", text, StringComparison.Ordinal));
        Assert.Contains("M.trulic", Snapshot()["docs.json"], StringComparison.Ordinal);

        File.WriteAllText(file, source.Replace("pure Charge", "@TradeSecret\npure Charge", StringComparison.Ordinal));
        Compile(0, "--docs-source", "embedded");
        CompareFresh(0, "--docs-source", "embedded");
        File.WriteAllText(file, File.ReadAllText(file)
            .Replace("(2) == 2", "(2) == 7", StringComparison.Ordinal)
            .Replace("(3) == 593723", "(3) == 6", StringComparison.Ordinal));
        Compile(1, "--docs-source", "embedded");
        CompareFresh(1, "--docs-source", "embedded");
        Assert.All(Snapshot().Values, text =>
        {
            Assert.DoesNotContain("583721", text, StringComparison.Ordinal);
            Assert.DoesNotContain("PrivateCase583", text, StringComparison.Ordinal);
            Assert.DoesNotContain("M.trulic#L", text, StringComparison.Ordinal);
        });
        using var json = JsonDocument.Parse(Snapshot()["docs.json"]);
        var function = json.RootElement.GetProperty("modules")[0].GetProperty("functions")[0];
        Assert.Equal(0, function.GetProperty("verifications").GetArrayLength());
        Assert.Equal(new[] { ("verified", 1), ("failed", 2) },
            function.GetProperty("protected").GetProperty("examples").EnumerateArray()
                .Select(c => (c.GetProperty("result").GetProperty("kind").GetString()!, c.GetProperty("count").GetInt32())));
        Assert.Equal(2, json.RootElement.GetProperty("build").GetProperty("rejectedClaims").GetArrayLength());
        var requirement = Assert.Single(json.RootElement.GetProperty("requirements").EnumerateArray());
        Assert.Equal("SPEC-104", requirement.GetProperty("id").GetString());
        var anchor = Assert.Single(requirement.GetProperty("fulfilledBy").EnumerateArray());
        Assert.Equal("function", anchor.GetProperty("kind").GetString());
        Assert.Equal("Charge", anchor.GetProperty("function").GetString());
        var html = Snapshot()["index.html"];
        Assert.Contains("data-result=\"verified\" data-examples=\"1\"", html, StringComparison.Ordinal);
        Assert.Contains("data-result=\"failed\" data-examples=\"2\"", html, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(root, "trulic.json"), workspace ? """{"projects":["rules"]}""" : "{}");
        Compile(1);
        Assert.DoesNotContain("index.html", Entries(generated));
        Assert.DoesNotContain("docs.json", Entries(generated));
        CompareFresh(1);
    }

    [Fact]
    public void ABuild_ReplacesTheFolder_SoNoStalePageOrHandMadeFileSurvives()
    {
        var root = Workspace("{}");
        var generated = Path.Combine(root, "docs", "generated");
        Directory.CreateDirectory(Path.Combine(generated, "notes"));
        File.WriteAllText(Path.Combine(generated, "Removed.Module.md"), "a page from an earlier build");
        File.WriteAllText(Path.Combine(generated, "HANDWRITTEN.md"), "a file nobody generated");
        File.WriteAllText(Path.Combine(generated, "notes", "todo.txt"), "nested");

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(0, exit);
        Assert.Equal(["README.md", "Test.Docs.Page.md"], Entries(generated));
        // The staging and retired folders are siblings of the output; neither
        // outlives the build.
        Assert.Equal(["generated"], Entries(Path.Combine(root, "docs")));
    }

    [Fact]
    public void TheDefaultFormat_IsMarkdown_AndWritesNoArtifact()
    {
        var root = Workspace("{}");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(0, exit);
        Assert.Equal(["README.md", "Test.Docs.Page.md"], Entries(Path.Combine(root, "docs", "generated")));
        Assert.DoesNotContain("TRULIC4012", output, StringComparison.Ordinal);
    }

    [Fact]
    public void JsonAlone_WritesOnlyTheArtifact_AndWarnsTrulic4012()
    {
        var root = Workspace("""{ "docs": { "formats": ["json"] } }""");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        // A warning: the build still succeeds.
        Assert.Equal(0, exit);
        Assert.Equal(["docs.json"], Entries(Path.Combine(root, "docs", "generated")));
        Assert.Contains("WRN TRULIC4012", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LinksIdentifyTheLocalSourceAndOnlyTheRequestedArtifact(bool json)
    {
        var root = Workspace(json
            ? """{ "docs": { "source":"links","formats": ["markdown", "html", "json"] } }"""
            : """{ "docs": { "source":"links","formats": ["markdown", "html"] } }""");
        const string relative = "Fees 50%/Å (#1).trulic";
        const string url = "../../Fees%2050%25/%C3%85%20%28%231%29.trulic";
        Directory.CreateDirectory(Path.Combine(root, "Fees 50%"));
        File.Move(Path.Combine(root, "M.trulic"), Path.Combine(root, relative));
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");
        Assert.True(exit == 0, output);
        var folder = Path.Combine(root, "docs", "generated");
        string Read(string name) => File.ReadAllText(Path.Combine(folder, name));
        var html = Read("index.html");
        Assert.Equal($"[Source file]({url})", Read("Test.Docs.Page.md").Split('\n').Single(line => line.StartsWith("[Source file]", StringComparison.Ordinal)));
        Assert.Contains($"<a href=\"{url}\">Source file</a>", html);
        Assert.Equal(json, html.Contains("href=\"docs.json\"", StringComparison.Ordinal));
        Assert.Equal(json, Read("README.md").Contains("[docs.json](docs.json)", StringComparison.Ordinal));
        if (json)
        {
            using var model = System.Text.Json.JsonDocument.Parse(Read("docs.json"));
            Assert.Equal(relative, model.RootElement.GetProperty("modules")[0].GetProperty("sourceFile").GetString());
        }
    }

    [Fact]
    public void MarkdownAndJson_WriteBoth()
    {
        var root = Workspace("""{ "docs": { "formats": ["json", "markdown"] } }""");

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(0, exit);
        Assert.Equal(
            ["README.md", "Test.Docs.Page.md", "docs.json"],
            Entries(Path.Combine(root, "docs", "generated")));
    }

    [Fact]
    public void HtmlAlone_WritesOnlyTheOnePage_WithThePinnedMermaid()
    {
        var root = Workspace("""{ "docs": { "formats": ["html"] } }""");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(0, exit);
        Assert.Equal(["index.html"], Entries(Path.Combine(root, "docs", "generated")));
        Assert.DoesNotContain("TRULIC4012", output, StringComparison.Ordinal);
        var html = File.ReadAllText(Path.Combine(root, "docs", "generated", "index.html"));
        // The index, the module page and the whole-system sections, in sidebar order.
        Assert.Equal(
            [
                "<section id=\"index\" class=\"page\">",
                "<section id=\"m-Test.Docs.Page\" class=\"page module\">",
                "<section id=\"trust-report\" class=\"page\">",
                "<section id=\"unresolved-comparisons\" class=\"page\">",
                "<section id=\"extern-justifications\" class=\"page\">",
                "<section id=\"obligation-map\" class=\"page\">",
            ],
            html.Split('\n').Where(l => l.StartsWith("<section id=", StringComparison.Ordinal)));
        Assert.Contains("\n<script>\n" + Docs.MermaidScript.Text.Replace("</script", "<\\/script", StringComparison.Ordinal), html, StringComparison.Ordinal);
    }

    [Fact]
    public void AllThreeFormats_WriteThePages_TheArtifact_AndThePage()
    {
        var root = Workspace("""{ "docs": { "formats": ["markdown", "json", "html"] } }""");

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(0, exit);
        Assert.Equal(
            ["README.md", "Test.Docs.Page.md", "docs.json", "index.html"],
            Entries(Path.Combine(root, "docs", "generated")));

        var onlyMarkdown = Workspace("""{ "docs": { "formats": ["markdown"] } }""");
        Assert.Equal(0, CliCommandHarness.RunIn<CompileCommand>(onlyMarkdown, "compile").Item1);
        byte[] Page(string directory) => File.ReadAllBytes(Path.Combine(directory, "docs", "generated", "Test.Docs.Page.md"));
        Assert.Equal(Page(onlyMarkdown), Page(root));
    }

    [Fact]
    public void AnUnknownFormat_StopsTheBuild_AndLeavesTheFolderAlone()
    {
        var root = Workspace("""{ "docs": { "formats": ["markdown", "xml"] } }""");
        var generated = Path.Combine(root, "docs", "generated");
        Directory.CreateDirectory(generated);
        File.WriteAllText(Path.Combine(generated, "README.md"), "the previous build's index");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(1, exit);
        Assert.Contains("ERR TRULIC", output, StringComparison.Ordinal);
        Assert.Equal(["README.md"], Entries(generated));
        Assert.Equal("the previous build's index", File.ReadAllText(Path.Combine(generated, "README.md")));
    }

    [Fact]
    public void FoldersALostBuildLeftBehind_AreSweptByTheNextBuild()
    {
        // A build that crashed between staging and swap, or lost a race,
        // leaves its staging or retired folder beside the output.
        var root = Workspace("{}");
        var docs = Path.Combine(root, "docs");
        Directory.CreateDirectory(Path.Combine(docs, ".generated-staging-0123", "nested"));
        Directory.CreateDirectory(Path.Combine(docs, ".generated-retired-4567"));
        File.WriteAllText(Path.Combine(docs, ".generated-retired-4567", "README.md"), "an old index");

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(0, exit);
        Assert.Equal(["generated"], Entries(docs));
    }

    [Fact]
    public async Task ASecondBuild_WaitsForTheDocsLock_ThenWritesItsDocs()
    {
        // Another `trulic compile` of the same system holds the docs lock
        // while it sweeps, renders and swaps. This build must not touch the
        // folders until the lock is free.
        var root = Workspace("{}");
        var docs = Path.Combine(root, "docs");
        Directory.CreateDirectory(Path.Combine(docs, ".generated-staging-89ab"));
        Directory.CreateDirectory(Path.Combine(root, ".trulic"));
        using var waiting = new ManualResetEventSlim();
        using var _ = DocsOutput.Override(new DocsOutputHooks(LockWaiting: waiting.Set));
        Task<(int ExitCode, string Output)> build;
        using (new FileStream(
            Path.Combine(root, ".trulic", "docs.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            build = Task.Run(() => CliCommandHarness.RunIn<CompileCommand>(root, "compile"));
            Assert.True(waiting.Wait(TimeSpan.FromSeconds(60)), "the build did not wait for the docs lock");
            Assert.False(build.IsCompleted);
            Assert.Equal([".generated-staging-89ab"], Entries(docs));
        }

        var (exit, output) = await build.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(0, exit);
        Assert.Single(
            output.Split('\n'),
            l => l.TrimEnd('\r') == "Waiting for another build of this system to finish writing its docs.");
        Assert.Equal(["generated"], Entries(docs));
    }

    [Fact]
    public void AHeldDocsLock_TimesOutWithAnActionableError()
    {
        var root = Workspace("{}");
        Directory.CreateDirectory(Path.Combine(root, ".trulic"));
        using var _ = DocsOutput.Override(new DocsOutputHooks(LockTimeout: TimeSpan.FromMilliseconds(150)));
        using var held = new FileStream(
            Path.Combine(root, ".trulic", "docs.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(1, exit);
        var joined = output.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal);
        Assert.Contains("Error: could not write the docs", joined, StringComparison.Ordinal);
        Assert.Contains("timed out", joined, StringComparison.Ordinal);
        Assert.DoesNotContain("Docs: ", output, StringComparison.Ordinal);
    }

    [Fact]
    public void ADocsPathThatIsAFile_IsACleanError_WithNoDocsLine()
    {
        var root = Workspace("{}");
        File.WriteAllText(Path.Combine(root, "docs"), "not a folder");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

        Assert.Equal(1, exit);
        Assert.Single(output.Split('\n'), l => l.StartsWith("Error: could not write the docs", StringComparison.Ordinal));
        // A long temp path wraps at the console width; joined, the line is whole.
        Assert.Contains(
            $"Error: could not write the docs into {Path.Combine(root, "docs", "generated")}: ",
            output.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal),
            StringComparison.Ordinal);
        Assert.DoesNotContain("Docs: ", output, StringComparison.Ordinal);
        Assert.Equal("not a folder", File.ReadAllText(Path.Combine(root, "docs")));
    }

    [Fact]
    public void AnOldFolderThatCannotBeDeleted_Warns_AndTheBuildStillPasses()
    {
        var root = Workspace("{}");
        var docs = Path.Combine(root, "docs");
        Directory.CreateDirectory(Path.Combine(docs, "generated"));
        string? retired = null;
        using (DocsOutput.Override(new DocsOutputHooks(DeleteRetired: directory =>
        {
            retired = directory;
            throw new IOException("the folder is locked");
        })))
        {
            var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

            Assert.Equal(0, exit);
            Assert.NotNull(retired);
            // The 200-column test console wraps the line; joined, it is whole.
            Assert.Contains(
                $"Warning: the previous docs folder {retired} could not be deleted: the folder is locked. "
                + "The next build removes it.",
                output.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal),
                StringComparison.Ordinal);
            Assert.DoesNotContain("Could not replace", output, StringComparison.Ordinal);
            Assert.Contains(
                $"Docs: 2 file(s) written to {Path.Combine(root, "docs", "generated")}.",
                output.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal),
                StringComparison.Ordinal);
            Assert.Equal(["README.md", "Test.Docs.Page.md"], Entries(Path.Combine(docs, "generated")));
        }
    }

    [Fact]
    public void AFailedSwap_IsAnError_AndLeavesTheOldFolderInPlace()
    {
        var root = Workspace("{}");
        var generated = Path.Combine(root, "docs", "generated");
        Directory.CreateDirectory(generated);
        File.WriteAllText(Path.Combine(generated, "README.md"), "the previous build's index");
        using (DocsOutput.Override(new DocsOutputHooks(MoveStaging: (_, _) => throw new IOException("a file in it is open"))))
        {
            var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(root, "compile");

            Assert.Equal(1, exit);
            // A long temp path wraps at the console width; collapse line breaks before matching prose.
            var joined = System.Text.RegularExpressions.Regex.Replace(output, @"\s+", " ");
            Assert.Contains(
                $"Error: could not write the docs into {generated}: a file in it is open. "
                + "The previous docs in this folder were not replaced and are stale.",
                joined,
                StringComparison.Ordinal);
            Assert.DoesNotContain("Docs: ", output, StringComparison.Ordinal);
            Assert.Equal("the previous build's index", File.ReadAllText(Path.Combine(generated, "README.md")));
            Assert.Equal(["generated"], Entries(Path.Combine(root, "docs")));
        }
    }
}
