using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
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
        return output.ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith("Explor", StringComparison.Ordinal)).ToArray();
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

    [Fact]
    public void ACompleteComparisonNeedsAllFourInputs()
    {
        Write(Either);
        Assert.Empty(Compile(0));
        Assert.Equal([
            "Explore Test.Fees.Either: Budget, 3 checked, 0 excluded, 0 incomplete, population 4.",
            "Exploration: 3/3 inputs, seed 42, engines both, 0 failures."
        ], Compile(0, "--explore-budget", "3"));
        Write(Either, """{"verify":{"explore":{"rule":"Test.Fees.Either","budget":4,"seed":9,"engines":"evaluator"}}}""");
        Assert.Equal([
            "Explore Test.Fees.Either: Exhausted, 4 checked, 0 excluded, 0 incomplete, population 4.",
            "Exploration: 4/4 inputs, seed 9, engines evaluator, 0 failures."
        ], Compile(0));
        Assert.Equal([
            "Explore Test.Fees.Either: Exhausted, 4 checked, 0 excluded, 0 incomplete, population 4.",
            "Exploration: 4/6 inputs, seed 1, engines both, 0 failures."
        ], Compile(0, "--explore-budget", "6", "--explore-seed", "1", "--explore-engines", "both"));
        Assert.Equal(["Exploration failed: no pure rule matches the selected name in this project."],
            Compile(1, "--explore-rule", "Test.Fees.Unknown"));
    }

    [Theory]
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
        Assert.Empty(Compile(0));
        var lines = Compile(1, "--explore", "--explore-budget", "25", "--update-baseline",
            "--report", "junit=x.xml", "--report", "trx=y.trx");
        Assert.Equal([
            "Explore Test.Fees.Double: Budget, 25 checked, 0 excluded, 0 incomplete, Defect, ArithmeticOverflow, case 5.",
            "Explore Test.Fees.Double claim at 7:5 assertion 1: proof control, 7 checked, 18 excluded, 0 incomplete.",
            "Exploration: 25/25 inputs, seed 42, engines both, 1 failures.",
            "Exploration failed. The mutation baseline stays unchanged."
        ], lines);
        Assert.False(File.Exists(Path.Combine(_root, "mutation-baseline.json")));
        using var docs = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "docs/generated/docs.json")));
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
        var calls = Compile(0, "--explore-budget", "40");
        Assert.Equal([
            "Explore Test.Discount.Due: Budget, 40 checked, 0 excluded, 0 incomplete.",
            "Exploration: 40/40 inputs, seed 42, engines both, 0 failures."
        ], calls);
        Write(rule + "\n" + """
                verify "never more" forall (amount: Integer, discounted) where amount == 10 {
                    (total: amount, discounted: discounted) <= amount
                }
            }
            """, """{"verify":{"failOn":[],"explore":{"budget":40}}}""");
        Assert.Equal(calls, Compile(0, "--explore-claims", "off"));
        Assert.Equal([
            "Explore Test.Discount.Due: Budget, 20 checked, 0 excluded, 0 incomplete.",
            "Explore Test.Discount.Due claim at 11:5 assertion 1: Budget, 2 checked, 18 excluded, 0 incomplete, Violation, assertion failed, case 1.",
            "Exploration: 40/40 inputs, seed 42, engines both, 1 failures."
        ], Compile(1));
    }

    [Fact]
    public void AnUnavailableRuleDoesNotSpendTheNextRulesBudget()
    {
        Write(Either + "\n\n" + """
            pure Count(name: String): Integer {
                return name.Length

                verify "two" { ("ab") == 2 }
            }
            """);
        Assert.Equal([
            "Explore Test.Fees.Either: Exhausted, 4 checked, 0 excluded, 0 incomplete, population 4.",
            "Explore Test.Fees.Count: Unavailable, 0 checked, 0 excluded, 0 incomplete, no generator for String.",
            "Exploration: 4/8 inputs, seed 42, engines both, 0 failures."
        ], Compile(0, "--explore-budget", "8"));
    }

    [Fact]
    public void WorkspaceSelectorAppliesOnlyToTheOwner()
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"projects":["a","b"]}""");
        foreach (var member in new[] { "a", "b" })
        {
            var directory = Directory.CreateDirectory(Path.Combine(_root, member)).FullName;
            File.WriteAllText(Path.Combine(directory, "trulic.json"), "{}");
            File.WriteAllText(Path.Combine(directory, "Rule.trulic"),
                Either.Replace("Test.Fees", member == "a" ? "Test.First" : "Test.Second", StringComparison.Ordinal) + "\n");
        }
        Assert.Equal([
            "Explore Test.Second.Either: Exhausted, 4 checked, 0 excluded, 0 incomplete, population 4.",
            "Exploration: 4/1000 inputs, seed 42, engines both, 0 failures."
        ], Compile(0, "--explore-rule", "Test.Second.Either"));
        Assert.Equal(["Exploration failed: no workspace member declares the selected module."],
            Compile(1, "--explore-rule", "Test.Unknown.Either"));
    }

    [Fact]
    public void ProtectedCasesDoNotExposeASeedOrPosition()
    {
        Write("""
            module Test.Fees

            @Secret
            pure Double(n: Integer): Integer {
                return n * 2

                verify "low" { (2) == 4 }
            }
            """);
        Assert.Equal([
            "Explore Test.Fees.Double: Budget, 10 checked, 0 excluded, 0 incomplete, Defect, evidence withheld.",
            "Exploration: 10/10 inputs, seed withheld, engines both, 1 failures."
        ], Compile(1, "--explore-budget", "10", "--explore-seed", "9901"));
    }
}
