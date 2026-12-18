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
[Collection("CliConsole")]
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

    private static (string Markdown, JsonElement Module) Compile(string module, string moduleName)
    {
        var input = Path.Combine(Path.GetTempPath(), "trulic-coverage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(input);
        File.WriteAllText(Path.Combine(input, "trulic.json"), """{ "docs": { "formats": ["markdown", "json"] } }""");
        File.WriteAllText(Path.Combine(input, "Module.trulic"), module);
        var output = Path.Combine(input, "docs", "generated");

        var (exit, _) = CliCommandHarness.RunIn<CompileCommand>(input, "compile");
        Assert.Equal(0, exit);

        var md = File.ReadAllText(Path.Combine(output, moduleName + ".md"));
        var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "docs.json")));
        return (md, doc.RootElement.GetProperty("modules")[0].Clone());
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
        var (md, module) = Compile("""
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
        AssertEachLinkReachesOneAnchor(md, "Test.Docs.Decorated", links: 19);
        Assert.Equal("""- `+ -> -` (occurrence 1) caught by `Test.Docs.Decorated.Office` ["counts", row 1](Test.Docs.Decorated.md#/shapes/Office/verify/1/row/1)""",
            Assert.Single(md.Split('\n'), line => line.StartsWith("- `+ -> -`", StringComparison.Ordinal)));
        // Below the module summary, which links each declaration that holds examples.
        Assert.Equal(1, Regex.Count(md[md.IndexOf("\n## ", StringComparison.Ordinal)..], Regex.Escape("[Door](Test.Docs.Decorated.md#/declarations/union/446f6f72)")));
        Assert.True(CellOf(module.GetProperty("unions")[0], "Open", "Shut").GetProperty("uncertified").GetBoolean());
        Assert.True(CellOf(module.GetProperty("shapes")[0], "Open", "Shut").GetProperty("uncertified").GetBoolean());
    }

    /// <summary>
    /// Two transitions under one name file their chains' rows apart, by the
    /// overload's place in the block (#744, PR 2): a refused overload's chain
    /// still marks the cell both overloads share.
    /// </summary>
    [Fact]
    public void AnOverloadedTransitionsCell_OverARefusedChain_IsUncertified()
    {
        var (md, module) = Compile("""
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
        Assert.EndsWith("(uncertified) |", row);
        Assert.True(CellOf(module.GetProperty("unions")[0], "Off", "Go").GetProperty("uncertified").GetBoolean());
    }
}
