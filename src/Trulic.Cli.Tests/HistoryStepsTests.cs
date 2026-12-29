using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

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
    public void AResetShowsItsPublicReplacementEvenWhenTheInputWasProtected(bool fact)
    {
        var (exit, output) = Compile($$"""
            module Secrets
            tag Secret propagates redacts
            @Secret
            const Pin: Integer = 987654321
            union Notice { Wipe }
            shape Log {
              Count: Integer
              Tag: Integer
              transitions {
                init { Count: Pin, Tag: 1 }
                {{(fact ? "Notice { Wipe: _ => with { Count: 0, Tag: 5 } }" : "Reset: _ => with { Count: 0, Tag: 5 }")}}
                verify "solo" {
                  {{(fact ? "[Notice.Wipe]" : "Reset(Log { Count: Pin, Tag: 1 })")}} == Log { Count: 0, Tag: 5 }
                }
                verify "history" {
                  {{(fact ? "[Notice.Wipe]" : "Reset(Log { Count: Pin, Tag: 1 })")}} is { Tag: 5 }
                  and Read() == 0
                }
              }
            }
            pure Read(log: Log): Integer {
              return log.Count
              verify "empty" { (Log { Count: 0, Tag: 1 }) == 0 }
            }
            """);
        Assert.True(exit == 0, output);
        var page = Page("Secrets.md");
        Assert.Contains("== Log { Count: 0, Tag: 5 }", page);
        Assert.Contains("and Read()` == 0 _[verified]_", page);
        Assert.DoesNotContain("987654321", page);
    }

    [Theory]
    [InlineData("command")]
    [InlineData("rejection")]
    [InlineData("facts")]
    public void TheFirstReceiverProtectsTheHistory(string start)
    {
        var step = start switch
        {
            "facts" => "[Event.Kept] is { Tag: 1 }",
            "rejection" => "Keep(Log { Count: Pin, Tag: 1 }, false) rejects E.Stop",
            _ => "Keep(Log { Count: Pin, Tag: 1 }, true) is { Tag: 1 }",
        };
        var (exit, output) = Compile($$"""
            module Secrets
            tag Secret propagates redacts
            @Secret
            const Pin: Integer = 987654321
            error E { Stop }
            union Event { Kept }
            shape Log {
              Count: Integer
              Tag: Integer
              transitions {
                init { Count: Pin, Tag: 0 }
                Keep(ok: Boolean): _ => with { Tag: 1 }
                  check ok rejects E.Stop
                Event {
                  Kept: _ => with { Tag: 1 }
                }
                verify "secret" {
                  Keep(Log { Count: 0, Tag: 0 }, true) is { Tag: 1 }
                  Keep(Log { Count: 0, Tag: 1 }, false) rejects E.Stop
                  [Event.Kept] is { Tag: 1 }
                  {{step}}
                  and Read() == 987654321
                }
              }
            }
            pure Read(log: Log): Integer {
              return log.Count
              verify "empty" { (Log { Count: 0, Tag: 1 }) == 0 }
            }
            """);
        Assert.True(exit == 0, output);
        Assert.Contains("and Read()` == [redacted]", Page("Secrets.md"));
        foreach (var text in new[] { output, Page("Secrets.md"), Page("docs.json"), Page("index.html") })
            Assert.DoesNotContain("987654321", text);
    }

    [Theory]
    [InlineData("Empty")]
    [InlineData("Full { Count: Pin }")]
    public void ARejectedFactRetainsTheProtectedPayloadOfTheGovernedField(string initial)
    {
        var (exit, output) = Compile($$"""
            module Secrets
            tag Secret propagates redacts
            tag Public
            @Secret
            const Pin: Integer = 987654321
            error E { Stop }
            private pure Replace(_n: Integer): @Public Integer { return 12 }
            union Event { Kept(Ok: Boolean) }
            union State { Empty, Full(Count: Integer) }
            shape Log {
              Status: State
              Tag: Integer
              transitions on Status {
                init { Status: {{initial}}, Tag: 1 }
                Event {
                  Kept(ok): _ => unchanged
                    check ok rejects E.Stop
                }
                Read: Full(n) => unchanged with { Tag: Replace(n) }
                verify "secret" {
                  [Event.Kept(true)] is { Tag: 1 }
                  [Event.Kept(false)] from Full { Count: Pin } rejects E.Stop
                  then Read is { Tag: 12 }
                  [Event.Kept(false)] from Empty rejects E.Stop
                  and IsEmpty() == true
                }
              }
            }
            pure IsEmpty(log: Log): Boolean {
              return log.Status == State.Empty
              verify "empty" { (Log { Status: Empty, Tag: 1 }) == true }
            }
            """);
        Assert.True(exit == 0, output);
        Assert.Contains("and IsEmpty()` == true _[verified]_", Page("Secrets.md"));
        var quotes = Page("Secrets.md").Split('\n').Where(line => line.StartsWith("- `Replace(", StringComparison.Ordinal));
        Assert.Equal(["- `Replace([redacted]) → 12 (via Log \"secret\": then Read() is { Tag: 12 })`"], quotes);
        foreach (var text in new[] { output, Page("Secrets.md"), Page("docs.json"), Page("index.html") })
            Assert.DoesNotContain("987654321", text);
    }

    [Fact]
    public void CommandsAndFactsProtectValuesFromASourcePatternInCallerQuotes()
    {
        var (exit, output) = Compile("""
            module Secrets
            tag Secret propagates redacts
            tag Public
            private pure Replace(_n: Integer): @Public Integer { return 12 }
            union Event { Label }
            union Store {
              Empty
              Full(Count: Integer, Label: Integer)
              transitions {
                init Empty
                Put(n: @Secret Integer): Empty => Full { Count: n, Label: 12 }
                Keep: Full { Count: n, Label: m } => Full { Count: n, Label: m }
                Relabel: Full { Count: n, Label: _ } => Full { Count: n, Label: Replace(n) }
                Event {
                  Label: Full { Count: n, Label: _ } => Full { Count: n, Label: Replace(n) }
                  Label: Empty => unchanged
                }
                verify "secret" {
                  Put(Empty, 918274) == Store.Full { Count: 918274, Label: 12 }
                  then Relabel == Store.Full { Count: 918274, Label: 12 }
                  then [Event.Label] == Store.Full { Count: 918274, Label: 12 }
                  then Keep == Store.Full { Count: 918274, Label: 12 }
                }
              }
            }
            """);
        Assert.True(exit == 0, output);
        using var docs = JsonDocument.Parse(Page("docs.json"));
        Assert.Contains("then Keep()` == Store.Full { Count: [redacted], Label: 12 }", Page("Secrets.md"));
        var quotes = docs.RootElement.GetProperty("modules")[0].GetProperty("functions")[0].GetProperty("callers").GetProperty("quotes");
        Assert.Equal(new[]
        {
            "Replace([redacted]) → 12 (via Store \"secret\": then Relabel() == Store.Full { Count: [redacted], Label: 12 })",
            "Replace([redacted]) → 12 (via Store \"secret\": then [Event.Label] == Store.Full { Count: [redacted], Label: 12 })",
        }, quotes.EnumerateArray().Select(quote => quote.GetString()));
        foreach (var text in new[] { output, Page("Secrets.md"), Page("docs.json"), Page("index.html") })
            Assert.DoesNotContain("918274", text);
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
        Assert.DoesNotContain("data-history=", Page("index.html"));
        Assert.DoesNotContain("\"observation\"", Page("docs.json"));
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
        Assert.Contains($"data-step=\"{(facts ? 2 : 1)}\"", Page("index.html"));
        Assert.DoesNotContain("data-step=\"3\"", Page("index.html"));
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
        Assert.Contains("lifecycle · row 1 · assumed start", Page("index.html"));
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
              [Event.Good, Event.Bad(0)] rejects Err.Invalid
              then [Event.Good] == State.Done
            }
          }
        }
        """);
        Assert.True(exit == 0, output);
        using var docs = JsonDocument.Parse(Page("docs.json"));
        var graph = docs.RootElement.GetProperty("modules")[0].GetProperty("unions").EnumerateArray()
            .Single(u => u.GetProperty("name").GetString() == "State").GetProperty("transitionGraph");
        var attempts = graph.GetProperty("transitions").EnumerateArray()
            .Where(e => e.TryGetProperty("examples", out _)).SelectMany(e => e.GetProperty("examples").EnumerateArray()
                .Select(x => (e.GetProperty("name").GetString(), e.GetProperty("from").GetString(), x.GetProperty("kind").GetString())));
        Assert.Equal([("Bad", "Idle", "verified"), ("Bad", "Done", "verifiedRejection"),
            ("Good", "Idle", "rolledBack"), ("Good", "Idle", "verified")], attempts);
    }

    [Fact]
    public void AnInheritedCommandLinksToItsOwnDecisionAtCoincidentLocations()
    {
        File.WriteAllText(Path.Combine(_root, "Lifecycle.trulic"), """
            module Test.Lifecycle
            union Status {
              Open, Shut
              transitions {
                init Open
                Close: Open => Shut [#Lock]
                verify "close" { Close(Open) == Shut }
              }
            }
            [#Lock]: "When does the door lock?"
            """);
        var (exit, output) = Compile("""
            module Test.Door
            import Test.Lifecycle { Status }
            union Light {
              On, Off
              transitions {
                Switch: On => Off [#Light]
                verify "off" { Switch(On) == Off }
              }
            }
            [#Light]: "When does the light go out?"
            shape Door {
              Status: Status
              Number: Integer
              transitions on Status {
                Close(n: Integer)
                  with { Number: n }
                verify "close" { Close(Door { Status: Status.Open, Number: 1 }, 2) is { Status: Status.Shut, Number: 2 } }
              }
            }
            """);
        Assert.True(exit == 0, output);
        using var docs = JsonDocument.Parse(Page("docs.json"));
        var door = docs.RootElement.GetProperty("modules").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "Test.Door");
        string? DecisionModule(string kind) => Assert.Single(door.GetProperty(kind)[0].GetProperty("transitionGraph")
            .GetProperty("transitions")[0].GetProperty("decisionTargets").EnumerateArray()).GetProperty("module").GetString();
        Assert.Equal("Test.Lifecycle", DecisionModule("shapes"));
        Assert.Equal("Test.Door", DecisionModule("unions"));
    }

    [Theory]
    [InlineData("Number: 41", "Number", 40)]
    [InlineData("Place: { Number: 41 }", "Place.Number", 40)]
    [InlineData("Number: > 41", "Number > 41", 40)]
    [InlineData("Label.Length: > 1", "Label.Length > 1", 1)]
    public void AQueryComparesTheReturnedFieldAndKeepsTheReceiver(string check, string path, int observed)
    {
        var (exit, output) = Compile($$"""
            module Test
            union Status { Open, Shut }
            shape Place { Number: Integer }
            shape Quote { Number: Integer, Place: Place, Label: String }
            shape Door {
              Status: Status
              Number: Integer
              transitions on Status {
                init Open
                Close: Open => Shut [#Lock]
                verify "closed" {
                  Close(Door { Status: Status.Open, Number: 20 }) is { Status: Status.Shut }
                  and Priced() is { {{check}} }
                }
              }
            }
            pure Priced(d: Door): Quote {
              return Quote { Number: d.Number * 2, Place: Place { Number: d.Number * 2 }, Label: "👍" }
              verify "zero" { (Door { Status: Status.Open, Number: 0 }) is { Number: 0 } }
            }
            [#Lock]: "When does the door lock?"
            """);
        Assert.True(exit == 1 && output.Contains("mismatch at " + path, StringComparison.Ordinal), output);
        var expected = check.Contains('>') ? path : path + " · expected 41";
        var mismatch = $"First mismatch · {expected} · observed {observed} · Before Shut · After Shut";
        Assert.Contains(mismatch, Page("Test.md"));
        var html = Page("index.html");
        Assert.Contains(mismatch.Replace(">", "&gt;", StringComparison.Ordinal), html);
        var detail = html.Split("data-detail=\"0\"")[1].Split("</section>")[0];
        Assert.Contains("href=\"#decisions/decision/Test.Lock\"", detail);
    }

    [Fact]
    public void TwoLoopsKeepTheMismatchOnTheUnchangedField()
    {
        var (exit, output) = Compile("""
            module Test
            union Status { Open, Shut }
            shape Door {
              Status: Status
              Number: Integer
              transitions on Status {
                init Open
                Close: Open => Shut
                Ring: Shut => unchanged
                Knock: Shut => unchanged
                verify "closed" {
                  Close(Door { Status: Status.Open, Number: 20 }) is { Status: Status.Shut }
                  then Ring() is { Number: 21 }
                  Knock(Door { Status: Status.Shut, Number: 20 }) is { Number: 20 }
                }
              }
            }
            """);
        Assert.True(exit == 1 && output.Contains("mismatch at Number", StringComparison.Ordinal), output);
        var html = Page("index.html");
        Assert.Contains("First mismatch · Number · expected 21 · observed 20", html);
        Assert.Contains("First mismatch · Number · expected 21 · observed 20", Page("Test.md"));
        Assert.Contains("__bend1 route1@", html);
        Assert.Contains("__bend2 route2@", html);
    }

    [Fact]
    public void AThrownCommandHasNoRecordedDestination()
    {
        Compile("""
            module Test
            union Status { Draft, Paid, Shipped }
            shape Order {
              Total: Integer
              Status: Status
              transitions on Status {
                init Draft
                Pay: Draft => Paid
                Ship: Paid => Shipped
                  with { Total: Total * 2 }
                verify "one" {
                  Pay(Order.Small) is { Status: Status.Paid }
                  then Ship() is { Status: Status.Shipped }
                }
              }
              example Small { Total: 9223372036854775807, Status: Status.Draft }
            }
            """);
        using var docs = JsonDocument.Parse(Page("docs.json"));
        var step = docs.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0].GetProperty("transitionGraph")
            .GetProperty("verifications")[0].GetProperty("assertions")[1];
        Assert.Equal("threw", step.GetProperty("example").GetProperty("execution").GetString());
        var observation = step.GetProperty("history").GetProperty("observation");
        Assert.Equal("Paid", observation.GetProperty("before").GetString());
        Assert.False(observation.TryGetProperty("after", out _));
        Assert.Contains("Step 2 · unverified · threw an exception", Page("index.html"));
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
