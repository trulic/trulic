using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class CommandEventTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("command-events-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private (int Exit, string Output) Compile(string source, params string[] args)
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["markdown","json","html"]}}""");
        File.WriteAllText(Path.Combine(_root, "Test.trulic"), source);
        return CliCommandHarness.RunIn<CompileCommand>(_root, "compile", args);
    }

    private string Page(string name) => File.ReadAllText(Path.Combine(_root, "docs", "generated", name));

    private const string Commands = """
        module Test
        union Notice { Added(N: Integer), Closed }
        union State {
          Open, Shut
          transitions {
            init Open
            Add(n: Integer): Open => Shut
              emits Notice.Added(n)
              emits Notice.Closed
            Reset: Shut => Open
            verify "add" {
              Add(Open, 2) == Shut emits [Notice.Added(2), Notice.Closed]
              then Reset == Open emits []
              then Add(3) == Shut
            }
            verify "all" forall (n) {
              Add(Open, n) == Shut emits [Notice.Added(n), Notice.Closed]
            }
          }
        }
        """;

    private const string Decorated = """
        module Test
        union Notice { First, Last(N: Integer) }
        union State {
          Open, Shut
          transitions {
            init Open
            Close(n: Integer): Open => Shut
              emits Notice.First
            Reset: Shut => Open
          }
        }
        shape Box {
          Status: State
          Count: Integer
          transitions on Status {
            init { Status: State.Open, Count: 1 }
            Close
              with { Count: Count + 1 }
              emits Notice.Last(Count)
            verify "close" {
              Close(Box { Status: State.Open, Count: 1 }, 3) is { Count: 2 } emits [Notice.First, Notice.Last(1)]
              then Reset is { Count: 2 }
            }
            verify "all" forall (n) {
              Close(Box { Status: State.Open, Count: 1 }, n) is { Count: 2 } emits [Notice.First, Notice.Last(1)]
            }
          }
        }
        """;

    private const string Function = """
        module Test
        union Notice { First, Last(N: Integer) }
        pure Add(n: Integer): Integer {
          emit Notice.First
          emit Notice.Last(n)
          return n
          verify "events" {
            (2) == 2 emits [Notice.First, Notice.Last(2)]
          }
        }
        """;

    private const string Record = """
        module Test
        union Notice { Added(N: Integer) }
        shape Account {
          Count: Integer
          transitions {
            init { Count: 0 }
            Add(n: Integer): _ => with { Count: Count + n }
              emits Notice.Added { N: Count }
            verify "one" {
              Add(Account { Count: 4 }, 2) is { Count: 6 } emits [Notice.Added { N: 4 }]
            }
            verify "all" forall (n) where n > 0 && n < 100 {
              Add(Account { Count: 4 }, n) is { Count: 4 + n } emits [Notice.Added { N: 4 }]
            }
          }
        }
        """;

    private const string Creation = """
        module Test
        union Notice { First, Last }
        union State {
          Open, Shut
          transitions {
            Create: init => Open emits Notice.First
            Close: Open => Shut
            verify "close" {
              Create() == Open emits [Notice.First]
              then Close == Shut emits []
            }
          }
        }
        """;

    [Theory]
    [InlineData(Commands, "unions", 1, "proven")]
    [InlineData(Decorated, "shapes", 0, "sampled")]
    [InlineData(Record, "shapes", 0, "proven")]
    public void AClaimChecksThePayload(string source, string section, int index, string tier)
    {
        var (exit, output) = Compile(source);
        Assert.True(exit == 0, output);
        using var docs = JsonDocument.Parse(Page("docs.json"));
        var graph = docs.RootElement.GetProperty("modules")[0].GetProperty(section)[index].GetProperty("transitionGraph");
        Assert.Equal(tier, graph.GetProperty("forallClaims")[0].GetProperty("result").GetProperty("kind").GetString());
        var claim = source.LastIndexOf("verify", StringComparison.Ordinal);
        var wrong = source[..claim] + source[claim..].Replace("Added(n), Notice", "Added(0), Notice", StringComparison.Ordinal)
            .Replace("N: 4 }]", "N: 5 }]", StringComparison.Ordinal)
            .Replace("Notice.Last(1)]", "Notice.Last(2)]", StringComparison.Ordinal);
        var (failed, diagnostic) = Compile(wrong);
        Assert.Equal(1, failed);
        Assert.Contains("FAIL ", diagnostic);
        Assert.Contains("forall_", diagnostic);
    }

    [Theory]
    [InlineData("n", "TRULIC2189")]
    [InlineData("Notice.Added(Forward(n))", "TRULIC2141")]
    public void EachClauseTakesOneUnionValueWithoutEffects(string value, string code)
    {
        var (exit, output) = Compile(Commands.Replace("emits Notice.Added(n)", $"emits {value}", StringComparison.Ordinal) + "\n" + """
            pure Forward(n: Integer): Integer {
              emit Notice.Closed
              return n
              verify "forward" { (2) == 2 }
            }
            """);
        Assert.Equal(1, exit);
        Assert.Equal([code], output.Split('\n').Where(line => line.StartsWith("  ERR ", StringComparison.Ordinal))
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]));
    }

    [Fact]
    public void TheGuideShowsTheOrderedEventsOfEachCommand()
    {
        var (exit, output) = Compile(Commands);
        Assert.True(exit == 0, output);
        using var docs = JsonDocument.Parse(Page("docs.json"));
        var graph = docs.RootElement.GetProperty("modules")[0].GetProperty("unions")[1].GetProperty("transitionGraph");
        var edges = graph.GetProperty("transitions");
        Assert.Equal(["Notice.Added(n)", "Notice.Closed"],
            edges[0].GetProperty("emits").EnumerateArray().Select(e => e.GetProperty("expression").GetString()));
        Assert.False(edges[1].TryGetProperty("emits", out _));
        Assert.Equal(["    Open -->|\"Add, emits Notice.Added, emits Notice.Closed\"| Shut", "    Shut -->|\"Reset\"| Open"],
            Page("Test.md").Split('\n').Where(l => l.Contains(" -->|", StringComparison.Ordinal)));
        Assert.Equal(["Add", "Add"], docs.RootElement.GetProperty("events").EnumerateArray()
            .Select(e => e.GetProperty("emitters")[0].GetProperty("command").GetString()));
        Assert.Contains("→ `Shut`, emits `Notice.Added`, emits `Notice.Closed`", Page("Test.md"));
        Assert.Contains("Test.State.Add", Page("EVENT-FLOW.md"));
    }

    [Theory]
    [InlineData(Commands)]
    [InlineData(Function)]
    public void BothKindsOfEmitterLoseEachEventAndSwapThePair(string source)
    {
        var (exit, output) = Compile(source, "--update-baseline");
        Assert.True(exit == 0, output);
        using var docs = JsonDocument.Parse(Page("docs.json"));
        var variants = docs.RootElement.GetProperty("evidence").GetProperty("variants").EnumerateArray().ToList();
        Assert.Equal(["EventDeletion", "EventReorder", "EventDeletion"], variants.Select(v => v.GetProperty("op").GetString()));
        Assert.All(variants, v => Assert.Equal("DistinguishedByRowFailure", v.GetProperty("verdict").GetString()));
    }

    [Fact]
    public void ACreationEmitsOnceAndTheHistoryCarriesOnlyTheState()
    {
        var (exit, output) = Compile(Creation);
        Assert.True(exit == 0, output);
        var (failed, diagnostic) = Compile(Creation.Replace("emits [Notice.First]", "emits []", StringComparison.Ordinal));
        Assert.Equal(1, failed);
        Assert.Contains("events.Count = 1", diagnostic);
    }

    [Fact]
    public void MissingEventEvidenceLeavesADeletionAlive()
    {
        var (exit, output) = Compile(Creation.Replace(" emits [Notice.First]", "", StringComparison.Ordinal), "--update-baseline");
        Assert.Equal(1, exit);
        Assert.Contains("TRULIC3017", output);
        Assert.Contains("Notice.First", output);
    }

    [Fact]
    public void AProtectedArgumentStaysHiddenInTheExpectedEvent()
    {
        var (exit, output) = Compile("""
            module Test
            tag Secret propagates redacts
            union Notice { Added(N: Integer), Closed }
            union State {
              Open, Shut
              transitions {
                init Open
                Add(n: @Secret Integer): Open => Shut
                  emits Notice.Added(n)
                Reset: Shut => Open
                verify "add" {
                  Add(Open, 987654321) == Shut emits [Notice.Added(987654321)]
                  then Reset == Open emits []
                  then Add(3) == Shut
                }
              }
            }
            """);
        Assert.True(exit == 0, output);
        foreach (var text in new[] { output, Page("Test.md"), Page("docs.json"), Page("index.html") })
            Assert.DoesNotContain("987654321", text);
    }
}
