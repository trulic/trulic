using System;
using System.IO;
using System.Linq;
using System.Text.Json;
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
    private const string Module = """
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
              Shut(Open, "z") == Door.Open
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
        Assert.Contains("| `Open` | → `Closed` when `label < \"m\"`; keeps `Open` (uncertified) | not allowed |", md);
        Assert.Contains("| `Closed` | not allowed | → `Locked` when `turns > 1`; keeps `Closed` |", md);

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "docs.json")));
        var cells = doc.RootElement.GetProperty("modules")[0].GetProperty("unions")[0]
            .GetProperty("transitionCoverage").EnumerateArray().ToList();
        var shut = cells.Single(c => c.GetProperty("state").GetString() == "Open" && c.GetProperty("command").GetString() == "Shut");
        var lockCell = cells.Single(c => c.GetProperty("state").GetString() == "Closed" && c.GetProperty("command").GetString() == "Lock");
        Assert.True(shut.GetProperty("uncertified").GetBoolean());
        Assert.False(lockCell.TryGetProperty("uncertified", out _));
    }
}
