using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Trulic.Cli.Build;
using Trulic.Cli.Commands;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Cli.Tests;

public sealed class ExplorationCommandTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-explore-").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private void Write(string source, string config = "{}")
    {
        File.WriteAllText(Path.Combine(_root, "Rule.trulic"), source + "\n");
        File.WriteAllText(Path.Combine(_root, "trulic.json"), config);
    }

    private string[] Compile(int expected, params string[] args)
    {
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", args);
        Assert.True(exit == expected, output);
        return ExplorationLines(output);
    }

    private static string[] ExplorationLines(string output) =>
        output.ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith("Explor", StringComparison.Ordinal)).ToArray();

    [Theory]
    [InlineData(1024, "Budget, 4 checked, 0 excluded, 0 lost.", "")]
    [InlineData(1025, "Incomplete, 3 checked, 0 excluded, 1 lost, decimal grid exceeds the sampling budget.", " 1 gap(s).")]
    public void SampledRoundingRespectsTheDecimalGridLimit(int places, string detail, string gaps)
    {
        Write($$"""
            module GridBudget
            pure Fine(x: Rational): Rational {
                return x rounded HalfUp to {{places}}

                verify "row" { (1.0) == 1.0 }
            }
            """);
        Assert.Equal([
            $"Explore GridBudget.Fine: {detail}",
            $"Exploration: 4/4 inputs, seed 42, engines evaluator, 0 failures.{gaps}"
        ], Compile(1, "--explore", "--explore-budget", "4"));
    }

    [Fact]
    public void ACallerCheckDoesNotNarrowAPrivateRulesDomain()
    {
        Write("""
            module Test

            private pure Twice(n: Integer): Integer {
              return n * 2
            }

            error E { Invalid }
            pure Boxes(n: Integer): Integer
              rejects E
              check n >= 0 && n <= 100 rejects E.Invalid
            {
              return Twice(n)
              verify "limits" {
                (-1) rejects E.Invalid
                (101) rejects E.Invalid
                (0) == 0
                (100) == 200
              }
            }
            """);
        Assert.Equal([
            "Explore Test.Twice: Budget, 500 checked, 0 excluded, 0 lost, Defect, ArithmeticOverflow, case 3.",
            "Exploration: 1000/1000 inputs, seed 42, engines evaluator, 1 failures."
        ], Compile(1));
    }

    [Fact]
    public void AnExactGridDoesNotHideAnOverflow()
    {
        Write("""
            module Test

            pure Fine(i: Integer): Rational {
              let x = i rounded HalfUp to 1025
              return x + (i + 1)

              verify "row" {
                (1) == 3
              }
            }
            """);
        Assert.Equal([
            "Explore Test.Fine: Budget, 30 checked, 0 excluded, 0 lost, Defect, ArithmeticOverflow, case 7.",
            "Exploration: 30/30 inputs, seed 42, engines evaluator, 1 failures."
        ], Compile(1, "--explore", "--explore-budget", "30"));
    }

    [Fact]
    public void AnAdmissionDefectIsLostInsteadOfExcluded()
    {
        Write("""
            module Test

            type Positive: Integer
              check value + 1 > 0 rejects Negative
              verify "limits" {
                (-1) rejects Negative
                (0) == 0
              }

            pure Id(n: Positive): Integer {
              return n

              verify "identity" {
                (2) == 2
              }
            }
            """);
        Assert.Equal([
            "Explore Test.Id: Incomplete, 29 checked, 0 excluded, 1 lost, input evaluation failed.",
            "Exploration: 30/30 inputs, seed 42, engines evaluator, 0 failures. 1 gap(s)."
        ], Compile(0, "--explore", "--explore-budget", "30"));
    }

    [Fact]
    public void ExploreOrderHistoriesFromEntry()
    {
        Write("""
            module Test.Orders
            error E { Underpaid }
            union Status { Draft, Paid, Shipped }
            shape Order {
              Total: Integer
              Status: Status
              transitions on Status {
                init Draft
                Pay(amount: Integer): Draft => Paid
                  check amount == Total rejects E.Underpaid
                Ship: Paid => Shipped
                verify "one" {
                  Pay(Order.Small, 20) is { Status: Status.Paid }
                  then Ship() is { Status: Status.Shipped }
                  Pay(Order.Small, 19) rejects E.Underpaid
                }
              }
              example Small { Total: 20, Status: Status.Draft }
              example Large { Total: 40, Status: Status.Draft }
            }
            """, Guide);
        var lines = Compile(0, "--explore", "--explore-rule", "Test.Orders.Order", "--explore-budget", "50");
        const string bounds = "depth 4 of 4, 149 steps, 79 rejections, 0 assertion checks, 0 missed outcomes not reached, longer histories unchecked";
        Assert.Equal([
            $"Explore Test.Orders.Order: Budget, 50 checked, 0 excluded, 0 lost, {bounds}.",
            "Exploration: 50/50 inputs, seed 42, engines evaluator, 0 failures.",
        ], lines);
        Assert.Contains(bounds, Artifact("Test.Orders.md"));
        Assert.Contains(bounds, Artifact("index.html"));
        Assert.Contains(bounds, Artifact("docs.json"));
    }

    [Fact]
    public void TheGuideCountsTheMissedOutcomesOfUnsupportedOverloads()
    {
        Write("""
            module Test.Lights
            error E { Invalid }
            union Light {
              Off, On, Dim
              transitions {
                init Off
                Go(x: Integer) {
                  Off => On when x > 0
                  otherwise rejects E.Invalid
                }
                Go(x: Integer, y: Integer) {
                  Off => Dim when x > y
                  otherwise rejects E.Invalid
                }
                verify "go" {
                  Go(Off, 1) == On
                  Go(Off, 2, 1) == Dim
                }
              }
            }
            """, Guide);
        Compile(1, "--explore-rule", "Test.Lights.Light");
        var search = Assert.Single(Work().GetProperty("searches").EnumerateArray());
        Assert.Equal("Unavailable", search.GetProperty("stop").GetString());
        Assert.Equal("depth 0 of 4, 0 steps, 0 rejections, 0 assertion checks, 4 missed outcomes not reached, longer histories unchecked, unsupported: overloaded commands",
            search.GetProperty("reason").GetString());
    }

    private const string Either = """
        module Test.Fees

        pure Either(a: Boolean, b: Boolean): Boolean {
            return a || b

            verify "both" {
                (a: false, b: false) == false
                (a: true, b: false) == true
                (a: false, b: true) == true
            }
        }
        """;

    private const string Guide = """{"docs":{"formats":["json","markdown","html"]}}""";

    private string Artifact(string file) => File.ReadAllText(Path.Combine(_root, "docs/generated", file)).ReplaceLineEndings("\n");

    private JsonElement Work() => JsonSerializer.Deserialize<JsonElement>(Artifact("docs.json"))
        .GetProperty("modules")[0].GetProperty("work");

    [Theory]
    [InlineData(3, "Budget", "reached the input budget", 1)]
    [InlineData(4, "Exhausted", "checked the full admitted domain", 0)]
    public void TheGuideCountsEachBooleanPairOnce(int budget, string stop, string limit, int unresolved)
    {
        Write(Either, Guide);
        Compile(0, "--explore-engines", "both", "--explore-budget", budget.ToString());
        var root = JsonSerializer.Deserialize<JsonElement>(Artifact("docs.json"));
        var work = root.GetProperty("modules")[0].GetProperty("work");
        var sources = budget == 4 ? """{"Example":3,"Enumeration":4,"Draw":1}""" : """{"Example":3,"Draw":1}""";
        Assert.Equal($$"""
            {"target":"Test.Fees.Either","line":3,"column":1,"proofControl":false,"engines":"both","focus":"Routine","stop":"{{stop}}","population":4,"budget":{{budget}},"spent":{{budget}},"independent":1,"inputs":{{budget}},"checked":{{budget}},"excluded":0,"lost":0,"filterDefects":0,"evaluations":{{budget}},"emitted":{{budget}},"reused":0,"agreements":{{budget}},"sharedDefects":0,"disagreements":0,"sources":{{sources}},"generator":5,"seed":42,"withheld":false,"failed":false,"unresolved":{{(unresolved > 0 ? "true" : "false")}}}
            """, JsonSerializer.Serialize(Assert.Single(work.GetProperty("searches").EnumerateArray())));
        Assert.Equal(JsonSerializer.Serialize(work.GetProperty("totals")), JsonSerializer.Serialize(root.GetProperty("work")));
        var summary = $"- Exploration · questions 1, failures 0, unresolved {unresolved}.";
        var measurements = $"""
            - Inputs from the budget {budget}. Evaluator calls {budget}, emitted calls {budget}, reused observations 0.
            - Engine agreements {budget}, shared defects 0, disagreements 0. Lost inputs 0.
            """;
        var line = $"`Test.Fees.Either` arguments · routine check · {limit}. Population 4 before admission. Distinct inputs {budget} of {budget}, checked {budget}, excluded 0, lost 0. "
            + $"Evaluator calls {budget}. Emitted calls {budget}, agreements {budget}, shared defects 0, disagreements 0. Sources Example 3, "
            + (budget == 4 ? "Enumeration 4, " : "") + "Draw 1. Independent draws 1. Generator 5, seed 42.";
        Assert.Equal($"""
            - {line}
            {summary}
            {measurements}

            Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.
            """, Artifact("Test.Fees.md").Split("## Verification work\n\n")[1].Split("<a id=\"/evidence\"")[0].TrimEnd());
        var index = Artifact("README.md");
        Assert.Contains("- Results from 1 of 1 modules.\n" + summary + "\n", index);
        Assert.Equal(measurements, index.Split("## Engine measurements\n\n")[1].TrimEnd());
        Assert.True(index.IndexOf("Test.Fees.md", StringComparison.Ordinal) < index.IndexOf("Evaluator calls", StringComparison.Ordinal));
        var html = Artifact("index.html");
        var system = html.Split("<details class=\"fold evidence\"><summary>Show engine measurements</summary>");
        Assert.Equal(2, system.Length);
        Assert.DoesNotContain("Evaluator calls", system[0]);
        Assert.Contains($"<li>Exploration · questions 1, failures 0, unresolved {unresolved}.</li>", system[0]);
        Assert.Equal($"""
            <ul>
            <li>Inputs from the budget {budget}. Evaluator calls {budget}, emitted calls {budget}, reused observations 0.</li>
            <li>Engine agreements {budget}, shared defects 0, disagreements 0. Lost inputs 0.</li>
            </ul>
            """, system[1].Split("</details>")[0].Trim());
        Assert.Contains("</div>\n<h2>Verification work</h2>\n<section class=\"verification-work\">\n<ul>", html);
        var parts = html.Split("<details class=\"fold evidence\"><summary>How Trulic checked the inputs</summary>");
        Assert.Equal(2, parts.Length);
        var search = line.Split('`')[2].Split(" Evaluator calls");
        Assert.Contains("<li><code>Test.Fees.Either</code>" + search[0] + "</li>", parts[0]);
        Assert.Contains("<li><code>Test.Fees.Either</code> arguments. Evaluator calls" + search[1] + "</li>", parts[1].Split("</details>")[0]);
        Compile(0, "--no-explore");
        Assert.False(JsonSerializer.Deserialize<JsonElement>(Artifact("docs.json")).TryGetProperty("work", out _));
        Assert.DoesNotContain("Verification work", Artifact("Test.Fees.md"));
        Assert.DoesNotContain("Verification work", Artifact("index.html"));
    }

    [Fact]
    public void TheGuideKeepsTheOriginalSampleOnARepeatBuild()
    {
        File.WriteAllText(Path.Combine(_root, "Policy.trulic"), """
            module Audit.Policy
            pure Approved(n: Integer): Boolean {
                return n < 20
                verify "cutoff" {
                    (20) == false
                    (19) == true
                }
            }
            """);
        Write("""
            module Audit.Desk
            import Audit.Policy

            pure Quote(n: Integer): Boolean {
                return Approved(n)

                verify "example" { (20) == false }
                verify "same" forall (n) {
                    (n) == (n < 20)
                    (n) != (n >= 20)
                }
            }
            """, Guide);
        for (var build = 0; build < 2; build++)
        {
            Compile(0);
            var root = JsonSerializer.Deserialize<JsonElement>(Artifact("docs.json"));
            var work = root.GetProperty("work");
            Assert.Equal([1, 200, 200, 4], new[] { "samples", "sampleExecutions", "sampleReuses", "searches" }
                .Select(k => work.GetProperty(k).GetInt32()));
            var module = Assert.Single(root.GetProperty("modules").EnumerateArray(), m => m.GetProperty("name").GetString() == "Audit.Desk");
            var claim = Assert.Single(module.GetProperty("work").GetProperty("claims").EnumerateArray());
            Assert.Equal("sampled", claim.GetProperty("verdict").GetProperty("kind").GetString());
            Assert.Equal("OutOfModuleCall", claim.GetProperty("reason").GetString());
            Assert.Equal([200, 200], claim.GetProperty("sample").GetProperty("accepted").EnumerateArray().Select(n => n.GetInt32()));
            Assert.False(claim.TryGetProperty("independentCheck", out _));
        }
    }

    [Fact]
    public void TheGuideNamesTheAssertionThatNeededASolverInput()
    {
        Write("""
            module Audit.One
            error E { Invalid }
            pure One(n: Integer): Integer
              rejects E
              check n == 1 rejects E.Invalid
            {
              return n
              verify "works" {
                (0) rejects E.Invalid
                (1) == 1
              }
              verify "shift" forall (n) where n >= 0 {
                (n) == 1
                (n - 1234567) == 1
              }
            }
            """, Guide);
        Compile(0);
        var claim = Assert.Single(Work().GetProperty("claims").EnumerateArray());
        var counts = claim.GetProperty("sample").GetProperty("accepted").EnumerateArray().Select(n => n.GetInt32()).ToArray();
        Assert.True(counts is [> 0, 0]);
        Assert.Equal([2], claim.GetProperty("solverInputs").EnumerateArray().Select(n => n.GetInt32()));
        foreach (var file in new[] { "Audit.One.md", "index.html" })
            Assert.Contains("The evaluator confirmed a solver input for assertion 2.", Artifact(file));
        Compile(0);
        Assert.Equal(claim.GetRawText(), Assert.Single(Work().GetProperty("claims").EnumerateArray()).GetRawText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheGuideCountsProtectedQuestionsThatRemainOpen(bool includePublic)
    {
        const string visible = """
            pure Open(n: Integer): Integer {
              return n
              verify "one" { (1) == 1 }
            }
            """;
        Write("""
            module Test.Fees
            tag Secret redacts
            @Secret
            pure Fee(n: Integer): Integer {
              return n
              verify "one" { (1) == 1 }
            }
            """ + (includePublic ? "\n" + visible : ""), Guide);
        Compile(0, "--explore-budget", "10");
        var work = Work();
        var questions = includePublic ? 2 : 1;
        Assert.Equal(questions - 1, work.GetProperty("searches").GetArrayLength());
        Assert.Equal([questions, 1, 0, questions], new[] { "searches", "hiddenSearches", "failures", "unresolved" }
            .Select(k => work.GetProperty("totals").GetProperty(k).GetInt32()));
        const string scope = "These exploration counts cover disclosed questions only.";
        const string counts = "Inputs from the budget 5. Evaluator calls 5, emitted calls 0, reused observations 0.";
        foreach (var file in new[] { "README.md", "Test.Fees.md", "index.html" })
        {
            var page = Artifact(file);
            Assert.Contains($"Exploration · questions {questions}, failures 0, unresolved {questions}. Protected questions 1.", page);
            var pair = file == "index.html" ? $"<li>{scope}</li>\n<li>{counts}</li>" : $"- {scope}\n- {counts}";
            var expected = includePublic ? file == "index.html" ? 2 : 1 : 0;
            Assert.Equal(expected, page.Split(pair).Length - 1);
            Assert.Equal(expected, page.Split("Inputs from the budget").Length - 1);
        }
    }

    [Fact]
    public void TheGuideOmitsWorkWhenOnlyAProtectedClaimRemains()
    {
        Write("""
            module Test.Fees
            tag Secret redacts
            @Secret
            pure Fee(n: Integer): Integer {
              return n
              verify "one" { (1) == 1 }
              verify "identity" forall (n) { (n) == n }
            }
            """, Guide);
        Compile(0, "--no-explore");
        var root = JsonSerializer.Deserialize<JsonElement>(Artifact("docs.json"));
        Assert.False(root.GetProperty("modules")[0].TryGetProperty("work", out _));
        Assert.False(root.TryGetProperty("work", out _));
        foreach (var file in new[] { "README.md", "Test.Fees.md", "index.html" })
            Assert.DoesNotContain("Verification work", Artifact(file));
    }

    [Fact]
    public void AProtectedSampleKeepsTheProofExplanation()
    {
        Write("""
            module Test.Fees
            tag Secret redacts
            pure Fee(n: @Secret Integer): Integer {
              return n
              verify "one" { (1) == 1 }
              verify "identity" forall (n) where n > 0 { (n) == n }
            }
            """, """{"verify":{"collectProofEvidence":true}}""");
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "-v");
        Assert.Equal(0, exit);
        Assert.Equal("INF TRULIC3018 Rule.trulic(6,3): Proof 'identity' on `Test.Fees.Fee` has assumptions absent from an obligation's unsat core: [redacted]",
            Assert.Single(output.Split('\n').Select(line => line.Trim()), line => line.Contains("TRULIC3018", StringComparison.Ordinal)));
    }

    [Fact]
    public void TheGuideWithholdsTheSamplePositionOfAProtectedDecision()
    {
        File.WriteAllText(Path.Combine(_root, "Pin.trulic"), """
            module Audit.Codes
            tag Secret redacts
            pure Pin(): @Secret Integer {
                return 37
                verify "one" { () == 37 }
            }
            pure Shift(n: Integer): Integer {
                return n
                verify "one" { (1) == 1 }
            }
            """);
        const string rule = """
            module Audit.Desk
            import Audit.Codes
            pure Open(n: Integer): Boolean {
                return Shift(n) >= Pin()
                verify "low" { (1) == false }
                verify "small" forall (n) where Shift(n) > 0 && Shift(n) < 5000 {
                    (n) == false
                }
            }
            """;
        Write(rule, Guide);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.Equal(1, exit);
        Assert.Equal(["[redacted]"], output.Split('\n').Where(line => line.Contains("[redacted]", StringComparison.Ordinal))
            .Select(line => line.Trim()));
        var root = JsonSerializer.Deserialize<JsonElement>(Artifact("docs.json"));
        var module = Assert.Single(root.GetProperty("modules").EnumerateArray(), m => m.GetProperty("name").GetString() == "Audit.Desk");
        var claim = Assert.Single(module.GetProperty("work").GetProperty("claims").EnumerateArray());
        Assert.Equal("failed", claim.GetProperty("verdict").GetProperty("kind").GetString());
        Assert.False(claim.TryGetProperty("sample", out _));
        Assert.True(claim.GetProperty("withheld").GetBoolean());
        Assert.Equal([0, 0, 0], new[] { "samples", "sampleExecutions", "sampleReuses" }
            .Select(k => root.GetProperty("work").GetProperty(k).GetInt32()));
        foreach (var file in new[] { "Audit.Desk.md", "index.html" })
        {
            Assert.DoesNotContain("Sample attempts", Artifact(file));
            Assert.Contains("Check details withheld.", Artifact(file));
        }

        Write(rule.Replace("< 5000", "< 0", StringComparison.Ordinal), Guide);
        (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.Equal(1, exit);
        Assert.Equal("call to `Shift` reaches a function whose body is not visible in this module; the sampler did not answer either: [redacted]",
            Assert.Single(output.Split('\n').Select(line => line.Trim()), line => line.StartsWith("call to", StringComparison.Ordinal)));
    }

    private string[] Suggestions(string source, params string[] args)
    {
        Write("module Test.Fees\n" + source);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", ["--explore", .. args]);
        Assert.True(exit == 1, output);
        return output.ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith("Draft", StringComparison.Ordinal)).ToArray();
    }

    private string[] EditorLines(int line)
    {
        var path = Path.Combine(_root, "Rule.trulic");
        var config = Path.Combine(_root, "trulic.json");
        var workspace = new Lsp.TrulicWorkspace { ProjectConfig = TrulicProjectConfigLoader.Load(config).Config };
        workspace.InitializeRoot(_root, configPath: config);
        return EditorLines(workspace, path, line);
    }

    private static string[] EditorLines(Lsp.TrulicWorkspace workspace, string path, int line)
    {
        var uri = new Uri(path).AbsoluteUri;
        workspace.OpenDocument(uri, File.ReadAllText(path), version: 1);
        var hover = Lsp.Handlers.HoverProvider.GetHover(workspace, uri, line, 6);
        Assert.NotNull(hover);
        return hover.Markdown.Split('\n').Where(l => l.StartsWith("Build exploration", StringComparison.Ordinal)
            || l.StartsWith("Draft ", StringComparison.Ordinal)).ToArray();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheEditorReadsTheDeclaringProjectsReport(bool reference)
    {
        var config = Path.Combine(_root, "trulic.json");
        File.WriteAllText(config, """{"projects":["a","b"]}""");
        string Member(string member, string module, int limit, string settings)
        {
            var directory = Directory.CreateDirectory(Path.Combine(_root, member)).FullName;
            File.WriteAllText(Path.Combine(directory, "trulic.json"), settings);
            var path = Path.Combine(directory, "Fee.trulic");
            File.WriteAllText(path, $$"""
                module {{module}}
                pure Fee(n: Integer): Integer {
                  return n > {{limit}} ? 12 : 5
                  verify "low" { (1) == 5 }
                }
                """);
            return path;
        }
        var a = Member("a", "Test.Shop", 20, reference ? """{"references":["../b"]}""" : "{}");
        var b = Member("b", reference ? "Test.Lib" : "Test.Shop", 40, "{}");
        if (reference) File.WriteAllText(Path.Combine(_root, "b", "Another.trulic"), "module Test.More\ntype Count: Integer\n");
        Compile(1, "--explore-budget", "30");
        var workspace = new Lsp.TrulicWorkspace();
        // A buffer can predate the workspace load, so its insertion order can differ from the build.
        workspace.OpenDocument(new Uri(b).AbsoluteUri, File.ReadAllText(b), version: 1);
        workspace.InitializeProjects(TrulicRoot.Open(config));
        static string[] Rows(string[] lines) => lines.Where(l => l.StartsWith("Draft ", StringComparison.Ordinal))
            .Select(l => l.Split('`')[1]).ToArray();
        Assert.Equal(["(20) == ___", "(21) == ___"], Rows(EditorLines(workspace, a, 2)));
        Assert.Equal(["(40) == ___", "(41) == ___"], Rows(EditorLines(workspace, b, 2)));
        workspace.ReceiveText(new Uri(b).AbsoluteUri, File.ReadAllText(b) + "\n", version: 2);
        Assert.Equal(reference ? [] : new[] { "(20) == ___", "(21) == ___" }, Rows(EditorLines(workspace, a, 2)));
    }

    [Fact]
    public void TheEditorFindsTheFolderNamedRule()
    {
        Write(Either.Replace("Test.Fees", "Fees", StringComparison.Ordinal),
            """{"module_names":{"mode":"folders","prefix":"Acme"}}""");
        Compile(0, "--explore-engines", "both", "--explore-rule", "Acme.Fees.Either");
        Assert.Equal(["Build exploration · rule · checked · Exhausted, 4 checked, 0 excluded, 0 lost · 4 agreements, 0 shared defects, 0 disagreements"],
            EditorLines(3));
    }

    [Fact]
    public void TheEditorDistinguishesEditsToTheSamePrecision()
    {
        Suggestions("""
            pure Third(n: Decimal): Rational {
              return n / 3.0 rounded HalfUp to 2
              verify "one" { (3.0) == 1.0 }
            }
            """);
        var gaps = EditorLines(2).Skip(1).SelectMany(line => line.Split(" · ")[2].Split(", "));
        Assert.Equal([
            "Test.Fees.Third RoundingDigitStep at 3:10–3:37 `to 2` -> `to 1`",
            "Test.Fees.Third RoundingDigitStep at 3:10–3:37 `to 2` -> `to 3`",
            "Test.Fees.Third RoundingModeFlip at 3:10–3:37 `HalfUp` -> `HalfDown`"
        ], gaps.Order(StringComparer.Ordinal));
    }

    private const string AllSuggested = "Drafts leave 0 variant(s) and 0 outcome(s) without a suggestion. Only completed examples count.";

    [Fact]
    public void ReplayTheMutationInputWhenTheSearchCannotReachTheBoundary()
    {
        string[] expected = [
            "Draft Test.Fees.Fee: (8743) == ___ could address 1 additional variant(s) and 0 additional outcome(s), 0 already suggested.",
            AllSuggested
        ];
        const string rule = """
            pure Fee(n: Integer): Integer {
              return n > 8743 ? 5 : 6
              verify "both" {
                (0) == 6
                (9000) == 5
              }
            }
            """;
        Assert.Equal(expected, Suggestions(rule, "--explore-budget", "2", "--update-baseline"));
        Assert.Equal(expected, Suggestions(rule, "--explore-budget", "2"));
    }

    [Fact]
    public void ABlankDraftNeedsOnlyThePublicInput()
    {
        const string rule = """
            union Charge { Fixed(Value: Integer) }
            pure Fee(n: Integer): Charge {
              return Charge.Fixed(n > 8743 ? 5 : 6)
              verify "both" {
                (0) == Charge.Fixed(6)
                (9000) == Charge.Fixed(5)
              }
            }
            """;
        string[] expected = [
            "Draft Test.Fees.Fee: (8743) == ___ could address 1 additional variant(s) and 0 additional outcome(s), 0 already suggested.",
            AllSuggested
        ];
        Assert.Equal(expected, Suggestions(rule, "--explore-budget", "2", "--update-baseline"));
        Assert.Equal(expected, Suggestions(rule, "--explore-budget", "2"));
    }

    [Fact]
    public void AProtectedDifferenceCannotSupplyAReusableInput()
    {
        const string rule = """
            tag Secret redacts
            @Secret
            pure Fee(n: Integer): Integer {
              return n > 8743 ? 5 : 6
              verify "both" {
                (0) == 6
                (9000) == 5
              }
            }
            """;
        string? baseline = null;
        foreach (var args in new[] { new[] { "--update-baseline" }, new[] { "--update-baseline" }, Array.Empty<string>() })
        {
            Assert.Equal(["Drafts leave 1 variant(s) and 0 outcome(s) without a suggestion. Only completed examples count."],
                Suggestions(rule, args));
            var saved = File.ReadAllText(Path.Combine(_root, "mutation-baseline.json"));
            baseline ??= saved;
            Assert.Equal(baseline, saved);
            var evidence = File.ReadAllText(Path.Combine(_root, ".trulic", "mutation-results.json"));
            using var json = JsonDocument.Parse(evidence);
            var entry = json.RootElement.GetProperty("Declarations").GetProperty("Test.Fees.Fee");
            var survivor = Assert.Single(entry.GetProperty("Survivors").EnumerateArray());
            Assert.DoesNotContain("8743", survivor.GetRawText(), StringComparison.Ordinal);
            Assert.False(survivor.TryGetProperty("Input", out _));
            Assert.Equal("Indistinguishable", Assert.Single(entry.GetProperty("Details").EnumerateArray()).GetProperty("Verdict").GetString());
        }
    }

    [Fact]
    public void TwoEditsAtOneBoundaryLeaveRoomForASecondBoundary() =>
        Assert.Equal([
            "Draft Test.Fees.Fee: (8743) == ___ could address 2 additional variant(s) and 0 additional outcome(s), 0 already suggested.",
            "Draft Test.Fees.Fee: (9897) == ___ could address 1 additional variant(s) and 0 additional outcome(s), 0 already suggested.",
            AllSuggested
        ], Suggestions("""
            pure Fee(n: Integer): Integer {
              return (n > 8743 ? 5 : 6) + (n > 8743 ? 1 : 2) + (n > 9897 ? 3 : 4)
              verify "both" {
                (0) == 12
                (10000) == 9
              }
            }
            """, "--explore-budget", "6"));

    [Fact]
    public void OneCallerDraftCanReachTwoOwnersOutcomes() =>
        Assert.Equal([
            "Draft Test.Fees.Price: (true) == ___ could address 0 additional variant(s) and 2 additional outcome(s), 0 already suggested.",
            AllSuggested
        ], Suggestions("""
            pure Clamp(flag: Boolean): Integer {
              return flag ? 1 : 0
              verify "zero" { (false) == 0 }
            }
            pure Price(flag: Boolean): Integer {
              return flag ? Clamp(flag) : 9
              verify "default" { (false) == 9 }
            }
            """));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHelperInATypeCheckCanChangeTheCallersRejection(bool alias)
    {
        const string shape = """
            shape Positive {
              First: Integer
              check Boundary(First) rejects E.Invalid
            }
            pure Wrap(n: Integer): Integer rejects E {
              let p = Positive { First: n }
              return p.First
            """;
        const string landing = """
            type Positive: Integer
              check Boundary(value) rejects E.Invalid
            pure Wrap(n: Integer): Positive rejects E {
              return n
            """;

        Assert.Equal([
            "Draft Test.Fees.Wrap: (0) == ___ could address 1 additional variant(s) and 0 additional outcome(s), 0 already suggested.",
            AllSuggested
        ], Suggestions($$"""
            error E { Invalid }
            pure Boundary(n: Integer): Boolean {
              return n > 0
              verify "valid" {
                (1) == true
                (-1) == false
              }
            }
            {{(alias ? landing : shape)}}
              verify "inputs" {
                (1) == 1
                (-1) rejects E.Invalid
              }
            }
            """, "--explore-rule", "Test.Fees.Wrap", "--explore-budget", "30"));
    }

    [Fact]
    public void AnUnusedPayloadTypeDoesNotAddItsChecksToTheSelectedRule()
    {
        const string source = """
            error E { Invalid }
            union Reply {
              Empty
              Other(Info: Positive)
            }
            pure Boundary(n: Integer): Boolean {
              return n > 0
              verify "valid" {
                (1) == true
                (-1) == false
              }
            }
            type Positive: Integer
              check Boundary(value) rejects E.Invalid
              verify "bounds" {
                (1) == 1
                (-1) rejects E.Invalid
              }
            pure Wrap(n: Integer): Reply {
              return Reply.Empty
              verify "inputs" { (0) == Reply.Empty }
            }
            """;
        Assert.Empty(Suggestions(source, "--explore-rule", "Test.Fees.Wrap"));
        Assert.Equal([
            "Draft Test.Fees.Boundary: (0) == ___ could address 1 additional variant(s) and 0 additional outcome(s), 0 already suggested.",
            AllSuggested
        ], Suggestions(source, "--explore-rule", "Test.Fees.Boundary"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnExcludedVariantKeepsTheOriginalOutcomeAndOtherDifferences(bool survivor) =>
        Assert.Equal([
            $"Draft Test.Fees.Wrap: (Positive {{ First: 1 }}) == ___ could address {(survivor ? 1 : 0)} additional variant(s) and 1 additional outcome(s), 0 already suggested.",
            "Drafts leave 1 variant(s) and 1 outcome(s) without a suggestion. Only completed examples count."
        ], Suggestions($$"""
            error E { Invalid }
            pure Boundary(n: Integer): Boolean {
              return n >= 1
              verify "valid" {
                (5) == true
                (-1) == false
              }
            }
            shape Positive {
              First: Integer
              check Boundary(First) rejects E.Invalid
            }
            pure Wrap(p: Positive): Integer {
              let q = Positive { First: p.First }
              return {{(survivor ? "q.First > 1 ? 5 : 77" : "q.First == 1 ? 77 : 5")}}
              verify "normal" { (Positive { First: 5 }) == 5 }
            }
            """, "--explore-rule", "Test.Fees.Wrap", "--explore-budget", "30"));

    [Fact]
    public void AParameterCheckDoesNotEarnAnOutcomeForTheRule() =>
        Assert.Empty(Suggestions("""
            error E { Invalid }
            pure InRange(n: Integer): Boolean {
              return n >= 1 && n <= 1000
              verify "range" {
                (5) == true
                (-1) == false
                (5000) == false
              }
            }
            type Weight: Integer
              check InRange(value) rejects E.Invalid
            pure Fee(w: Weight): Integer {
              return w >= 1000 ? 12 : 5
              verify "rates" {
                (10) == 5
                (1) == 5
                (1000) == 12
              }
            }
            """, "--explore-rule", "Test.Fees.Fee", "--explore-budget", "30"));

    [Fact]
    public void AFinitePopulationDoesNotCapComparisonsAcrossVariants()
    {
        Assert.Equal([
            "Draft Test.Fees.Allowed: (true, false, true) == ___ could address 2 additional variant(s) and 0 additional outcome(s), 0 already suggested.",
            "Draft Test.Fees.Allowed: (false, false, true) == ___ could address 2 additional variant(s) and 0 additional outcome(s), 0 already suggested.",
            "Draft Test.Fees.Allowed: (false, true, false) == ___ could address 1 additional variant(s) and 0 additional outcome(s), 1 already suggested.",
            AllSuggested
        ], Suggestions("""
            pure Allowed(member: Boolean, paid: Boolean, open: Boolean): Boolean {
              return (member && paid) || (member && open) || (paid && open)
              verify "one" {
                (member: true, paid: true, open: true) == true
              }
            }
            """));
        Assert.Equal([
            "Build exploration · rule · checked · Exhausted, 8 checked, 0 excluded, 0 lost · evaluator only",
            "Draft `(true, false, true) == ___` · new gaps · Test.Fees.Allowed BooleanConnectiveSwap at 3:11–3:64 `||` -> `&&`, Test.Fees.Allowed BooleanConnectiveSwap at 3:11–3:46 `||` -> `&&`",
            "Draft `(false, false, true) == ___` · new gaps · Test.Fees.Allowed BooleanConnectiveSwap at 3:31–3:45 `&&` -> `||`, Test.Fees.Allowed BooleanConnectiveSwap at 3:51–3:63 `&&` -> `||`",
            "Draft `(false, true, false) == ___` · new gaps · Test.Fees.Allowed BooleanConnectiveSwap at 3:11–3:25 `&&` -> `||` · already suggested · Test.Fees.Allowed BooleanConnectiveSwap at 3:51–3:63 `&&` -> `||`"
        ], EditorLines(2));
        Compile(1, "--no-explore");
        Assert.Empty(EditorLines(2));
    }

    [Fact]
    public void TryNewBoundariesBeforeExistingRowsAndDraws() =>
        Assert.Equal([
            "Draft Test.Fees.Fee: (1001) == ___ could address 1 additional variant(s) and 1 additional outcome(s), 0 already suggested.",
            "Draft Test.Fees.Fee: (20) == ___ could address 1 additional variant(s) and 0 additional outcome(s), 0 already suggested.",
            "Draft Test.Fees.Fee: (1000) == ___ could address 1 additional variant(s) and 0 additional outcome(s), 0 already suggested.",
            AllSuggested
        ], Suggestions("""
            pure Fee(n: Integer): Integer {
              if (n > 1000) { return 12 }
              return n > 20 ? 7 : 5
              verify "normal" {
                (10) == 5
                (30) == 7
                (31) == 7
                (32) == 7
                (33) == 7
                (34) == 7
                (35) == 7
                (36) == 7
              }
            }
            """, "--explore-budget", "30"));

    [Fact]
    public void DraftsCanAddressDifferentGapsWithoutClosingThem()
    {
        Write("""
            module Test.Fees
            pure Fee(n: Integer): Integer {
              return n > 20 ? 12 : 5
              verify "low" { (10) == 5 }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--explore-budget", "30");
        Assert.Equal(1, exit);
        Assert.Equal([
            "Draft Test.Fees.Fee: (20) == ___ could address 1 additional variant(s) and 0 additional outcome(s), 0 already suggested.",
            "Draft Test.Fees.Fee: (21) == ___ could address 0 additional variant(s) and 1 additional outcome(s), 0 already suggested.",
            "Drafts leave 0 variant(s) and 0 outcome(s) without a suggestion. Only completed examples count."
        ], output.ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith("Draft", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADraftCannotChangeTheMutationVerdict(bool protect)
    {
        const string rule = """
            module Test.Fees
            pure Fee(n: Integer): Integer {
              return n > 20 ? 12 : 5
              verify "rates" {
                (10) == 5
                (30) == 12
              }
            }
            """;
        Write(protect ? rule.Replace("pure Fee", "tag Secret redacts\n@Secret\npure Fee", StringComparison.Ordinal) : rule);
        string[] Drafts(int expected, params string[] args)
        {
            var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", args);
            Assert.True(exit == expected, output);
            return output.ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith("Draft", StringComparison.Ordinal)).ToArray();
        }

        Assert.Empty(Drafts(1, "--no-explore"));
        string[] drafts = protect
            ? ["Drafts leave 1 variant(s) and 0 outcome(s) without a suggestion. Only completed examples count."]
            : [
                "Draft Test.Fees.Fee: (20) == ___ could address 1 additional variant(s) and 0 additional outcome(s), 0 already suggested.",
                "Drafts leave 0 variant(s) and 0 outcome(s) without a suggestion. Only completed examples count."
            ];
        Assert.Equal(drafts, Drafts(1, "--explore-budget", "30"));
        Write(rule.Replace("(10) == 5", "(10) == 5\n    (20) == 5", StringComparison.Ordinal));
        Assert.Empty(Drafts(0, "--explore-budget", "30"));
    }

    [Fact]
    public void ACompleteComparisonNeedsAllFourInputs()
    {
        Write(Either);
        Assert.Equal(["Exploration: 4/1000 inputs, seed 42, engines evaluator, 0 failures."], Compile(0));
        Assert.Empty(Compile(0, "--no-explore"));
        Assert.Equal([
            "Explore Test.Fees.Either: Budget, 3 checked, 0 excluded, 0 lost, population 4.",
            "Exploration: 3/3 inputs, seed 42, engines evaluator, 0 failures."
        ], Compile(0, "--explore", "--explore-budget", "3"));
        Write(Either, """{"verify":{"explore":{"rule":"Test.Fees.Either","budget":4,"seed":9,"engines":"evaluator"}}}""");
        Assert.Equal([
            "Explore Test.Fees.Either: Exhausted, 4 checked, 0 excluded, 0 lost, population 4.",
            "Exploration: 4/4 inputs, seed 9, engines evaluator, 0 failures."
        ], Compile(0, "--explore"));
        Assert.Equal([
            "Explore Test.Fees.Either: Exhausted, 4 checked, 0 excluded, 0 lost, population 4.",
            "Exploration: 4/6 inputs, seed 1, engines both, 0 failures."
        ], Compile(0, "--explore", "--explore-budget", "6", "--explore-seed", "1", "--explore-engines", "both"));
        Assert.Equal(["Exploration failed: no rule or transition owner matches the selected name in this project."],
            Compile(1, "--explore-rule", "Test.Fees.Unknown"));
    }

    [Fact]
    public void SkipOverridesAWorkspaceSelectorAndRejectsConflictingOptions()
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"),
            """{"projects":["a"],"verify":{"explore":{"rule":"Missing.Rule"}}}""");
        var member = Directory.CreateDirectory(Path.Combine(_root, "a")).FullName;
        File.WriteAllText(Path.Combine(member, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(member, "Rule.trulic"), Either + "\n");
        Assert.Empty(Compile(0, "--no-explore"));
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--no-explore", "--explore-seed", "1");
        Assert.Equal(1, exit);
        Assert.Equal("Error: --no-explore cannot be combined with exploration options.", output.Trim());
    }

    [Theory]
    [InlineData("--explore-rule", "  ", "a fully qualified rule")]
    [InlineData("--explore-budget", "1.5", "an integer from 1 to 100000")]
    [InlineData("--explore-budget", "0", "an integer from 1 to 100000")]
    [InlineData("--explore-budget", "100001", "an integer from 1 to 100000")]
    [InlineData("--explore-seed", "2147483648", "an integer from 0 to 2147483647")]
    [InlineData("--explore-engines", "other", "both or evaluator")]
    [InlineData("--explore-claims", "yes", "on or off")]
    public void InvalidOption(string name, string value, string expected)
    {
        Write(Either);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", name, value);
        Assert.Equal(1, exit);
        Assert.Equal($"Error: {name} requires {expected}.", output.Trim());
    }

    [Fact]
    public void ASharedDefectFailsReportsAndCannotReplaceTheBaseline()
    {
        Write("""
            module Test.Fees

            pure Double(n: Integer): Integer {
                return n * 2

                verify "low" { (2) == 4 }
                verify "sum" forall (n) where n >= 0 && n <= 100 {
                    (n) == n + n
                }
            }
            """, """{"verify":{"failOn":[]},"docs":{"formats":["json","markdown"]}}""");
        Assert.Empty(Compile(0, "--no-explore"));
        Assert.Equal([
            "Explore Test.Fees.Double: Budget, 1000 checked, 0 excluded, 0 lost, Defect, ArithmeticOverflow, case 3.",
            "Exploration: 1000/1000 inputs, seed 42, engines evaluator, 1 failures."
        ], Compile(1));
        var lines = Compile(1, "--explore", "--explore-engines", "both", "--explore-budget", "25", "--update-baseline",
            "--report", "junit=x.xml", "--report", "trx=y.trx");
        Assert.Equal([
            "Explore Test.Fees.Double: Budget, 25 checked, 0 excluded, 0 lost, Defect, ArithmeticOverflow, case 7.",
            "Explore Test.Fees.Double claim at 7:5 assertion 1: proof control, 4 checked, 21 excluded, 0 lost.",
            "Exploration: 25/25 inputs, seed 42, engines both, 1 failures.",
            "Exploration failed. The mutation baseline stays unchanged."
        ], lines);
        Assert.Equal([
            "Build exploration · rule · **Defect** · ArithmeticOverflow · `n = 9223372036854775807` · Budget, 25 checked, 0 excluded, 0 lost · 19 agreements, 6 shared defects, 0 disagreements",
            "Build exploration · claim at line 7, assertion 1 · checked · Budget, 4 checked, 21 excluded, 0 lost · evaluator only · proof control"
        ], EditorLines(3));
        Assert.False(File.Exists(Path.Combine(_root, "mutation-baseline.json")));
        using var docs = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "docs/generated/docs.json")));
        var work = docs.RootElement.GetProperty("modules")[0].GetProperty("work");
        var calls = work.GetProperty("searches")[0];
        Assert.Equal("Defect", calls.GetProperty("finding").GetString());
        Assert.Equal("ArithmeticOverflow", calls.GetProperty("failure").GetString());
        Assert.Equal("n = 9223372036854775807", calls.GetProperty("input").GetString());
        Assert.Equal([19, 6, 0], new[] { "agreements", "sharedDefects", "disagreements" }.Select(k => calls.GetProperty(k).GetInt32()));
        Assert.Equal("proven", work.GetProperty("claims")[0].GetProperty("verdict").GetProperty("kind").GetString());
        var control = work.GetProperty("searches")[1];
        Assert.True(control.GetProperty("proofControl").GetBoolean());
        Assert.Equal([0, 4, 21, 4, 0], new[] { "spent", "checked", "excluded", "evaluations", "emitted" }
            .Select(k => control.GetProperty(k).GetInt32()));
        Assert.Equal([25, 29, 25, 1], new[] { "spent", "evaluations", "emitted", "failures" }
            .Select(k => docs.RootElement.GetProperty("work").GetProperty(k).GetInt32()));
        Assert.Contains("- **Build:** failed in this module (exploration failed)\n", Artifact("Test.Fees.md"));
        var build = docs.RootElement.GetProperty("build");
        Assert.Equal("failed", build.GetProperty("outcome").GetString());
        Assert.Equal(["exploration failed"], build.GetProperty("reasons").EnumerateArray().Select(e => e.GetString()));
        var junit = XDocument.Load(Path.Combine(_root, "x.xml"));
        Assert.Equal("1", junit.Root!.Attribute("failures")!.Value);
        Assert.Equal("Explore Test.Fees.Double", Assert.Single(junit.Descendants("failure")).Parent!.Attribute("name")!.Value);
        var trx = XDocument.Load(Path.Combine(_root, "y.trx"));
        var ns = trx.Root!.Name.Namespace;
        var results = trx.Descendants(ns + "UnitTestResult").ToArray();
        Assert.Equal("Explore Test.Fees.Double", Assert.Single(results.Where(r => (string?)r.Attribute("outcome") == "Failed")).Attribute("testName")!.Value);
        var counters = trx.Descendants(ns + "Counters").Single();
        Assert.Equal(1, (int)counters.Attribute("failed")!);
        Assert.Equal(results.Length, (int)counters.Attribute("total")!);
    }

    [Fact]
    public void AnIndependentAssertionExposesTheWrongDiscount()
    {
        const string rule = """
            module Test.Discount

            pure Due(total: Integer, discounted: Boolean): Integer {
                return discounted && total == 10 ? 11 : total

                verify "regular" {
                    (total: 10, discounted: false) == 10
                    (total: 10, discounted: true) == 11
                    (total: 1, discounted: true) == 1
                }
            """;
        Write(rule + "\n}");
        var calls = Compile(0, "--explore", "--explore-budget", "40");
        Assert.Equal([
            "Explore Test.Discount.Due: Budget, 40 checked, 0 excluded, 0 lost.",
            "Exploration: 40/40 inputs, seed 42, engines evaluator, 0 failures."
        ], calls);
        Write(rule + "\n" + """
                verify "never more" forall (amount: Integer, discounted) where amount == 10 {
                    (total: amount, discounted: discounted) <= amount
                }
            }
            """, """{"verify":{"failOn":[],"explore":{"budget":40}}}""");
        Assert.Equal(calls, Compile(0, "--explore", "--explore-claims", "off"));
        Assert.Equal([
            "Explore Test.Discount.Due: Budget, 20 checked, 0 excluded, 0 lost.",
            "Explore Test.Discount.Due claim at 11:5 assertion 1: Budget, 2 checked, 18 excluded, 0 lost, Violation, assertion failed, case 3.",
            "Exploration: 40/40 inputs, seed 42, engines evaluator, 1 failures."
        ], Compile(1, "--explore"));
    }

    [Fact]
    public void AnUnavailableRuleDoesNotSpendTheNextRulesBudget()
    {
        Write(Either.Replace("pure Either", """
            trait Named { Name: String }
            shape Order : Named { Name: String }

            pure Count(named: Named): Integer {
                return named.Name.Length

                verify "two" { (Order { Name: "ab" }) == 2 }
            }

            pure Either
            """, StringComparison.Ordinal));
        Assert.Equal([
            "Explore Test.Fees.Count: Unavailable, 0 checked, 0 excluded, 0 lost, no generator for Named.",
            "Explore Test.Fees.Either: Exhausted, 4 checked, 0 excluded, 0 lost, population 4.",
            "Exploration: 4/4 inputs, seed 42, engines evaluator, 0 failures. 1 gap(s)."
        ], Compile(0, "--explore", "--explore-budget", "4"));
    }

    [Fact]
    public void AProofControlUsesTheSelectedAssertionsParameterSlots()
    {
        Write(Either.Replace("verify \"both\"", """
            verify "identity" forall (x: Boolean) {
                    (a: false, b: x) == x
                    (a: x, b: false) == x
                }

                verify "both"
            """, StringComparison.Ordinal));
        Assert.Equal([
            "Explore Test.Fees.Either: Budget, 2 checked, 0 excluded, 0 lost, population 4.",
            "Explore Test.Fees.Either claim at 6:5 assertion 1: proof control, 2 checked, 0 excluded, 0 lost, population 2.",
            "Explore Test.Fees.Either claim at 6:5 assertion 2: proof control, 1 checked, 0 excluded, 0 lost, population 2.",
            "Exploration: 2/2 inputs, seed 42, engines evaluator, 0 failures."
        ], Compile(0, "--explore", "--explore-budget", "2"));
    }

    [Fact]
    public void WorkspaceSelectorAppliesOnlyToTheOwner()
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"projects":["a","b"],"docs":{"formats":["json"]}}""");
        foreach (var member in new[] { "a", "b" })
        {
            var directory = Directory.CreateDirectory(Path.Combine(_root, member)).FullName;
            File.WriteAllText(Path.Combine(directory, "trulic.json"), "{}");
            File.WriteAllText(Path.Combine(directory, "Rule.trulic"),
                Either.Replace("Test.Fees", member == "a" ? "Test.First" : "Test.Second", StringComparison.Ordinal) + "\n");
        }
        Assert.Equal([
            "Explore Test.Second.Either: Exhausted, 4 checked, 0 excluded, 0 lost, population 4.",
            "Exploration: 4/1000 inputs, seed 42, engines evaluator, 0 failures."
        ], Compile(0, "--explore", "--explore-rule", "Test.Second.Either"));
        var root = JsonSerializer.Deserialize<JsonElement>(Artifact("docs.json"));
        Assert.Equal(1, root.GetProperty("work").GetProperty("modules").GetInt32());
        Assert.Equal(["Test.Second"], root.GetProperty("modules").EnumerateArray()
            .Where(m => m.TryGetProperty("work", out _)).Select(m => m.GetProperty("name").GetString()));
        Assert.Equal(["Exploration failed: no workspace member declares the selected module."],
            Compile(1, "--explore-rule", "Test.Unknown.Either"));
    }

    [Fact]
    public void AReplayCannotPublishTheSharedSeedOfAProtectedSearch()
    {
        Write("""
            module Test.Fees
            tag Secret redacts
            @Secret
            pure Double(n: Integer): Integer {
              return n * 2
              verify "low" { (2) == 4 }
            }
            pure Public(n: Integer): Integer {
              return n * 2
              verify "low" { (2) == 4 }
            }
            """);
        var lines = Compile(1, "--explore-budget", "20", "--explore-seed", "9901");
        Assert.Equal("Exploration: 20/20 inputs, seed withheld, engines evaluator, 2 failures.", lines.Last());
        var file = Assert.Single(Directory.GetFiles(Path.Combine(_root, ".trulic", "replays"), "*.json"));
        using var saved = JsonDocument.Parse(File.ReadAllText(file));
        Assert.Equal("Test.Fees.Public", saved.RootElement.GetProperty("target").GetString());
        Assert.Equal(JsonValueKind.Null, saved.RootElement.GetProperty("seed").ValueKind);
    }

    [Fact]
    public void ProtectedCasesDoNotExposeASeedOrPosition()
    {
        Write("""
            module Test.Fees

            tag Secret redacts
            @Secret
            pure Double(n: Integer): Integer {
                return n * 2

                verify "low" { (2) == 4 }
            }
            """, Guide);
        Assert.Equal([
            "Explore Test.Fees.Double: Budget, 10 checked, 0 excluded, 0 lost, Defect, evidence withheld.",
            "Exploration: 10/10 inputs, seed withheld, engines evaluator, 1 failures."
        ], Compile(1, "--explore", "--explore-budget", "10", "--explore-seed", "9901"));
        Assert.False(Directory.Exists(Path.Combine(_root, ".trulic", "replays")));
        Assert.Equal(["Build exploration · protected check · **Defect** · evidence withheld"], EditorLines(5));
        var work = Work();
        Assert.Empty(work.GetProperty("searches").EnumerateArray());
        Assert.Equal(1, work.GetProperty("hiddenFailures").GetInt32());
        Assert.Equal(1, work.GetProperty("totals").GetProperty("failures").GetInt32());
        foreach (var file in new[] { "index.html", "Test.Fees.md", "docs.json" })
            Assert.DoesNotContain("seed 9901", Artifact(file));
    }

    [Fact]
    public void RepeatedDrawsDoNotCountAsCompleteEnumeration()
    {
        Write("""
            module Test.Rate

            pure Rate(n: List<Boolean>): Integer {
                return n.Length

                verify "one" { ([true]) == 1 }
            }
            """, Guide);
        Assert.Equal([
            "Explore Test.Rate.Rate: Incomplete, 15 checked, 0 excluded, 0 lost, draw limit reached.",
            "Exploration: 15/100 inputs, seed 42, engines evaluator, 0 failures. 1 gap(s)."
        ], Compile(0, "--explore", "--explore-budget", "100", "--explore-engines", "evaluator"));
        var search = Work().GetProperty("searches")[0];
        Assert.Equal("Incomplete", search.GetProperty("stop").GetString());
        Assert.Equal("draw limit reached", search.GetProperty("reason").GetString());
        Assert.Equal([15, 0, 0], new[] { "evaluations", "emitted", "agreements" }.Select(k => search.GetProperty(k).GetInt32()));
    }

    [Fact]
    public void TheSelectedRuleUsesTheDerivedModuleName()
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"projects":["a"]}""");
        var folder = Directory.CreateDirectory(Path.Combine(_root, "a/domain/billing"));
        File.WriteAllText(Path.Combine(_root, "a/trulic.json"),
            """{"module_names":{"mode":"folders","root":"domain","prefix":"Acme"}}""");
        File.WriteAllText(Path.Combine(folder.FullName, "Orders.trulic"),
            Either.Replace("Test.Fees", "Orders", StringComparison.Ordinal) + "\n");
        Assert.Equal([
            "Explore Acme.billing.Orders.Either: Exhausted, 4 checked, 0 excluded, 0 lost, population 4.",
            "Exploration: 4/1000 inputs, seed 42, engines evaluator, 0 failures."
        ], Compile(0, "--explore", "--explore-rule", "Acme.billing.Orders.Either"));
    }

    [Fact]
    public void AnInheritedSelectorAppliesOnlyToTheMemberThatOwnsTheRule()
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"),
            """{"projects":["a","b"],"verify":{"explore":{"rule":"Test.First.Either"}}}""");
        foreach (var member in new[] { "a", "b" })
        {
            var directory = Directory.CreateDirectory(Path.Combine(_root, member)).FullName;
            File.WriteAllText(Path.Combine(directory, "trulic.json"), "{}");
            File.WriteAllText(Path.Combine(directory, "Rule.trulic"),
                Either.Replace("Test.Fees", member == "a" ? "Test.First" : "Test.Second", StringComparison.Ordinal) + "\n");
        }
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "b"), "compile");
        Assert.True(exit == 0, output);
        Assert.DoesNotContain("Explor", output);
        Assert.Equal([
            "Explore Test.First.Either: Exhausted, 4 checked, 0 excluded, 0 lost, population 4.",
            "Exploration: 4/1000 inputs, seed 42, engines evaluator, 0 failures."
        ], Compile(0, "--explore"));

        (exit, output) = CliCommandHarness.RunIn<CompileCommand>(Path.Combine(_root, "b"), "compile", "--explore-budget", "5");
        Assert.True(exit == 0, output);
        Assert.Equal(["Exploration skipped. The selected module belongs to another member."], ExplorationLines(output));

        File.WriteAllText(Path.Combine(_root, "a/trulic.json"), """{"verify":{"failOn":["failed"]}}""");
        Assert.Equal([
            "Exploration uses the member's verify settings. They replace the workspace rule selection.",
            "Exploration: 4/1000 inputs, seed 42, engines evaluator, 0 failures."
        ], Compile(0));
        Assert.Equal([
            "Explore Test.First.Either: Exhausted, 4 checked, 0 excluded, 0 lost, population 4.",
            "Exploration: 4/1000 inputs, seed 42, engines evaluator, 0 failures."
        ], Compile(0, "--explore", "--explore-rule", "Test.First.Either"));

        File.WriteAllText(Path.Combine(_root, "a/trulic.json"), "{}");
        File.WriteAllText(Path.Combine(_root, "b/trulic.json"), """{"verify":{"explore":{"rule":"Test.Second.Either","budget":2}}}""");
        Assert.Equal([
            "Explore Test.First.Either: Exhausted, 4 checked, 0 excluded, 0 lost, population 4.",
            "Exploration: 4/1000 inputs, seed 42, engines evaluator, 0 failures.",
            "Explore Test.Second.Either: Budget, 2 checked, 0 excluded, 0 lost, population 4.",
            "Exploration: 2/2 inputs, seed 42, engines evaluator, 0 failures."
        ], Compile(0, "--explore"));
    }

    [Fact]
    public void AnExhaustedBudgetDoesNotHideTheSeed()
    {
        Write(Either + "\n\n" + """
            pure Amount(n: Integer): Integer {
                return n

                verify "one" { (1) == 1 }
            }
            """);
        Assert.Equal([
            "Explore Test.Fees.Either: Budget, 1 checked, 0 excluded, 0 lost, population 4.",
            "Explore Test.Fees.Amount: Unavailable, 0 checked, 0 excluded, 0 lost, no budget.",
            "Exploration: 1/1 inputs, seed 42, engines evaluator, 0 failures. 1 gap(s)."
        ], Compile(0, "--explore", "--explore-budget", "1"));
    }

    [Theory]
    [InlineData("where n == 9223372036854775807 ", "== 0", "1 checked, 19 excluded, 0 lost, Defect, ArithmeticOverflow, case 4", 4)]
    [InlineData("where n == 9223372036854775807 && n * 2 > 0 ", "== 0", "0 checked, 19 excluded, 0 lost, no admitted assertion, Defect, filter ArithmeticOverflow, case 4", 4)]
    [InlineData("", "<= 100", "20 checked, 0 excluded, 0 lost, Violation, assertion failed, case 2", 7)]
    public void DistinguishAssertionViolationsAndDefectsInTheAssertionOrFilter(string filter, string expectation, string expected, int callCase)
    {
        Write($$"""
            module Test.Rate

            pure Double(n: Integer): Integer {
                return n * 2

                verify "one" { (1) == 2 }
                verify "edge" forall (n) {{filter}}{
                    (n) {{expectation}}
                }
            }
            """, """{"verify":{"failOn":[]}}""");
        Assert.Equal([
            $"Explore Test.Rate.Double: Budget, 20 checked, 0 excluded, 0 lost, Defect, ArithmeticOverflow, case {callCase}.",
            $"Explore Test.Rate.Double claim at 7:5 assertion 1: Budget, {expected}.",
            "Exploration: 40/40 inputs, seed 42, engines evaluator, 2 failures."
        ], Compile(1, "--explore", "--explore-budget", "40"));
    }

    [Fact]
    public void EmptyDomainLeavesTheMandatoryErrorInForce()
    {
        Write("""
            module Test.Rate

            pure Rate(n: Boolean): Boolean {
                return n

                verify "one" { (true) == true }
                verify "empty" forall (n) where n && !n {
                    (n) == n
                }
            }
            """, """{"verify":{"failOn":[]},"docs":{"formats":["json"]}}""");
        Assert.Equal([
            "Explore Test.Rate.Rate: Exhausted, 2 checked, 0 excluded, 0 lost, population 2.",
            "Explore Test.Rate.Rate claim at 7:5 assertion 1: Empty, 0 checked, 2 excluded, 0 lost, population 2, no admitted assertion.",
            "Exploration: 4/40 inputs, seed 42, engines evaluator, 0 failures. 1 gap(s)."
        ], Compile(1, "--explore", "--explore-budget", "40"));
        var work = Work();
        var search = work.GetProperty("searches")[1];
        Assert.Equal("Empty", search.GetProperty("stop").GetString());
        Assert.Equal([2, 0, 2, 0], new[] { "population", "checked", "excluded", "lost" }.Select(k => search.GetProperty(k).GetInt32()));
        Assert.Equal("EmptyDomain", work.GetProperty("claims")[0].GetProperty("independentCheck").GetString());
    }

    [Fact]
    public void AContradictedProofIsAToolchainErrorInBothReports()
    {
        var parsed = TrulicParser.Parse(Either.Replace("verify \"both\"", """
            verify "incorrect" forall (a, b) { (a: a, b: b) == false }
                verify "both"
            """, StringComparison.Ordinal));
        var file = Path.Combine(_root, "Rule.trulic");
        var target = "Test.Fees.Either";
        var proof = new VerificationResult("forall_Either_incorrect", file, 6, 5, VerificationState.Verified,
            TargetFunction: target, ClaimKind: Trulic.Runtime.Internal.Verification.ClaimKind.Forall);
        var run = new VerifyRun([], [proof])
        {
            Modules = [parsed], ModulePaths = [file],
            ModuleFiles = new Dictionary<string, string> { [parsed.Name] = file },
        };
        var settings = new Trulic.Compiler.Config.ExplorationConfig();
        var checks = ProjectExploration.Run(run, settings, default);
        Assert.True(checks.Last().Proved);
        Assert.True(ReportRequests.TryParse(["junit=x.xml", "trx=y.trx"], _root, out var output, out var error), error);
        Assert.Equal(1, ExplorationOutput.Report(run, settings, checks, output.Results));
        Assert.Equal(0, output.Results!.Write());
        var junit = XDocument.Load(Path.Combine(_root, "x.xml"));
        Assert.Equal("1", junit.Root!.Attribute("errors")!.Value);
        Assert.Equal("0", junit.Root.Attribute("failures")!.Value);
        Assert.Equal("Infrastructure", Assert.Single(junit.Descendants("error")).Attribute("type")!.Value);
        var trx = XDocument.Load(Path.Combine(_root, "y.trx"));
        var ns = trx.Root!.Name.Namespace;
        Assert.Equal("Error", Assert.Single(trx.Descendants(ns + "UnitTestResult")).Attribute("outcome")!.Value);
        var counters = trx.Descendants(ns + "Counters").Single();
        Assert.Equal(1, (int)counters.Attribute("error")!);
        Assert.Equal(0, (int)counters.Attribute("failed")!);
    }

    [Fact]
    public void ACompleteQuestionReleasesItsShareToAnEarlierRule()
    {
        Write(Either.Replace("pure Either", """
            pure Rate(n: Integer): Integer {
                return n

                verify "one" { (1) == 1 }
            }

            pure Either
            """, StringComparison.Ordinal));
        Assert.Equal([
            "Explore plan Test.Fees.Rate: Routine, 16 allocated, 1 independent.",
            "Explore Test.Fees.Rate: Budget, 16 checked, 0 excluded, 0 lost.",
            "Explore plan Test.Fees.Either: Routine, 4 allocated, 1 independent.",
            "Explore Test.Fees.Either: Exhausted, 4 checked, 0 excluded, 0 lost, population 4.",
            "Exploration: 20/20 inputs, seed 42, engines evaluator, 0 failures."
        ], Compile(0, "--explore-budget", "20", "-v"));
    }
}
