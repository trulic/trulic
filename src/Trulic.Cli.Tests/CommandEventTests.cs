using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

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
        var (exit, output) = Compile(source, "--no-explore");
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
    public void TheShapeCanRejectBeforeTheUnionEvaluatesAnEvent()
    {
        var (exit, output) = Compile("""
            module Test
            error Fault { Forbidden }
            union Notice { First(N: Integer) }
            union State {
              Open, Shut
              transitions {
                init Open
                Close(n: Integer): Open => Shut
                  emits Notice.First(n + 1)
              }
            }
            shape Box {
              Status: State
              transitions on Status {
                Close(blocked: Boolean)
                  check !blocked rejects Fault.Forbidden
                verify "close" {
                  Close(Box { Status: State.Open }, 9223372036854775807, true) rejects Fault.Forbidden
                  Close(Box { Status: State.Open }, 1, false) is { Status: State.Shut } emits [Notice.First(2)]
                }
              }
            }
            """, "--no-explore");
        Assert.True(exit == 0, output);
        using var docs = JsonDocument.Parse(Page("docs.json"));
        var route = docs.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0]
            .GetProperty("transitionGraph").GetProperty("transitions")[0];
        Assert.Equal(["verifiedRejection", "verified"], route.GetProperty("examples").EnumerateArray()
            .Select(e => e.GetProperty("kind").GetString()));
    }

    [Fact]
    public void AStateClaimStillChecksEventArithmetic()
    {
        var source = Commands.Replace("emits Notice.Added(n)", "emits Notice.Added(n + 1)", StringComparison.Ordinal)
            .Replace("Notice.Added(2)", "Notice.Added(3)", StringComparison.Ordinal)
            .Replace(" == Shut emits [Notice.Added(n), Notice.Closed]", " == Shut", StringComparison.Ordinal);
        var (exit, output) = Compile(source);
        Assert.True(exit == 1, output);
        Assert.Contains("9223372036854775807", output);
    }

    [Fact]
    public void AnAliasCanSupplyEveryCaseOfAnEventUnion()
    {
        var (exit, output) = Compile("""
            module Test
            union Notice { First, Last }
            type NoticeAlias: Notice
            union State {
              Open, Shut
              transitions {
                init Open
                Add(n: NoticeAlias): Open => Shut
                  emits n
                verify "add" {
                  Add(Open, NoticeAlias(Notice.First)) == Shut emits [Notice.First]
                }
              }
            }
            """);
        Assert.True(exit == 0, output);
        using var docs = JsonDocument.Parse(Page("docs.json"));
        var events = docs.RootElement.GetProperty("events").EnumerateArray().ToArray();
        Assert.Equal(["First", "Last"], events.Select(e => e.GetProperty("case").GetString()));
        Assert.All(events, e => Assert.Equal("Add", Assert.Single(e.GetProperty("possibleEmitters").EnumerateArray())
            .GetProperty("command").GetString()));
    }

    [Theory]
    [InlineData("Notice.Added { N: n, N: 2 }", "TRULIC2036")]
    [InlineData("Notice.Moved(n, 0)", "TRULIC2067")]
    [InlineData("Notice.Moved { From: n }", "TRULIC2070")]
    [InlineData("Notice.Closed(n)", "TRULIC2096")]
    public void TheArrowChecksTheEventConstructor(string value, string code)
    {
        var source = Commands.Replace("Added(N: Integer)", "Added(N: Integer), Moved(From: Integer, To: Integer)", StringComparison.Ordinal)
            .Replace("emits Notice.Added(n)", $"emits {value}", StringComparison.Ordinal);
        var (exit, output) = Compile(source);
        Assert.True(exit == 1, output);
        Assert.Contains(code, output);
    }

    [Theory]
    [InlineData("(n > 0 ? Notice.Added(n) : Notice.Closed)", "Notice.Added(n)", "Notice.Closed")]
    [InlineData("Notice.Added(n)", "Notice.Added { N: > 0 }", "Notice.Added(0)")]
    [InlineData("Notice.Pair { A: n, B: 2 }", "Notice.Pair { A: n }", "Notice.Pair { A: 0 }")]
    public void TheSamplerChecksComputedEventsAndPartialExpectations(string value, string expected, string atZero)
    {
        var source = $$"""
            module Test
            union Notice { Added(N: Integer), Closed, Pair(A: Integer, B: Integer) }
            union State {
              Open, Shut
              transitions {
                init Open
                Add(n: Integer): Open => Shut
                  emits {{value}}
                verify "one" {
                  Add(Open, 1) == Shut
                  Add(Open, 0) == Shut emits [{{atZero}}]
                }
                verify "all" forall (n) where n > 0 {
                  Add(Open, n) == Shut emits [{{expected}}]
                }
              }
            }
            """;
        var (exit, output) = Compile(source);
        Assert.True(exit == 0, output);
        Assert.Contains("TRULIC3006", output);
        var (failed, diagnostic) = Compile(source.Replace($"emits [{expected}]", "emits [Notice.Closed]", StringComparison.Ordinal));
        Assert.True(failed == 1, diagnostic);
        Assert.Contains("FAIL ", diagnostic);
        Assert.Contains("forall_State_all", diagnostic);
    }

    [Fact]
    public void AnEventPayloadMustPassItsAliasChecks()
    {
        var source = Commands.Replace("union Notice", "type Positive: Integer check value > 0 rejects Bad\nunion Notice", StringComparison.Ordinal)
            .Replace("Added(N: Integer)", "Added(N: Positive)", StringComparison.Ordinal)
            .Replace("emits Notice.Added(n)", "emits Notice.Added(-1)", StringComparison.Ordinal);
        var (exit, output) = Compile(source);
        Assert.True(exit == 1, output);
        Assert.Contains("TRULIC2173", output);
    }

    [Fact]
    public void AnEventClauseMakesTheArrowRequireEvidence()
    {
        var source = Creation[..Creation.IndexOf("verify", StringComparison.Ordinal)] + "}\n}";
        var (exit, output) = Compile(source);
        Assert.True(exit == 1, output);
        Assert.Contains("TRULIC3005", output);
        (exit, output) = Compile(Creation);
        Assert.True(exit == 0, output);
        Assert.DoesNotContain("emits `Notice.First` (plain arrow", Page("Test.md"));
    }

    [Fact]
    public void TheShapeAlsoEmitsTheEventsOfItsImportedUnion()
    {
        var split = Decorated.IndexOf("shape Box", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(_root, "Base.trulic"),
            Decorated[..split].Replace("module Test", "module Base", StringComparison.Ordinal));
        var (exit, output) = Compile("module Test\nimport Base\n" + Decorated[split..]);
        Assert.True(exit == 0, output);
        using var docs = JsonDocument.Parse(Page("docs.json"));
        var events = docs.RootElement.GetProperty("events").EnumerateArray();
        Assert.Equal(["First:Base.State.Close", "First:Test.Box.Close", "Last:Test.Box.Close"],
            events.SelectMany(e => e.GetProperty("emitters").EnumerateArray()
                .Select(s => $"{e.GetProperty("case")}:{s.GetProperty("module")}.{s.GetProperty("name")}.{s.GetProperty("command")}")));
    }

    [Fact]
    public void TheShapeCoversTheUnionBranchThatBuildsItsEvent()
    {
        var (exit, output) = Compile("""
            module Test
            union Notice { Added(N: Integer) }
            union State {
              Open, Shut
              transitions {
                init Open
                Close(n: Integer): Open => Shut
                  emits Notice.Added(n > 0 ? 1 : 0)
                verify "positive" {
                  Close(Open, 1) == Shut emits [Notice.Added(1)]
                }
              }
            }
            shape Box {
              Status: State
              transitions on Status {
                verify "zero" {
                  Close(Box { Status: State.Open }, 0) is { Status: State.Shut } emits [Notice.Added(0)]
                }
              }
            }
            """, "--update-baseline");
        Assert.True(exit == 0, output);
        using var docs = JsonDocument.Parse(Page("docs.json"));
        var variants = docs.RootElement.GetProperty("evidence").GetProperty("variants").EnumerateArray();
        var comparison = Assert.Single(variants, v => v.GetProperty("op").GetString() == "RelationalSwap");
        Assert.Equal("DistinguishedByRowFailure", comparison.GetProperty("verdict").GetString());
        Assert.Equal("Test.Box", Assert.Single(comparison.GetProperty("caughtBy").EnumerateArray()).GetProperty("target").GetString());
    }

    [Fact]
    public void ARejectionClaimDoesNotNeedThePayloadOfASuccess()
    {
        var (exit, output) = Compile("""
            module Test
            error Fault { Invalid }
            union Notice { Added(N: Integer), Closed }
            union State {
              Open, Shut
              transitions {
                init Open
                Add(n: Integer): Open => Shut
                  check n > 0 rejects Fault.Invalid
                  emits (n > 1 ? Notice.Added(n) : Notice.Closed)
                verify "cases" {
                  Add(Open, 0) rejects Fault.Invalid
                  Add(Open, 1) == Shut emits [Notice.Closed]
                  Add(Open, 2) == Shut emits [Notice.Added(2)]
                }
                verify "invalid" forall (n) where n <= 0 {
                  Add(Open, n) rejects Fault.Invalid
                }
              }
            }
            """);
        Assert.True(exit == 0, output);
        using var docs = JsonDocument.Parse(Page("docs.json"));
        var graph = docs.RootElement.GetProperty("modules")[0].GetProperty("unions")[1].GetProperty("transitionGraph");
        Assert.Equal("proven", graph.GetProperty("forallClaims")[0].GetProperty("result").GetProperty("kind").GetString());
    }

    [Fact]
    public void AStateClaimDoesNotCompareAComputedEvent()
    {
        var (exit, output) = Compile("""
            module Test
            union Notice { First, Last }
            union State {
              Open, Shut
              transitions {
                init Open
                Add(n: Integer): Open => Shut
                  emits (n > 0 ? Notice.First : Notice.Last)
                verify "cases" {
                  Add(Open, 1) == Shut emits [Notice.First]
                  Add(Open, 0) == Shut emits [Notice.Last]
                }
                verify "state" forall (n) {
                  Add(Open, n) == Shut
                }
              }
            }
            """);
        Assert.True(exit == 0, output);
        using var docs = JsonDocument.Parse(Page("docs.json"));
        var graph = docs.RootElement.GetProperty("modules")[0].GetProperty("unions")[1].GetProperty("transitionGraph");
        Assert.Equal("proven", graph.GetProperty("forallClaims")[0].GetProperty("result").GetProperty("kind").GetString());
    }

    [Fact]
    public void EachExecutedEventHasItsOwnLineCoverage()
    {
        var source = Commands[..Commands.IndexOf("verify \"all\"", StringComparison.Ordinal)] + "}\n}";
        var (exit, output) = Compile(source, "--report", "cobertura=coverage.xml");
        Assert.True(exit == 0, output);
        var coverage = System.Xml.Linq.XDocument.Load(Path.Combine(_root, "coverage.xml"));
        var command = coverage.Descendants("class").Single(c => (string?)c.Attribute("name") == "Test.State.Add");
        Assert.Equal([(7, 2), (8, 2), (9, 2)], command.Descendants("line")
            .Select(line => ((int)line.Attribute("number")!, (int)line.Attribute("hits")!)));
    }

    [Fact]
    public void TheShapeUpdatesBeforeTheUnionEvaluatesAnEvent()
    {
        var (exit, output) = Compile("""
            module Test
            union Notice { First(N: Integer) }
            union State {
              Open, Shut
              transitions {
                init Open
                Close(n: Integer): Open => Shut
                  emits Notice.First(n + 1)
              }
            }
            shape Box {
              Status: State
              Count: Integer
              transitions on Status {
                Close
                  with { Count: (Count / 2).toIntegerExact() }
                verify "close" {
                  Close(Box { Status: State.Open, Count: 3 }, 9223372036854775807) is { Status: State.Shut }
                }
              }
            }
            """, "-v");
        Assert.Equal(1, exit);
        Assert.Contains("The fraction is not integral.", output);
    }

    [Fact]
    public void TheGuideShowsTheOrderedEventsOfEachCommand()
    {
        var (exit, output) = Compile(Commands);
        Assert.True(exit == 0, output);
        using var docs = JsonDocument.Parse(Page("docs.json"));
        var graph = docs.RootElement.GetProperty("modules")[0].GetProperty("unions")[1].GetProperty("transitionGraph");
        var records = graph.GetProperty("verifications")[0].GetProperty("assertions").EnumerateArray()
            .Select(a => a.GetProperty("history").GetProperty("observation")).ToArray();
        Assert.Equal(["Open", "Shut", "Open"], records.Select(s => s.GetProperty("before").GetString()));
        Assert.Equal(["Shut", "Open", "Shut"], records.Select(s => s.GetProperty("after").GetString()));
        Assert.Equal(["Added(2),Closed", "", "Added(3),Closed"], records.Select(s => s.TryGetProperty("events", out var events)
            ? string.Join(",", events.EnumerateArray().Select(e => e.GetString())) : ""));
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
        string[] edits = source == Function
            ? ["EventDeletion", "EventReorder", "EventDeletion"]
            : ["ArrowTargetSwap", "EventDeletion", "EventReorder", "EventDeletion"];
        Assert.Equal(edits, variants.Select(v => v.GetProperty("op").GetString()));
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
    public void AnEmittingCommandKeepsWrittenCommandNamesAvailable()
    {
        var source = Creation.Replace("Close: Open", "Create__Run(flag: Boolean): init => Open\n    Close: Open", StringComparison.Ordinal)
            .Replace("Create() == Open", "Create__Run(false) == Open\n      Create() == Open", StringComparison.Ordinal);
        var (exit, output) = Compile(source);
        Assert.True(exit == 0, output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADeletionCanRemoveTheOnlyClauseOnADecoratedCommand(bool addsParameter)
    {
        var source = Decorated.Replace("with { Count: Count + 1 }", "", StringComparison.Ordinal)
            .Replace("Count: 2 } emits", "Count: 1, Status: State.Shut } emits", StringComparison.Ordinal)
            .Replace("Count: 2", "Count: 1", StringComparison.Ordinal);
        if (addsParameter)
            source = source.Replace("Close(n: Integer):", "Close:", StringComparison.Ordinal)
                .Replace("Close\n", "Close(n: Integer)\n", StringComparison.Ordinal);
        var (exit, output) = Compile(source, "--update-baseline");
        Assert.True(exit == 0, output);
        using var docs = JsonDocument.Parse(Page("docs.json"));
        var variants = docs.RootElement.GetProperty("evidence").GetProperty("variants").EnumerateArray().ToList();
        Assert.Equal(
            [
                ("Test.Box", "VariantValueStep", "DistinguishedByAnalysis"),
                ("Test.Box", "EventDeletion", "DistinguishedByRowFailure"),
                ("Test.State", "ArrowTargetSwap", "DistinguishedByRowFailure"),
                ("Test.State", "EventDeletion", "DistinguishedByRowFailure"),
            ],
            variants.Select(v => (v.GetProperty("subject").GetString(), v.GetProperty("op").GetString(), v.GetProperty("verdict").GetString())));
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
                  emits Notice.Added(423891)
                Reset: Shut => Open
                verify "add" {
                  Add(Open, 987654321) == Shut emits [Notice.Added(987654321), Notice.Added(423891)]
                  then Reset == Open emits []
                  then Add(3) == Shut
                }
              }
            }
            """);
        Assert.True(exit == 0, output);
        foreach (var text in new[] { output, Page("Test.md"), Page("docs.json"), Page("index.html") })
            Assert.DoesNotContain("987654321", text);
        Assert.Contains("emits [Notice.Added([redacted]), Notice.Added(423891)]", Page("Test.md"));
        Assert.Single(output.Split('\n').Where(line => line.Contains("TRULIC2023", StringComparison.Ordinal)));
    }
}
