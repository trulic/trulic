using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

public sealed class ReachableStatesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-reach-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Every row passes and each change to the rule fails a row. With <paramref name="keep"/>, an approval keeps the
    /// other one.</summary>
    private static string Lock(bool keep) => $$"""
        module Site

        union DoorState {
            Locked
            Open
        }

        union Approval {
            First
            Second
        }

        error DoorError {
            NeedsBoth
        }

        shape Door {
            State: DoorState
            First: Boolean
            Second: Boolean

            transitions on State {
                init { State: Locked, First: false, Second: false }

                Approval {
                    First: _ => unchanged
                        with { First: true{{(keep ? "" : ", Second: false")}} }
                    Second: _ => unchanged
                        with { {{(keep ? "" : "First: false, ")}}Second: true }
                }

                Unlock: Locked => Open
                    check First && Second rejects DoorError.NeedsBoth

                verify "approvals" {
                    [] == Door.Shut
                    [Approval.First] == Door.FirstOnly
                    then Unlock() rejects DoorError.NeedsBoth
                    [Approval.Second] == Door.SecondOnly
                    then Unlock() rejects DoorError.NeedsBoth
                    [Approval.Second, Approval.First] == Door.{{(keep ? "Both" : "FirstOnly")}}
                    [Approval.First, Approval.Second] == Door.{{(keep ? "Both" : "SecondOnly")}}
                    Unlock(Door.Both) is { State: DoorState.Open }
                }
            }

            example Shut { State: DoorState.Locked, First: false, Second: false }
            example FirstOnly { State: DoorState.Locked, First: true, Second: false }
            example SecondOnly { State: DoorState.Locked, First: false, Second: true }
            example Both { State: DoorState.Locked, First: true, Second: true }
        }

        """;

    private string Compile(int expected, bool keep, string diagnostics = "{}", params string[] args) =>
        Compile(expected, Lock(keep), diagnostics, args);

    private string Compile(int expected, string source, string diagnostics, params string[] args)
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"),
            $$$"""{"docs":{"formats":["markdown","json","html"]},"diagnostics":{{{diagnostics}}}}""");
        File.WriteAllText(Path.Combine(_root, "Site.trulic"), source);
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", args);
        Assert.True(exit == expected, output);
        return output.ReplaceLineEndings("\n");
    }

    private string Guide(string file) => File.ReadAllText(Path.Combine(_root, "docs", "generated", file));

    private static string Section(string text, string from, string to)
    {
        var start = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, text);
        return text[start..text.IndexOf(to, start, StringComparison.Ordinal)];
    }

    [Fact]
    public void AGreenBuildStillSaysThatTheDoorNeverOpens()
    {
        var output = Compile(0, keep: false, args: "--explore");

        Assert.Contains("""
              WRN TRULIC3028 Site.trulic(32,17): State 'Open' in shape 'Door' cannot occur: no history from `init` enters it through 'Unlock'
                   correct the guards, checks or updates that keep it out, or remove 'Open'

            """.ReplaceLineEndings("\n"), output, StringComparison.Ordinal);
        Assert.Contains("""
            States Site.Door: Trulic took every command and fact from every start until no new state appeared. It visited 3 distinct states in 9 steps.
              Locked: At the start
              Open: Cannot occur

            """.ReplaceLineEndings("\n"), output, StringComparison.Ordinal);

        var page = Guide("Site.md");
        Assert.Equal("""
            **States that can occur:**

            Trulic took every command and fact from every start until no new state appeared. It visited 3 distinct states in 9 steps.

            | State | Shortest history |
            | --- | --- |
            | <a id="/shapes/Door/state/Locked"></a>`Locked` | At the start |
            | <a id="/shapes/Door/state/Open"></a>`Open` | Cannot occur |


            """.ReplaceLineEndings("\n"), Section(page, "**States that can occur:**", "**Starts as:**"));
        Assert.Contains("    Open[\"Open · cannot occur\"]\n    style Open stroke-dasharray:5 5\n", page, StringComparison.Ordinal);
        Assert.Contains("- **Reachable from creation:** `Locked`\n- **Restorable only (not reachable from creation):** `Open`\n", page, StringComparison.Ordinal);

        var (exit, show) = CliCommandHarness.RunIn<ShowCommand>(_root, "show", "Site.Door", "--review");
        Assert.Equal(0, exit);
        Assert.Contains("  Locked — At the start\n  Open — Cannot occur\n", show.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void TheGuideShowsTheShortestHistoryThatOpensTheDoor()
    {
        var output = Compile(0, keep: true);
        Assert.DoesNotContain("TRULIC3028", output, StringComparison.Ordinal);
        Assert.DoesNotContain("States Site.Door", output, StringComparison.Ordinal);

        Assert.Contains("`Open` | After 3 steps: `Approval.First` → `Approval.Second` → `Unlock` |\n", Guide("Site.md"), StringComparison.Ordinal);
        var graph = JsonNode.Parse(Guide("docs.json"))!["modules"]![0]!["shapes"]![0]!["transitionGraph"]!;
        var reach = graph["reach"]!;
        Assert.Equal(("complete", 5, 15), ((string?)reach["search"], (int)reach["visited"]!, (int)reach["steps"]!));
        var open = reach["states"]![1]!;
        Assert.Equal(("Open", "occurs", 3), ((string?)open["state"], (string?)open["answer"], (int)open["steps"]!));
        Assert.Equal(["Approval.First: Locked → Locked", "Approval.Second: Locked → Locked", "Unlock: Locked → Open"],
            open["route"]!.AsArray().Select(step => $"{step!["input"]}: {step["observation"]!["before"]} → {step["observation"]!["after"]}"));

        // The page opens the history from the state, and each step marks the arrow that it took.
        var page = Guide("index.html");
        Assert.Contains("data-reached=\"Open\">Open</button></td><td>After 3 steps: <code>Approval.First</code>", page, StringComparison.Ordinal);
        Assert.Contains("How Open occurs", page, StringComparison.Ordinal);
        Assert.Equal(2, page.Split("States that can occur").Length);
    }

    [Theory]
    [InlineData("""{"TRULIC3028":"error"}""", 1, "ERR TRULIC3028")]
    [InlineData("""{"TRULIC3028":"none"}""", 0, null)]
    public void TheProjectChoosesTheSeverity(string diagnostics, int exit, string? line)
    {
        var output = Compile(exit, keep: false, diagnostics, "--report", "diagnostics=result.json");
        if (line is null) Assert.DoesNotContain("TRULIC3028", output, StringComparison.Ordinal);
        else Assert.Contains(line, output, StringComparison.Ordinal);
        Assert.Equal(line is not null, File.ReadAllText(Path.Combine(_root, "result.json")).Contains("TRULIC3028", StringComparison.Ordinal));
        Assert.Contains("`Open` | Cannot occur |", Guide("Site.md"), StringComparison.Ordinal);
    }

    [Fact]
    public void ABuildWithoutExplorationMakesNoStatementAboutStates()
    {
        Assert.DoesNotContain("TRULIC3028", Compile(0, keep: false, args: "--no-explore"), StringComparison.Ordinal);
        Assert.DoesNotContain("States that can occur", Guide("Site.md"), StringComparison.Ordinal);
        Assert.Contains("- **Reachable from creation:** `Locked`, `Open`\n", Guide("Site.md"), StringComparison.Ordinal);
    }

    [Fact]
    public void AProtectedMachineShowsTheSameForEachLimit()
    {
        string[] Shown(int limit)
        {
            var output = Compile(0, $$"""
                module Site

                tag Secret redacts

                union DoorState {
                    Locked
                    Open
                }

                error DoorError {
                    Refused
                }

                union Notice {
                    Seen
                }

                shape Door {
                    State: DoorState
                    @Secret
                    Limit: Integer
                    @Secret
                    Count: Integer

                    transitions on State {
                        init { State: Locked, Limit: {{limit}}, Count: 0 }

                        Notice {
                            Seen: _ => unchanged
                        }

                        Try: Locked => unchanged
                            check Count < Limit rejects DoorError.Refused
                            with { Count: Count + 1 }

                        Reset: Locked => unchanged
                            check Count > 8 rejects DoorError.Refused
                            with { Count: 0 }

                        Unlock: Locked => Open
                            check Count == Limit rejects DoorError.Refused

                        verify "limits" {
                            [] is { State: DoorState.Locked, Count: 0 }
                            [Notice.Seen] is { Count: 0 }
                            Try(Door.Low) is { Count: 9 }
                            Try(Door.Full) rejects DoorError.Refused
                            Reset(Door.Low) rejects DoorError.Refused
                            Reset(Door.High) is { Count: 0 }
                            Unlock(Door.Full) is { State: DoorState.Open }
                            Unlock(Door.Low) rejects DoorError.Refused
                            Unlock(Door.Over) rejects DoorError.Refused
                        }
                    }

                    example Low { State: DoorState.Locked, Limit: 20, Count: 8 }
                    example High { State: DoorState.Locked, Limit: 20, Count: 9 }
                    example Full { State: DoorState.Locked, Limit: 20, Count: 20 }
                    example Over { State: DoorState.Locked, Limit: 20, Count: 21 }
                }

                """, "{}", "--explore");
            var module = JsonNode.Parse(Guide("docs.json"))!["modules"]![0]!;
            return [.. output.Split('\n').Where(line => line.StartsWith("Expl", StringComparison.Ordinal) || line.StartsWith("States", StringComparison.Ordinal)),
                module["work"]!.ToJsonString(), module["shapes"]!.ToJsonString(), Section(Guide("README.md"), "## Verification", "\n## ")];
        }

        var shown = Shown(7);
        Assert.Equal(shown, Shown(11));
        Assert.Equal(["Explore Site.Door: Exhausted, counts withheld, reason withheld.",
            "States Site.Door: Trulic took every command and fact from every start until no new state appeared.",
            "Exploration: 128/1000 inputs, seed withheld, engines evaluator, 0 failures."], shown[..3]);
        Assert.Contains("Protected questions 1.", Guide("Site.md"), StringComparison.Ordinal);
    }
}
