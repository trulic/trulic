using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// A caller quote on a function's page shows the caller's row as the
/// caller's own page shows it (ADR-0017, #406, #1392): when the caller's
/// return carries <c>@Secret</c> or another <c>blocks</c> tag, the row's
/// expected result reads <c>[redacted]</c> in the quote too, through both
/// routes a quote takes (an outcome only a caller's row takes, and a
/// straight-line private helper) and in every successful expectation form.
/// A rejection is not a returned value and stays shown; an <c>@PII</c> or
/// untagged return stays shown.
/// </summary>
[Collection("CliConsole")]
public sealed class DocsCallerQuoteRedactionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-caller-quotes-" + Guid.NewGuid().ToString("N"));

    // Each protected value is a number no other text of the output holds.
    private const string Source = """
        module Probe.Quotes

        tag Secret propagates blocks [Logging]
        tag Vault propagates blocks [Docs]
        tag PII propagates

        error GateError {
          TooBig(Code: Integer)
        }

        shape Card {
          N: Integer
          M: Integer
        }

        private pure Step(n: Integer): Integer {
          return n + 1
        }

        pure Token(n: Integer): @Secret Integer
          verify "token" {
            (1) == 7919002
            (2) is 7919003
            (3) is not 4
          }
        {
          return Step(n) + 7919000
        }

        pure Clamp(n: Integer): Integer
          verify "clamp" {
            (50) == 50
          }
        {
          if (n > 100) {
            return 100
          }
          return n
        }

        private pure Guard(n: Integer): Integer
          rejects GateError
          check n <= 1000 rejects GateError.TooBig(4242)
        {
          return n
        }

        pure Vaulted(n: Integer): @Vault Integer
          rejects GateError
          verify "vaulted" {
            (500) == 555100
            (1000) == 555100
            (9000) rejects GateError.TooBig(4242)
          }
        {
          return Clamp(Guard(n)) + 555000
        }

        private pure Pad(n: Integer): Integer {
          return n + 4
        }

        pure Sealed(n: Integer): @Secret Card
          verify "sealed" {
            (1) is { N: 6006005, M: > 6006000 }
          }
        {
          return Card { N: Pad(n) + 6006000, M: 6006007 }
        }

        private pure Bump(n: Integer): Integer {
          return n + 2
        }

        pure Mailed(n: Integer): @PII Integer
          verify "mailed" {
            (1) == 777003
          }
        {
          return Bump(n) + 777000
        }

        private pure Nudge(n: Integer): Integer {
          return n + 3
        }

        pure Plain(n: Integer): Integer
          verify "plain" {
            (1) == 333004
          }
        {
          return Nudge(n) + 333000
        }
        """;

    private static readonly string[] Protected = ["7919002", "7919003", "555100", "6006005", "6006000"];

    /// <summary>Each quote on each credited function's page, in page order.</summary>
    private static readonly (string Function, string[] Quotes)[] Expected =
    [
        ("Step", [
            "Step(1) → 2 (via Token \"token\": (1) == [redacted])",
            "Step(2) → 3 (via Token \"token\": (2) is [redacted])",
            "Step(3) → 4 (via Token \"token\": (3) is not [redacted])",
        ]),
        ("Clamp", [
            "Clamp(500) → 100 (via Vaulted \"vaulted\": (500) == [redacted])",
            "Clamp(1000) → 100 (via Vaulted \"vaulted\": (1000) == [redacted])",
        ]),
        ("Guard", [
            "Guard(500) → 500 (via Vaulted \"vaulted\": (500) == [redacted])",
            "Guard(1000) → 1000 (via Vaulted \"vaulted\": (1000) == [redacted])",
            "Guard(9000) → rejects GateError.TooBig(4242) (via Vaulted \"vaulted\": (9000) rejects GateError.TooBig(4242))",
        ]),
        ("Pad", ["Pad(1) → 5 (via Sealed \"sealed\": (1) is { N: [redacted], [redacted] })"]),
        ("Bump", ["Bump(1) → 3 (via Mailed \"mailed\": (1) == 777003)"]),
        ("Nudge", ["Nudge(1) → 4 (via Plain \"plain\": (1) == 333004)"]),
    ];

    public DocsCallerQuoteRedactionTests()
    {
        CliCommandHarness.MakeRoot(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{ "docs": { "formats": ["markdown", "json", "html"] } }""");
        File.WriteAllText(Path.Combine(_root, "Probe.trulic"), Source);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void ACallerQuote_RedactsATaggedReturnsExpectedResult_InEveryFormat()
    {
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--update-baseline");
        Assert.True(exit == 0, output);
        var generated = Path.Combine(_root, "docs", "generated");
        var markdown = File.ReadAllText(Path.Combine(generated, "Probe.Quotes.md")).ReplaceLineEndings("\n");
        var html = File.ReadAllText(Path.Combine(generated, "index.html"));
        var json = File.ReadAllText(Path.Combine(generated, "docs.json"));

        // The quotes, whole, in docs.json and on the page.
        var functions = JsonNode.Parse(json)!["modules"]![0]!["functions"]!.AsArray().Select(f => f!).ToList();
        foreach (var (function, quotes) in Expected)
        {
            var credited = functions.Single(f => f["name"]!.GetValue<string>() == function);
            Assert.Equal(quotes, credited["callers"]!["quotes"]!.AsArray().Select(q => q!.GetValue<string>()));
            foreach (var quote in quotes)
            {
                Assert.Equal(1, Count(markdown, "- `" + quote + "`\n"));
                Assert.Equal(1, Count(html, "<code>" + quote.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;") + "</code>"));
            }
        }
        Assert.Equal(Expected.Sum(e => e.Quotes.Length), functions.Sum(f => f["callers"]?["quotes"]?.AsArray().Count ?? 0));

        // The caller's own rows read the same, so the quote matches its page.
        foreach (var row in new[] { "`1` == [redacted]", "`2` is [redacted]", "`3` is not [redacted]", "`500` == [redacted]", "`1000` == [redacted]",
                     "`9000` rejects GateError.TooBig(4242)", "`1` is { N: [redacted], [redacted] }", "`1` == 777003", "`1` == 333004" })
            Assert.Single(Regex.Matches(markdown, "^  - (<a id=\"[^\"]+\"></a>)?" + Regex.Escape(row) + @" _\[verified\]_ — (returned a value|rejected|execution unknown)\n", RegexOptions.Multiline));

        foreach (var (name, text) in new[] { ("markdown", markdown), ("html", html), ("docs.json", json) })
            foreach (var value in Protected)
                Assert.False(text.Contains(value, StringComparison.Ordinal), $"{name} shows {value}");

        // The run's own record keeps the rows as written.
        Assert.DoesNotContain("[redacted]", File.ReadAllText(Path.Combine(_root, "mutation-baseline.json")), StringComparison.Ordinal);
    }

    private static int Count(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
