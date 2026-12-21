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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AQueryCannotRevealAProtectedWrite(bool passes)
    {
        const string source = """
        module Secrets
        tag Secret propagates redacts
        shape Log {
          Count: Integer
          Tag: Integer
          transitions {
            init { Count: 0, Tag: 1 }
            Put(n: @Secret Integer): _ => with { Count: n }
            verify "secret" {
              Put(Log { Count: 0, Tag: 1 }, 987654321) is { Count: 987654321 }
              and Read() == 987654321
            }
          }
        }

        pure Read(log: Log): Integer {
          if (log.Count > 0) { return log.Count }
          return 0
          verify "empty" { (Log { Count: 0, Tag: 1 }) == 0 }
        }
        """;
        var (exit, output) = Compile(passes ? source : source.Replace("and Read() == 987654321", "and Read() == 123876549", StringComparison.Ordinal));
        Assert.Equal(passes ? 0 : 1, exit);
        foreach (var text in new[] { output, Page("Secrets.md"), Page("docs.json"), Page("index.html") })
        {
            Assert.DoesNotContain("987654321", text);
            Assert.DoesNotContain("123876549", text);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUnexpectedSuccessWithholdsLaterEvidence(bool facts)
    {
        var source = facts
            ? Facts.Replace("then [Notice.Tick] is { Count: 2 }", "then [Notice.Tick] rejects Limit.Full", StringComparison.Ordinal)
            : Commands.Replace("Ship(Order.Draft)", "Pay(Order.Draft)", StringComparison.Ordinal);
        var (exit, output) = Compile(source);
        Assert.Equal(1, exit);
        using var docs = JsonDocument.Parse(Page("docs.json"));
        var owner = docs.RootElement.GetProperty("modules")[0].GetProperty(facts ? "shapes" : "unions")[0];
        var rows = owner.GetProperty("transitionGraph").GetProperty("verifications")[0].GetProperty("assertions");
        var results = rows.EnumerateArray().Select(row => row.GetProperty("example").GetProperty("result").GetProperty("kind").GetString()).ToArray();
        Assert.Equal(facts ? ["verified", "failed", "unverified", "unverified", "unverified"]
            : new[] { "failed", "unverified", "unverified", "unverified", "unverified" }, results);
        Assert.Contains("expected a rejection", output);
    }

    [Fact]
    public void AQueryCanRejectOrCheckItsOwnScalarResult()
    {
        const string source = """
        module Shop
        error E { Nope }
        union Order {
          Draft
          Paid
          transitions {
            init Draft
            Pay: Draft => Paid
            verify "paid" {
              Pay(Order.Draft) == Order.Paid
              and Total(0) rejects E.Nope
              and Total(2) is { value > 0 }
              then Pay rejects NotAllowed
            }
          }
        }
        pure Total(_order: Order, n: Integer): Integer
          rejects E
          check n > 0 rejects E.Nope
        {
          return n
          verify "two" {
            (Order.Draft, 2) == 2
            (Order.Draft, 0) rejects E.Nope
          }
        }
        """;
        var (exit, output) = Compile(source);
        Assert.True(exit == 0, output);
        var lines = Page("Shop.md").Split('\n').Where(line => line.Contains("and Total(", StringComparison.Ordinal));
        Assert.Equal(["and Total(0)` rejects E.Nope _[verified]_ — rejected", "and Total(2)` is { value > 0 } _[verified]_ — returned a value"],
            lines.Select(line => line[line.IndexOf("and Total(", StringComparison.Ordinal)..]));
    }

    [Fact]
    public void AHistoryKeepsItsAssumedStartAcrossAQuery()
    {
        var source = Commands.Replace("Ship(Order.Draft) rejects NotAllowed", "Pay(Order.Paid) rejects NotAllowed", StringComparison.Ordinal)
            .Replace("then Pay == Order.Paid", "then Pay rejects NotAllowed", StringComparison.Ordinal);
        Compile(source);
        using var docs = JsonDocument.Parse(Page("docs.json"));
        var rows = docs.RootElement.GetProperty("modules")[0].GetProperty("unions")[0]
            .GetProperty("transitionGraph").GetProperty("verifications")[0].GetProperty("assertions");
        Assert.Equal(["assumed", "assumed", null, "assumed", null],
            rows.EnumerateArray().Select(row => row.TryGetProperty("startKind", out var kind) ? kind.GetString() : null));
    }

    [Fact]
    public void ARejectedFactListRestoresTheInitialUnionCase()
    {
        var (exit, output) = Compile("""
        module Test
        error Err { Invalid }
        union Event { Bad(N: Integer), Good }
        union State {
          Idle
          Done
          transitions {
            init Idle
            Event {
              Bad(n): _ => Done
                check n > 0 rejects Err.Invalid
              Good: _ => Done
            }
            verify "recover" {
              [Event.Bad(1)] == State.Done
              [Event.Bad(0)] rejects Err.Invalid
              then [Event.Good] == State.Done
            }
          }
        }
        """);
        Assert.True(exit == 0, output);
    }

    [Fact]
    public void AnUnexpectedRejectionIdentifiesTheStepThatLeftNoState()
    {
        var (exit, output) = Compile(Commands.Replace("Ship(Order.Draft) rejects NotAllowed", "Ship(Order.Draft) == Order.Shipped", StringComparison.Ordinal));
        Assert.Equal(1, exit);
        Assert.Contains("Step 1 (line 12) rejected", output);
        Assert.DoesNotContain("Cannot access Value", output);
    }

    [Fact]
    public void TheFirstCommandPinsTheGenericState()
    {
        const string source = """
        module Stock
        union Box<T> {
          Empty
          Full(V: T)
          transitions {
            init Empty
            Fill(v: T): Empty => Full(v)
            Reset: Full => Empty
            verify "test" {
              Fill(Empty, 1) == Full(1)
              then Reset == Empty
            }
          }
        }
        """;
        var (exit, output) = Compile(source);
        Assert.True(exit == 0, output);
        Assert.Contains("Step 2 · `then Reset()` == Empty", Page("Stock.md"));
        var (failed, diagnostic) = Compile(source.Replace("then Reset == Empty", "and ReadText() == true", StringComparison.Ordinal) + "\n" + """
            pure ReadText(b: Box<String>): Boolean {
              return b == Box.Empty
              verify "empty" { (Box.Empty) == true }
            }
            """);
        Assert.Equal(1, failed);
        Assert.Contains("TRULIC2146 Test.trulic(11,20)", diagnostic);
        Assert.DoesNotContain("TRULIC0001", diagnostic);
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
