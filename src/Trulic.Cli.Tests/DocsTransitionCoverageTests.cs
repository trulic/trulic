using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// End to end, the coverage matrix <c>trulic compile</c> writes for a
/// <c>transitions</c> block (#744): the cells a guarded chain covers read
/// "uncertified" when the solver could not state its guards, in the Markdown
/// table and the JSON <c>transitionCoverage</c>; a chain it could state reads
/// without the mark.
/// </summary>
public sealed class DocsTransitionCoverageTests
{
    // `<` over String is outside the solver's fragment, so the chain's
    // reachability rows are refused (TRULIC3006). `>` over Integer is not.
    internal const string Module = """
        module Test.Docs.Coverage

        union Door {
          Open
          Closed
          Locked

          transitions {
            Shut(label: String) {
              Open => Closed when label < "m"
              Open => unchanged
            }
            Lock(turns: Integer) {
              Closed => Locked when turns > 1
              Closed => unchanged
            }

            verify "shutting" {
              Shut(Open, "a") == Door.Closed
              Shut(Open, "m") == Door.Open
              Lock(Closed, 2) == Door.Locked
              Lock(Closed, 1) == Door.Closed
            }
          }
        }
        """;

    [Fact]
    public void ARefusedChain_IsUncertified_InMarkdownAndJson_AndAnAnsweredOneIsNot()
    {
        var input = Path.Combine(Path.GetTempPath(), "trulic-coverage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(input);
        File.WriteAllText(Path.Combine(input, "trulic.json"), """{ "docs": { "formats": ["markdown", "json"] } }""");
        File.WriteAllText(Path.Combine(input, "Module.trulic"), Module);
        var output = Path.Combine(input, "docs", "generated");

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(input, "compile");
        Assert.Equal(0, exit);

        var md = File.ReadAllText(Path.Combine(output, "Test.Docs.Coverage.md"));
        Assert.Equal(new[]
        {
            "| `Open` | → `Closed` when `label < \"m\"` \\[[\"shutting\", row 1](Test.Docs.Coverage.md#/unions/Door/verify/1/row/1)\\]; keeps `Open` (plain arrow; no row owed) \\[[\"shutting\", row 2](Test.Docs.Coverage.md#/unions/Door/verify/1/row/2)\\] (uncertified) | not allowed |",
            "| `Closed` | not allowed | → `Locked` when `turns > 1` \\[[\"shutting\", row 3](Test.Docs.Coverage.md#/unions/Door/verify/1/row/3)\\]; keeps `Closed` (plain arrow; no row owed) \\[[\"shutting\", row 4](Test.Docs.Coverage.md#/unions/Door/verify/1/row/4)\\] |",
            "| `Locked` | not allowed | not allowed |",
        }, md.Split('\n').Where(line => line.StartsWith("| `", StringComparison.Ordinal)));
        AssertEachLinkReachesOneAnchor(md, "Test.Docs.Coverage", links: 19);

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "docs.json")));
        var cells = doc.RootElement.GetProperty("modules")[0].GetProperty("unions")[0]
            .GetProperty("transitionCoverage").GetProperty("cells").EnumerateArray().ToList();
        var shut = cells.Single(c => c.GetProperty("state").GetString() == "Open" && c.GetProperty("command").GetString() == "Shut");
        var lockCell = cells.Single(c => c.GetProperty("state").GetString() == "Closed" && c.GetProperty("command").GetString() == "Lock");
        Assert.True(shut.GetProperty("uncertified").GetBoolean());
        Assert.False(lockCell.TryGetProperty("uncertified", out _));
    }

    private static (string Markdown, JsonElement Module, string Html) Compile(string module, string moduleName)
    {
        var input = Path.Combine(Path.GetTempPath(), "trulic-coverage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(input);
        File.WriteAllText(Path.Combine(input, "trulic.json"), """{ "docs": { "formats": ["markdown", "json", "html"] } }""");
        File.WriteAllText(Path.Combine(input, "Module.trulic"), module);
        var output = Path.Combine(input, "docs", "generated");

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(input, "compile");
        Assert.Equal(0, exit);

        var md = File.ReadAllText(Path.Combine(output, moduleName + ".md"));
        var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "docs.json")));
        return (md, doc.RootElement.GetProperty("modules")[0].Clone(), File.ReadAllText(Path.Combine(output, "index.html")));
    }

    /// <summary>Each generated link of the page reaches one anchor on it (#1383).</summary>
    private static void AssertEachLinkReachesOneAnchor(string md, string moduleName, int links)
    {
        var fragments = Regex.Matches(md, Regex.Escape(moduleName + ".md#") + "([^)]+)\\)").Select(match => match.Groups[1].Value).ToList();
        Assert.Equal(links, fragments.Count);
        foreach (var fragment in fragments)
            Assert.Equal(1, Regex.Count(md, Regex.Escape($"<a id=\"{fragment}\"></a>")));
    }

    private static JsonElement CellOf(JsonElement declaration, string state, string command) =>
        declaration.GetProperty("transitionCoverage").GetProperty("cells").EnumerateArray()
            .Single(c => c.GetProperty("state").GetString() == state && c.GetProperty("command").GetString() == command);

    /// <summary>
    /// A decorating shape's matrix shows its union's chains, whose rows are
    /// filed under the union (#744, Q5): the shape's cell over a refused union
    /// chain is uncertified on the shape's page and in its JSON, as the
    /// union's own cell is.
    /// </summary>
    [Fact]
    public void ADecoratingShapesCell_OverARefusedUnionChain_IsUncertified()
    {
        var (md, module, _) = Compile("""
            module Test.Docs.Decorated

            union Door {
              Open
              Closed

              transitions {
                Shut(label: String) {
                  Open => Closed when label < "m"
                  Open => unchanged
                }

                verify "shutting" {
                  Shut(Open, "a") == Door.Closed
                  Shut(Open, "m") == Door.Open
                }
              }
            }

            shape Office {
              Door: Door
              Shuts: Integer

              transitions on Door {
                Shut
                  with { Shuts: Shuts + 1 }

                verify "counts" {
                  Shut(Office { Door: Door.Open, Shuts: 0 }, "a") is { Door: Door.Closed, Shuts: 1 }
                }
              }
            }
            """, "Test.Docs.Decorated");

        Assert.Equal(new[]
        {
            "| `Open` | → `Closed` when `label < \"m\"` \\[[\"shutting\", row 1](Test.Docs.Decorated.md#/unions/Door/verify/1/row/1), [\"counts\", row 1](Test.Docs.Decorated.md#/shapes/Office/verify/1/row/1)\\]; keeps `Open` (plain arrow; no row owed) \\[[\"shutting\", row 2](Test.Docs.Decorated.md#/unions/Door/verify/1/row/2)\\] (uncertified) |",
            "| `Closed` | not allowed |",
            "| `Open` | → `Closed` when `label < \"m\"` \\[[\"shutting\", row 1](Test.Docs.Decorated.md#/unions/Door/verify/1/row/1), [\"counts\", row 1](Test.Docs.Decorated.md#/shapes/Office/verify/1/row/1)\\]; keeps `Open` \\[[\"shutting\", row 2](Test.Docs.Decorated.md#/unions/Door/verify/1/row/2)\\] (uncertified) |",
            "| `Closed` | not allowed |",
        }, md.Split('\n').Where(line => line.StartsWith("| `Open` |", StringComparison.Ordinal)
            || line.StartsWith("| `Closed` |", StringComparison.Ordinal)));
        AssertEachLinkReachesOneAnchor(md, "Test.Docs.Decorated", links: 23);
        Assert.Equal("""- `Open => Closed when label < "m" -> Open => Open when label < "m"` (occurrence 1) caught by `Test.Docs.Decorated.Door` ["shutting", row 1](Test.Docs.Decorated.md#/unions/Door/verify/1/row/1), `Test.Docs.Decorated.Office` ["counts", row 1](Test.Docs.Decorated.md#/shapes/Office/verify/1/row/1)""",
            Assert.Single(md.Split('\n'), line => line.StartsWith("""- `Open => Closed when label < "m" -> Open => Open""", StringComparison.Ordinal)));
        Assert.Equal("""- `+ -> -` (occurrence 1) caught by `Test.Docs.Decorated.Office` ["counts", row 1](Test.Docs.Decorated.md#/shapes/Office/verify/1/row/1)""",
            Assert.Single(md.Split('\n'), line => line.StartsWith("- `+ -> -`", StringComparison.Ordinal)));
        // Below the module summary, which links each declaration that holds examples.
        Assert.Equal(1, Regex.Count(md[md.IndexOf("\n## Unions", StringComparison.Ordinal)..], Regex.Escape("[Door](Test.Docs.Decorated.md#/declarations/union/446f6f72)")));
        Assert.True(CellOf(module.GetProperty("unions")[0], "Open", "Shut").GetProperty("uncertified").GetBoolean());
        Assert.True(CellOf(module.GetProperty("shapes")[0], "Open", "Shut").GetProperty("uncertified").GetBoolean());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedGraphCitesTheUnionAndTheRecordWhoseCommandRan(bool protectedName)
    {
        var source = Assert.Single(GuideCommandTests.Blocks(GuideCommandTests.Guide("machines").Output),
            block => block.StartsWith("module Shop.Returns\n", StringComparison.Ordinal));
        if (protectedName)
            source += """

                tag Restricted redacts

                @Restricted
                pure ReturnedItem(n: Integer): Integer {
                    return n
                    verify "identity" { (1) == 1 }
                }
                """;
        var (_, module, _) = Compile(source, "Shop.Returns");
        var shapes = module.GetProperty("shapes").EnumerateArray().ToDictionary(s => s.GetProperty("name").GetString()!);

        static void AssertRows(JsonElement shape, params (string Target, string Verdict)[] expected)
        {
            var edge = Assert.Single(shape.GetProperty("transitionGraph").GetProperty("transitions").EnumerateArray(),
                edge => edge.GetProperty("name").GetString() == "Refund");
            var examples = edge.GetProperty("examples").EnumerateArray().ToList();
            Assert.Equal(expected, examples.Select(e => (
                e.GetProperty("reference").GetProperty("target").GetString()!, e.GetProperty("kind").GetString()!)));
            var arrow = Assert.Single(CellOf(shape, "Approved", "Refund").GetProperty("arrows").EnumerateArray());
            Assert.Equal(examples.Select(e => JsonSerializer.Serialize(e.GetProperty("reference"))),
                arrow.GetProperty("references").EnumerateArray().Select(r => JsonSerializer.Serialize(r)));
        }

        var unionRow = ("Shop.Returns.ReturnStatus", "verified");
        AssertRows(shapes["ReturnSlip"], unionRow);
        AssertRows(shapes["ReturnedItem"], protectedName ? [unionRow] :
            [unionRow, ("Shop.Returns.ReturnedItem", "verified"), ("Shop.Returns.ReturnedItem", "verifiedRejection")]);
    }

    [Fact]
    public void AnExplicitCommandNameCannotTakeAnOverloadsEvidence()
    {
        var (_, module, _) = Compile("""
            module Shop.Reserve
            union State {
              Open
              Shut
              transitions {
                Take(n: Integer): Open => Shut
                Take(n: Integer, m: Integer): Open => Shut
                Take_0: Open => Shut
                verify "stock" {
                  Take(Open, 1) == Shut
                  Take_0(Open) == Shut
                }
              }
            }
            """, "Shop.Reserve");
        var cells = module.GetProperty("unions")[0].GetProperty("transitionCoverage").GetProperty("cells").EnumerateArray();
        Assert.Equal(new[] { ("Take(Integer)", "State_stock_Case1"), ("Take(Integer, Integer)", ""), ("Take_0", "State_stock_Case2") },
            cells.Where(c => c.GetProperty("allowed").GetBoolean()).Select(c =>
                (c.GetProperty("command").GetString()!, string.Join(",", c.GetProperty("arrows")[0].GetProperty("references").EnumerateArray()
                    .Select(r => r.GetProperty("entry").GetString())))));
    }

    [Fact]
    public void ACreationOverloadCitesItsOwnRowFromInit()
    {
        var (md, module, html) = Compile("""
            module Shop.Move
            union State {
              Open
              Shut
              transitions {
                Move(n: Integer): init => Open
                Move(n: Integer): Open => Shut
                verify "moves" {
                  Move(1) == Open
                  Move(Open, 1) == Shut
                }
              }
            }
            """, "Shop.Move");
        Assert.Equal("""
            - <a id="/unions/State/command/init-Move(Integer)"></a>`init Move(n: Integer)`
            - <a id="/unions/State/command/Move(Integer)"></a>`Move(n: Integer)`
            """, md.Split("**State commands:**\n\n")[1].Split("\n\n")[0]);
        Assert.Equal(["init Move(n: Integer)", "Move(n: Integer)"],
            Regex.Matches(html, "<pre class=\"contract\">([^<]+)</pre>").Select(m => m.Groups[1].Value));
        var cells = module.GetProperty("unions")[0].GetProperty("transitionCoverage").GetProperty("cells").EnumerateArray();
        Assert.Equal(new[] { ("init", "State_moves_Case1"), ("Open", "State_moves_Case2") },
            cells.Where(c => c.GetProperty("allowed").GetBoolean()).Select(c =>
                (c.GetProperty("state").GetString()!, Assert.Single(c.GetProperty("arrows")[0].GetProperty("references").EnumerateArray())
                    .GetProperty("entry").GetString()!)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyTheExercisedSignatureCitesTheExample(bool reverse)
    {
        const string one = "Take(n: Integer): Open => Shut";
        const string two = "Take(n: Integer, m: Integer): Open => Shut";
        var (md, module, html) = Compile($$"""
            module Shop.Stock
            union State {
              Open
              Shut
              transitions {
                {{(reverse ? two : one)}}
                {{(reverse ? one : two)}}
                verify "stock" {
                  Take(Open, 1) == Shut
                }
              }
            }
            """, "Shop.Stock");
        var state = module.GetProperty("unions")[0];
        var coverage = state.GetProperty("transitionCoverage");
        string[] columns = reverse ? ["Take(Integer, Integer)", "Take(Integer)"] : ["Take(Integer)", "Take(Integer, Integer)"];
        Assert.Equal(columns, coverage.GetProperty("commands").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(columns, state.GetProperty("transitionGraph").GetProperty("stateCommands").EnumerateArray().Select(c => c.GetProperty("key").GetString()));
        Assert.Equal(columns, state.GetProperty("transitionGraph").GetProperty("transitions").EnumerateArray().Select(c => c.GetProperty("name").GetString()));
        Assert.Equal(4, coverage.GetProperty("cells").GetArrayLength());
        foreach (var column in columns)
        {
            var arrow = Assert.Single(CellOf(state, "Open", column).GetProperty("arrows").EnumerateArray());
            Assert.Equal(column == "Take(Integer)" ? 1 : 0, arrow.GetProperty("references").GetArrayLength());
        }
        var routes = DocsReviewRegressionTests.CommandRoutes(html);
        Assert.Equal(columns, routes.Select(route => route.Element("h4")!.Value));
        Assert.Equal("Open → ShutTake(Open, 1) · verified", routes[reverse ? 1 : 0].Element("p")!.Value);
        Assert.Equal("Open → ShutAllowed by the rule · no verified example", routes[reverse ? 0 : 1].Element("p")!.Value);
        var table = md.Split("**Commands by state:**")[1].TrimStart().Split("\n\n")[0].Split('\n');
        Assert.Equal($"| State | `{columns[0]}` | `{columns[1]}` |", table[0]);
        const string bare = "→ `Shut` (plain arrow; no row owed)";
        const string cited = bare + " \\[[\"stock\", row 1](Shop.Stock.md#/unions/State/verify/1/row/1)\\]";
        Assert.Equal(reverse ? $"| `Open` | {bare} | {cited} |" : $"| `Open` | {cited} | {bare} |", table[2]);
    }

    [Fact]
    public void AnOverloadedTransitionsCell_OverARefusedChain_IsUncertified()
    {
        var (md, module, _) = Compile("""
            module Test.Docs.Overloaded

            union Lamp {
              Off
              On
              Dim

              transitions {
                Go(label: String) {
                  Off => On when label < "m"
                  Off => unchanged
                }
                Go(label: String, turns: Integer) {
                  Off => Dim when turns > 1
                  Off => unchanged
                }

                verify "going" {
                  Go(Off, "a") == Lamp.On
                  Go(Off, "m") == Lamp.Off
                  Go(Off, "a", 2) == Lamp.Dim
                  Go(Off, "a", 1) == Lamp.Off
                }
              }
            }
            """, "Test.Docs.Overloaded");

        var row = md.Split('\n').Single(line => line.StartsWith("| `Off` |", StringComparison.Ordinal));
        Assert.Equal(5, row.Split('|').Length);
        Assert.EndsWith("(uncertified) ", row.Split('|')[2]);
        Assert.DoesNotContain("uncertified", row.Split('|')[3]);
        Assert.False(CellOf(module.GetProperty("unions")[0], "Off", "Go(String, Integer)").TryGetProperty("uncertified", out _));
        Assert.True(CellOf(module.GetProperty("unions")[0], "Off", "Go(String)").GetProperty("uncertified").GetBoolean());
    }
}
