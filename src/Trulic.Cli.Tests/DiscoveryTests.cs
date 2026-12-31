using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Cli.Build;
using Trulic.Verification.Discovery;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class DiscoveryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-discovery-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private const string Fees = """
        module Fees

        const MaxFee: Integer = 14

        pure Shipping(total: Integer): Integer {
          return total >= 5000 ? 0 : MaxFee

          verify "free from 5000" {
            (4999) == 14
            (5000) == 0
          }
        }

        """;

    private const string Hidden = """
        module Fees

        tag Secret redacts

        @Secret
        pure Shipping(total: Integer): Integer {
          return total >= 5000 ? 0 : 1449

          verify "free from 5000" {
            (4999) == 1449
            (5000) == 0
          }
        }

        """;

    private void Write(string source, string config = """{ "docs": { "formats": ["markdown", "html", "json"] } }""", string file = "Fees.trulic")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_root, file))!);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), config);
        File.WriteAllText(Path.Combine(_root, file), source);
    }

    private string[] Run(int expected, params string[] arguments)
    {
        var (exit, output) = CheckCommandTests.RunIn(_root, arguments);
        Assert.True(exit == expected, output);
        return output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
    }

    private string[] Compile(params string[] arguments) =>
        [.. Run(0, ["compile", .. arguments]).Where(line => line.StartsWith("Discover", StringComparison.Ordinal))];

    private string Generated(string file) => File.ReadAllText(Path.Combine(_root, "docs", "generated", file)).ReplaceLineEndings("\n");

    private JsonElement Rule()
    {
        using var docs = JsonDocument.Parse(Generated("docs.json"));
        return docs.RootElement.GetProperty("modules")[0].GetProperty("functions")[0].Clone();
    }

    [Fact]
    public void ABuildCountsTheLimitsAndTheGuideShowsThemApartFromTheClaims()
    {
        Write(Fees);
        Assert.Equal(["Discovery: 2 limits on 1 rule. Use -v to list them."], Compile());
        Assert.Equal([
            "Discovered Fees.Shipping: every result is at most MaxFee (14), proven and checked on 200 inputs.",
            "Discovered Fees.Shipping: every result is at least 0, proven and checked on 200 inputs.",
            "Discovery: 2 limits on 1 rule. These describe the current code. They are not requirements.",
        ], Compile("-v"));

        Assert.Contains("""

            **Discovered limits**

            Trulic found these limits in the current code. The author does not require them.

            - Every result is at most MaxFee (14).
            - Every result is at least 0.

            _Proven for every input that the rule accepts, and checked by running 200 inputs. This does not show that any input reaches MaxFee (14) or 0._

            **Evidence:** 2 outcomes · 2 by rows · CC 2

            """.ReplaceLineEndings("\n"), Generated("Fees.md"), StringComparison.Ordinal);
        Assert.Contains("<details class=\"fold discovered\"><summary>Discovered limits</summary>", Generated("index.html"), StringComparison.Ordinal);
        Assert.Equal("""[{"side":"atMost","value":"14","constant":"MaxFee","bindings":[{"name":"total","type":"Integer"}],"result":{"kind":"proven"},"checkedInputs":200},"""
            + """{"side":"atLeast","value":"0","bindings":[{"name":"total","type":"Integer"}],"result":{"kind":"proven"},"checkedInputs":200}]""",
            JsonSerializer.Serialize(Rule().GetProperty("discoveredLimits")));
    }

    [Theory]
    [InlineData("true", new[] { "--no-discover" })]
    [InlineData("false", new string[0])]
    public void TheSearchChangesNothingButItsOwnBlock(string discover, string[] arguments)
    {
        // The module leaves outcomes and mutations open to a found limit that would wrongly count as evidence.
        Write(Fees);
        Compile("--update-baseline");
        var (withLimits, baseline) = (Rule(), File.ReadAllText(Path.Combine(_root, "mutation-baseline.json")));

        Write(Fees, $$"""{ "docs": { "formats": ["markdown", "html", "json"] }, "verify": { "discover": {{discover}} } }""");
        Assert.Empty(Compile(["--update-baseline", .. arguments]));
        Assert.DoesNotContain("Discovered limits", Generated("Fees.md"), StringComparison.Ordinal);
        Assert.DoesNotContain("Discovered limits", Generated("index.html"), StringComparison.Ordinal);
        Assert.Equal(withLimits.EnumerateObject().Where(p => p.Name != "discoveredLimits").Select(p => (p.Name, p.Value.GetRawText())),
            Rule().EnumerateObject().Select(p => (p.Name, p.Value.GetRawText())));
        Assert.Equal(baseline, File.ReadAllText(Path.Combine(_root, "mutation-baseline.json")));
    }

    [Fact]
    public void AProtectedLimitStaysOutOfEveryOutput()
    {
        Write(Hidden);
        Assert.Empty(Compile("-v"));
        foreach (var page in new[] { "Fees.md", "index.html", "docs.json" })
        {
            Assert.DoesNotContain("1449", Generated(page), StringComparison.Ordinal);
            Assert.DoesNotContain("Discovered limits", Generated(page), StringComparison.Ordinal);
        }
        Assert.False(Rule().TryGetProperty("discoveredLimits", out _));

        Assert.Equal(["Not searched because a tag protects them: 1 rule.", "Confirmed 0, disproved 0, not decided 0."], Run(0, "discover"));
        Assert.Equal(["Discovery incomplete. Trulic cannot search Fees.Shipping: a tag protects its evidence."], Run(2, "discover", "Fees.Shipping"));
    }

    [Fact]
    public void TheWiderSearchHidesAProtectedField()
    {
        Write("""
            module Pay

            tag Secret redacts

            shape Card {
              @Secret
              Code: Integer
              Uses: Integer

              example Worn {
                Code: 4711
                Uses: 6
              }
              example Unused {
                Code: 4711
                Uses: 5
              }
            }

            pure Fee(card: Card): Integer {
              return card.Uses > 5 ? card.Uses : 1

              verify "fee" {
                (Card.Worn) == 6
                (Card.Unused) == 1
              }
            }

            """);
        Assert.Equal([
            "Pay.Fee",
            "  confirmed    at least 1, proven and checked on 200 inputs",
            "  disproved    at most 1, counter-example: [redacted]",
            "Confirmed 1, disproved 1, not decided 0.",
            "These describe the current code. They are not requirements.",
        ], Run(0, "discover"));
    }

    [Fact]
    public void ABuildSaysWhenItStopsAtTheProjectLimit()
    {
        Assert.Equal("", DiscoveryOutput.Stopped(new DiscoveryRun([], 1000, 0, 0)));
        Assert.Equal(" The search stopped at the project limit of 1000 candidates and left 4.", DiscoveryOutput.Stopped(new DiscoveryRun([], 1000, 4, 0)));
    }

    [Fact]
    public void TheWiderSearchListsEveryAnswerAndWritesNothing()
    {
        Write(Fees);
        string[] Files() => [.. Directory.EnumerateFileSystemEntries(_root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];
        var before = Files();

        string[] expected = [
            "Fees.Shipping",
            "  confirmed    at most MaxFee (14), proven and checked on 200 inputs",
            "  confirmed    at least 0, proven and checked on 200 inputs",
            "  disproved    at most total, counter-example: total = 13",
            "  disproved    at least total, counter-example: total = 15",
            "Confirmed 2, disproved 2, not decided 0.",
            "These describe the current code. They are not requirements.",
        ];
        Assert.Equal(expected, Run(0, "discover"));
        Assert.Equal(expected, Run(0, "discover", "Fees.Shipping"));
        Assert.Equal(before, Files());
    }

    [Fact]
    public void AWorkspaceSearchesEachMember()
    {
        Write(Fees, "{}", "a/Fees.trulic");
        Write(Fees.Replace("module Fees", "module Costs", StringComparison.Ordinal), "{}", "b/Costs.trulic");
        foreach (var member in new[] { "a", "b" }) File.WriteAllText(Path.Combine(_root, member, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{ "projects": ["a", "b"] }""");

        var all = Run(0, "discover");
        Assert.Equal(["Fees.Shipping", "Costs.Shipping", "Confirmed 4, disproved 4, not decided 0."],
            all.Where(line => line.EndsWith(".Shipping", StringComparison.Ordinal) || line.StartsWith("Confirmed", StringComparison.Ordinal)));
        Assert.Equal(["Costs.Shipping"], Run(0, "discover", "Costs.Shipping").Where(line => line.EndsWith(".Shipping", StringComparison.Ordinal)));
        Assert.Equal(["Discovery: 2 limits on 1 rule. Use -v to list them.", "Discovery: 2 limits on 1 rule. Use -v to list them."], Compile());
    }

    [Theory]
    [InlineData(Fees, new[] { "Fees.Missing" }, "Choose one rule named Fees.Missing. Run 'trulic map' to list the rules.")]
    [InlineData(Fees, new[] { "Fees.Shipping", "--wide" }, "Invalid arguments. See trulic discover --help.")]
    [InlineData("module Fees\npure Free(total: Integer): Boolean {\n  return total > 5\n  verify \"five\" { (5) == false }\n}\n", new[] { "Fees.Free" }, "Trulic cannot search Fees.Free: its result is not a number.")]
    [InlineData("module Fees\npure Free(total: Integer): Integer { return missing }\n", new string[0], null)]
    public void ASearchThatCannotStartExitsWithTwo(string source, string[] arguments, string? reason)
    {
        Write(source);
        var output = Run(2, ["discover", .. arguments]);
        if (reason is null) Assert.StartsWith("Discovery incomplete. ", output[^1], StringComparison.Ordinal);
        else Assert.Equal(["Discovery incomplete. " + reason], output);
    }
}
