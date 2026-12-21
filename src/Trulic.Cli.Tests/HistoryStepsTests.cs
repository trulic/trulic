using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class HistoryStepsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("history-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private const string Facts = """
        module Counter
        union Notice { Tick, Reset }
        error Limit { Full }
        shape Log {
          Count: Integer

          transitions {
            init { Count: 0 }
            Notice {
              Tick: _ => with { Count: Count + 1 }
                check Count < 2 rejects Limit.Full
              Reset: _ => with { Count: 0 }
            }

            verify "only two" {
              [Notice.Tick] is { Count: 1 }
              then [Notice.Tick] is { Count: 2 }
              then [Notice.Reset, Notice.Tick, Notice.Tick, Notice.Tick] rejects Limit.Full
              and CountOf() == 2
              then [Notice.Reset] is { Count: 0 }
            }
          }
        }

        pure CountOf(log: Log): Integer {
          return log.Count
          verify "empty" { (Log { Count: 0 }) == 0 }
        }
        """;

    private const string Commands = """
        module Test
        union Order {
          Draft
          Paid
          Shipped

          transitions {
            init Draft
            Pay: Draft => Paid
            Ship: Paid => Shipped
            verify "lifecycle" {
              Ship(Order.Draft) rejects NotAllowed
              then Pay == Order.Paid
              and IsDraft() == false
              then Ship() == Order.Shipped
              and IsDraft() == false
            }
          }
        }

        pure IsDraft(o: Order): Boolean {
          return o == Order.Draft
          verify "paid" { (Order.Draft) == true }
        }
        """;

    private (int Exit, string Output) Compile(string source)
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"docs":{"formats":["markdown","json","html"]}}""");
        File.WriteAllText(Path.Combine(_root, "Test.trulic"), source);
        return CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
    }

    private string Page(string file) => File.ReadAllText(Path.Combine(_root, "docs", "generated", file));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARejectionRetainsTheStateAndAQueryOnlyObservesIt(bool facts)
    {
        var (exit, output) = Compile(facts ? Facts : Commands);
        Assert.True(exit == 0, output);
        var markdown = Page(facts ? "Counter.md" : "Test.md");
        var html = Page("index.html");
        var json = Page("docs.json");
        using var docs = JsonDocument.Parse(json);
        var owner = docs.RootElement.GetProperty("modules")[0].GetProperty(facts ? "shapes" : "unions")[0];
        var rows = owner.GetProperty("transitionGraph").GetProperty("verifications")[0].GetProperty("assertions");
        var steps = rows.EnumerateArray().Select(row =>
        {
            var step = row.GetProperty("history");
            var run = row.GetProperty("example");
            return (step.GetProperty("firstRow").GetInt32(), step.GetProperty("step").GetInt32(),
                step.GetProperty("kind").GetString(), step.TryGetProperty("name", out var name) ? name.GetString() : null,
                run.GetProperty("result").GetProperty("kind").GetString(), run.GetProperty("execution").GetString());
        }).ToArray();
        (int, int, string?, string?, string?, string?)[] expected = facts
            ? [(1, 1, "facts", null, "verified", "returned"), (1, 2, "facts", null, "verified", "returned"),
               (1, 3, "facts", null, "verified", "rejected"), (1, 4, "query", "CountOf", "verified", "returned"),
               (1, 5, "facts", null, "verified", "returned")]
            : [(1, 1, "command", "Ship", "verified", "rejected"), (1, 2, "command", "Pay", "verified", "returned"),
               (1, 3, "query", "IsDraft", "verified", "returned"), (1, 4, "command", "Ship", "verified", "returned"),
               (1, 5, "query", "IsDraft", "verified", "returned")];
        Assert.Equal(expected, steps);
        foreach (var text in new[] { markdown, html, json }) Assert.DoesNotContain("$state", text);
        Assert.Contains("## Scenarios", markdown);
        Assert.True(markdown.IndexOf("## Scenarios", StringComparison.Ordinal) < markdown.IndexOf("**Evidence in this build**", StringComparison.Ordinal));
        var displayed = markdown.Split('\n').Where(s => s.Contains("Step ", StringComparison.Ordinal))
            .Select(s => s[s.IndexOf("Step ", StringComparison.Ordinal)..].Split('`')[1]).ToArray();
        Assert.Equal(facts
            ? new[] { "[Notice.Tick]", "then [Notice.Tick]", "then [Notice.Reset, Notice.Tick, Notice.Tick, Notice.Tick]", "and CountOf()", "then [Notice.Reset]" }
            : ["Ship(Order.Draft)", "then Pay()", "and IsDraft()", "then Ship()", "and IsDraft()"], displayed);
        foreach (var input in displayed) Assert.Contains(input, html);
    }

    [Fact]
    public void ACreationSuppliesStateOnlyAfterSuccess()
    {
        const string source = """
        module New
        error E { Invalid }
        union Ticket {
          Open
          Closed
          transitions {
            Start(n: Integer): init => Open
              check n > 0 rejects E.Invalid
            Close: Open => Closed
            verify "start" {
              Start(0) rejects E.Invalid
              Start(1) == Ticket.Open
              then Close == Ticket.Closed
            }
          }
        }
        """;
        var (exit, output) = Compile(source);
        Assert.True(exit == 0, output);
        var (failed, diagnostic) = Compile(source.Replace("Start(1) == Ticket.Open", "", StringComparison.Ordinal));
        Assert.Equal(1, failed);
        Assert.Equal(["  ERR TRULIC2128 Test.trulic(13,7): A rejected creation leaves no state for this step."],
            diagnostic.Split('\n').Where(line => line.Contains("ERR ", StringComparison.Ordinal)).Select(line => line.TrimEnd()));
    }

    [Fact]
    public void AFailedQueryShowsTheStepsThatLedToIt()
    {
        var (exit, output) = Compile(Facts.Replace("and CountOf() == 2", "and CountOf() == 1", StringComparison.Ordinal));
        Assert.Equal(1, exit);
        Assert.Equal(["Step 1 · facts · verified (line 16)", "Step 2 · facts · verified (line 17)",
            "Step 3 · facts · verified (line 18)", "Step 4 · CountOf · failed (line 19)"],
            output.Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("Step ", StringComparison.Ordinal)));
    }
}
