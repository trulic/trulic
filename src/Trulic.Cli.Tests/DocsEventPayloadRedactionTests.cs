using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// An expected event shows each payload field that a protected value fills as <c>[redacted]</c> in every format, in
/// each success form and on a failed row. The value can arrive through a parameter's tag, a <c>let</c>, a call that
/// emits, a protected argument, or a protected value that the called function reads itself (#1673). The case, the
/// other fields, a case with no payload and the checked paths stay shown, and an event that no protected value reaches
/// stays whole. A failed row can expect a case or a field that no emit produced, such as a case whose name only another
/// union emits: when a protected value reaches the events, each such field is hidden. An <c>is { … }</c> item that tests
/// a hidden field is hidden after its path (#1861).
/// </summary>
[Collection("CliConsole")]
public sealed class DocsEventPayloadRedactionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-event-payloads-" + Guid.NewGuid().ToString("N"));

    // Each protected value is a code no other text of the output holds. `Seal`'s own parameter is public, so the
    // value its row passes to it stays shown.
    private const string Source = """
        module Probe.Events

        tag Secret

        shape Receipt {
          N: Integer
        }

        union Audit {
          Stamped(At: Instant, Count: Integer, Code: String)
          Coded(Code: String)
          Retried(Code: String, Count: Integer)
          Closed
        }

        union Other {
          Coded(Code: String)
          Done
        }

        pure Seal(s: String): @Secret String {
          return s

          verify "seal" {
            ("x") == "x"
          }
        }

        contextual Now(): Instant
          using [Moment]
        {
          return Moment

          verify "default" {
            () == "2026-01-01T00:00:00Z"
          }
        }

        contextual Record(token: @Secret String, n: Integer): Integer
          using [Moment]
        {
          emit Audit.Stamped { At: Now(), Count: n, Code: token }
          return n

          verify "forms" {
            ("KEY5550002", 2, Moment: "2026-02-01T10:00:00Z") == 2 emits [Audit.Stamped { At: Now(), Count: 2, Code: "KEY5550002" }]
            ("KEY5550003", 2, Moment: "2026-02-01T10:00:00Z") > 1 emits [Audit.Stamped { At: Now(), Count: 2, Code: "KEY5550003" }]
            ("KEY5550004", 2, Moment: "2026-02-01T10:00:00Z") != 3 emits [Audit.Stamped { At: Now(), Count: 2, Code: "KEY5550004" }]
          }
        }

        pure Issue(token: @Secret String, n: Integer): Receipt {
          let code = token
          emit Audit.Coded(code)
          emit Audit.Closed
          return Receipt { N: n }

          verify "pattern" {
            ("KEY5550005", 2) is { N: 2 } emits [Audit.Coded("KEY5550005"), Audit.Closed]
          }
        }

        pure Relay(token: @Secret String, n: Integer): Receipt {
          return Issue(token, n)

          verify "through a call" {
            ("KEY5550006", 2) is { N: 2 } emits [Audit.Coded("KEY5550006"), Audit.Closed]
          }
        }

        pure Plain(code: String, n: Integer): Integer {
          emit Audit.Coded(code)
          return n

          verify "protected argument" {
            (Seal("KEY5550001"), 2) == 2 emits [Audit.Coded("KEY5550001")]
          }

          verify "public" {
            ("PUB5550007", 2) == 2 emits [Audit.Coded("PUB5550007")]
            ("PUB5550013", 2) == 2 emits [Audit.Retried { Code: "PUB5550013", Count: 2 }]
          }
        }

        contextual Wrong(token: @Secret String, n: Integer): Integer
          using [Moment]
        {
          emit Audit.Stamped { At: Now(), Count: n, Code: token }
          return n

          verify "wrong code" {
            ("KEY5550008", 2, Moment: "2026-02-01T10:00:00Z") == 2 emits [Audit.Stamped { At: Now(), Count: 2, Code: "KEY5550009" }]
            ("KEY5550011", 2, Moment: "2026-02-01T10:00:00Z") == 2 emits [Audit.Retried { Code: "KEY5550011", Count: 2 }]
            ("KEY5550012", 2, Moment: "2026-02-01T10:00:00Z") == 2 emits [Audit.Stamped { At: Now(), Count: 2, Code: "KEY5550012" }, Audit.Retried { Code: "KEY5550012", Count: 2 }]
          }
        }

        pure Vault(): @Secret String {
          return "KEY5550010"

          verify "vault" {
            () == "KEY5550010"
          }
        }

        pure Stamp(n: Integer): Integer {
          emit Audit.Coded(Vault())
          return n

          verify "stamp" {
            (2) == 2 emits [Audit.Coded("KEY5550010")]
          }
        }

        pure Forward(n: Integer): Integer {
          return Stamp(n)

          verify "a protected value the called function reads itself" {
            (2) == 2 emits [Audit.Coded("KEY5550010")]
          }
        }

        pure Collide(token: @Secret String, pub: String): Integer {
          emit Other.Coded(pub)
          emit Audit.Retried { Code: token, Count: 1 }
          return 1

          verify "a case another union emits" {
            ("KEY5550014", "PUB5550015") == 1 emits [Other.Coded("PUB5550015"), Audit.Coded("KEY5550014"), Other.Done]
          }
        }

        pure Itemized(token: @Secret String, n: Integer): Integer {
          emit Audit.Retried { Code: token, Count: n }
          return n

          verify "items" {
            ("KEY5550016", 2) == 2 emits [Audit.Retried { Count: > 1, Code: != "KEY5550017" }]
            ("KEY5550018", 2) == 2 emits [Audit.Retried { Count: 2, Code.Length: 10 }]
          }
        }
        """;

    private static readonly string[] Protected =
        ["KEY5550002", "KEY5550003", "KEY5550004", "KEY5550005", "KEY5550006", "KEY5550008", "KEY5550009", "KEY5550010", "KEY5550011", "KEY5550012", "KEY5550014", "KEY5550016", "KEY5550017", "KEY5550018"];

    public DocsEventPayloadRedactionTests()
    {
        CliCommandHarness.MakeRoot(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{ "docs": { "formats": ["markdown", "json", "html"] } }""");
        File.WriteAllText(Path.Combine(_root, "Probe.trulic"), Source);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void AnExpectedEvent_HidesEachFieldAProtectedValueFills_InEveryFormat()
    {
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.Equal(1, exit);
        Assert.Contains("FAIL Probe.trulic(92,5) Wrong \"wrong code\" row 1 ([redacted])\n", output.ReplaceLineEndings("\n"), StringComparison.Ordinal);

        var generated = Path.Combine(_root, "docs", "generated");
        var markdown = File.ReadAllText(Path.Combine(generated, "Probe.Events.md")).ReplaceLineEndings("\n");
        var html = File.ReadAllText(Path.Combine(generated, "index.html"));
        var json = File.ReadAllText(Path.Combine(generated, "docs.json"));

        const string Moment = "Moment: \"2026-02-01T10:00:00Z\"";
        Assert.Equal(
            [
                $"`([redacted], 2, {Moment})` == 2 emits [Audit.Stamped {{ At: Now(), Count: 2, Code: [redacted] }}] _[verified]_",
                $"`([redacted], 2, {Moment})` > 1 emits [Audit.Stamped {{ At: Now(), Count: 2, Code: [redacted] }}] _[verified]_",
                $"`([redacted], 2, {Moment})` != 3 emits [Audit.Stamped {{ At: Now(), Count: 2, Code: [redacted] }}] _[verified]_",
                "`([redacted], 2)` is { N: 2 } emits [Audit.Coded([redacted]), Audit.Closed] _[verified]_",
                "`([redacted], 2)` is { N: 2 } emits [Audit.Coded([redacted]), Audit.Closed] _[verified]_",
                "`(Seal(\"KEY5550001\"), 2)` == 2 emits [Audit.Coded([redacted])] — inferred: `Seal(\"KEY5550001\"): String` _[verified]_",
                "`(\"PUB5550007\", 2)` == 2 emits [Audit.Coded(\"PUB5550007\")] _[verified]_",
                "`(\"PUB5550013\", 2)` == 2 emits [Audit.Retried { Code: \"PUB5550013\", Count: 2 }] _[failed]_",
                $"`([redacted], 2, {Moment})` == 2 emits [Audit.Stamped {{ At: Now(), Count: 2, Code: [redacted] }}] _[failed]_",
                $"`([redacted], 2, {Moment})` == 2 emits [Audit.Retried {{ Code: [redacted], Count: [redacted] }}] _[failed]_",
                $"`([redacted], 2, {Moment})` == 2 emits [Audit.Stamped {{ At: Now(), Count: 2, Code: [redacted] }}, Audit.Retried {{ Code: [redacted], Count: [redacted] }}] _[failed]_",
                "`2` == 2 emits [Audit.Coded([redacted])] _[verified]_",
                "`2` == 2 emits [Audit.Coded([redacted])] _[verified]_",
                "`([redacted], \"PUB5550015\")` == 1 emits [Other.Coded(\"PUB5550015\"), Audit.Coded([redacted]), Other.Done] _[failed]_",
                "`([redacted], 2)` == 2 emits [Audit.Retried { Count: > 1, Code: [redacted] }] _[verified]_",
                "`([redacted], 2)` == 2 emits [Audit.Retried { Count: 2, Code.Length: [redacted] }] _[verified]_",
            ],
            markdown.Split('\n')
                .Where(line => line.StartsWith("  - ", StringComparison.Ordinal) && line.Contains(" emits [", StringComparison.Ordinal))
                .Select(line => Regex.Replace(line.Substring(4, line.LastIndexOf(" — ", StringComparison.Ordinal) - 4), "^<a id=\"[^\"]+\"></a>", "")));

        // The paths a row checks stay, so a reader still learns that the hidden field is compared.
        var record = JsonNode.Parse(json)!["modules"]![0]!["functions"]!.AsArray()
            .Single(f => f!["name"]!.GetValue<string>() == "Record")!;
        Assert.Equal(
            ["result", "events", "events[0].At", "events[0].Count", "events[0].Code"],
            record["verifications"]![0]!["assertions"]![0]!["checks"]!.AsArray().Select(c => c!["path"]!.GetValue<string>()));
        var itemized = JsonNode.Parse(json)!["modules"]![0]!["functions"]!.AsArray()
            .Single(f => f!["name"]!.GetValue<string>() == "Itemized")!;
        Assert.Equal(
            ["result", "events", "events[0].Count", "events[0].Code", "|", "result", "events", "events[0].Count", "events[0].Code.Length", "|"],
            itemized["verifications"]![0]!["assertions"]!.AsArray()
                .SelectMany(a => a!["checks"]!.AsArray().Select(c => c!["path"]!.GetValue<string>()).Append("|")));

        foreach (var (name, text) in new[] { ("markdown", markdown), ("html", html), ("docs.json", json) })
        {
            foreach (var value in Protected)
                Assert.False(text.Contains(value, StringComparison.Ordinal), $"{name} shows {value}");
            Assert.True(text.Contains("PUB5550007", StringComparison.Ordinal), $"{name} hides the public code");
            Assert.True(text.Contains("PUB5550013", StringComparison.Ordinal), $"{name} hides the public code of a case no emit produced");
        }
    }
}
