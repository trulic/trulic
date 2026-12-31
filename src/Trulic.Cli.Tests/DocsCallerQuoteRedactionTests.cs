using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// A caller quote on a function's page shows the caller's row as the
/// caller's own page shows it (ADR-0017, #406, #1392): when the caller's
/// return carries <c>@Secret</c> or another tag with <c>redacts</c>, the row's
/// expected result reads <c>[redacted]</c> in the quote too, through both
/// routes a quote takes (an outcome only a caller's row takes, and a
/// straight-line private helper) and in every successful expectation form.
/// A rejection is not a returned value and stays shown; an <c>@PII</c> or
/// untagged return stays shown.
/// </summary>
public sealed class DocsCallerQuoteRedactionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-caller-quotes-" + Guid.NewGuid().ToString("N"));

    // Each protected value is a number no other text of the output holds.
    private const string Source = """
        module Probe.Quotes

        tag Secret propagates redacts
        tag Vault propagates redacts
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
        {
          return Step(n) + 7919000

          verify "token" {
            (1) == 7919002
            (2) == 7919003
            (3) != 4
          }
        }

        pure Clamp(n: Integer): Integer
        {
          if (n > 100) {
            return 100
          }
          return n

          verify "clamp" {
            (50) == 50
          }
        }

        private pure Guard(n: Integer): Integer
          rejects GateError
          check n <= 1000 rejects GateError.TooBig(4242)
        {
          return n
        }

        pure Vaulted(n: Integer): @Vault Integer
          rejects GateError
        {
          return Clamp(Guard(n)) + 555000

          verify "vaulted" {
            (500) == 555100
            (1000) == 555100
            (9000) rejects GateError.TooBig(4242)
          }
        }

        private pure Pad(n: Integer): Integer {
          return n + 4
        }

        pure Sealed(n: Integer): @Secret Card
        {
          return Card { N: Pad(n) + 6006000, M: 6006007 }

          verify "sealed" {
            (1) is { N: 6006005, M: > 6006000 }
          }
        }

        private pure Bump(n: Integer): Integer {
          return n + 2
        }

        pure Mailed(n: Integer): @PII Integer
        {
          return Bump(n) + 777000

          verify "mailed" {
            (1) == 777003
          }
        }

        private pure Nudge(n: Integer): Integer {
          return n + 3
        }

        pure Plain(n: Integer): Integer
        {
          return Nudge(n) + 333000

          verify "plain" {
            (1) == 333004
          }
        }
        """;

    private static readonly string[] Protected = ["7919002", "7919003", "555100", "6006005", "6006000"];

    /// <summary>Each quote on each credited function's page, in page order.</summary>
    private static readonly (string Function, string[] Quotes)[] Expected =
    [
        ("Step", [
            "Step(1) → 2 (via Token \"token\": (1) == [redacted])",
            "Step(2) → 3 (via Token \"token\": (2) == [redacted])",
            "Step(3) → 4 (via Token \"token\": (3) != [redacted])",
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

    [Theory]
    [InlineData("Code", "KEY5550001", "[redacted]", "[redacted]")]
    [InlineData("Note", "OPEN555", "OPEN555", "\"OPEN555\"")]
    public void HandledRejection_ProtectsTheBoundFieldInResultsAndNewRejections(
        string field, string expected, string observed, string shown)
    {
        File.WriteAllText(Path.Combine(_root, "Probe.trulic"), $$"""
            module Probe.Quotes
            tag Secret redacts
            @Secret
            const Key: String = "KEY5550001"

            error Fault { Pair(Code: String, Note: String) }
            error Refusal { Wrap(Code: String, Note: String) }

            private pure Check(n: Integer): Integer
              rejects Fault
              check n > 0 rejects Fault.Pair { Code: Key, Note: "OPEN555" }
            {
              return 1
            }

            private pure Pass(value: String): String { return value }

            pure Read(n: Integer): String
            {
              return match Check(n) {
                Pair pair => Pass(pair.{{field}})
                _ => "ok"
              }

              verify "read" {
                (0) == "{{expected}}"
                (1) == "ok"
              }
            }

            pure Relay(n: Integer): Integer
              rejects Refusal
            {
              return match Check(n) {
                Pair { Note: note, Code: c } => reject Refusal.Wrap { Code: c, Note: note }
                v => v
              }

              verify "relay" {
                (0) rejects Refusal.Wrap { Code: "KEY5550002", Note: "OPEN555" }
                (-1) == 1
                (1) == 1
              }
            }
            """);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--verbose",
            "--report", "junit=cases.xml", "--report", "trx=cases.trx");
        Assert.Equal(1, exit);
        var docs = Path.Combine(_root, "docs", "generated");
        var markdown = File.ReadAllText(Path.Combine(docs, "Probe.Quotes.md"));
        Assert.Equal([
            $$"""- `Check(0) → rejects Fault.Pair { Code: [redacted], Note: "OPEN555" } (via Read "read": (0) == {{shown}})`""",
            """- `Check(0) → rejects Fault.Pair { Code: [redacted], Note: "OPEN555" } (via Relay "relay": (0) rejects Refusal.Wrap { Code: [redacted], Note: "OPEN555" })`""",
        ], markdown.ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith("- `Check(0)", StringComparison.Ordinal)));
        Assert.Equal([
            "  FAIL Probe.trulic(40,5) Relay \"relay\" row 1 ([redacted])",
            "  FAIL Probe.trulic(41,5) Relay \"relay\" row 2 ([redacted])",
        ], output.ReplaceLineEndings("\n").Split('\n').Where(line => line.Contains("FAIL ", StringComparison.Ordinal)));
        Assert.Equal([$$"""- `Pass({{observed}}) → {{observed}} (via Read "read": (0) == {{shown}})`"""],
            markdown.ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith("- `Pass(", StringComparison.Ordinal)));
        foreach (var text in new[] { output, markdown, File.ReadAllText(Path.Combine(docs, "docs.json")),
            File.ReadAllText(Path.Combine(docs, "index.html")), File.ReadAllText(Path.Combine(_root, "cases.xml")),
            File.ReadAllText(Path.Combine(_root, "cases.trx")) })
            Assert.DoesNotContain("KEY555", text, StringComparison.Ordinal);
    }

    /// <summary>A trait can give a protected value under another name, such as <c>Id</c>. A quote hides the value, and a
    /// public field with that name stays visible in a quote and in a failed row.</summary>
    [Fact]
    public void ARenamedTraitField_HidesItsValue_AndNoFieldWithItsName()
    {
        File.WriteAllText(Path.Combine(_root, "Probe.trulic"), """
            module Probe.Quotes
            tag Secret redacts

            trait Identified { Id: Integer }
            shape Pass : Identified {
              @Secret Serial: Integer
              implement Identified { Id = Serial }
            }
            shape Line { Id: Integer }

            private pure Step(n: Integer): Integer { return n + 1 }

            pure OfPass(pass: Identified): Integer {
              return Step(pass.Id)
              verify "pass" { (Pass { Serial: 5550001 }) == 5550002 }
            }
            pure OfPattern(pass: Identified): Integer {
              return match pass { { Id: k } => Step(k) }
              verify "pattern" { (Pass { Serial: 5550003 }) == 5550004 }
            }
            pure OfLine(line: Line): Integer {
              return Step(line.Id)
              verify "line" { (Line { Id: 101 }) == 102 }
            }
            pure OfLinePattern(line: Line): Integer {
              return match line { { Id: k } => Step(k) }
              verify "line pattern" { (Line { Id: 105 }) == 106 }
            }
            pure Failing(n: Integer): Line {
              return Line { Id: n }
              verify "wrong" { (103) == Line { Id: 104 } }
            }
            """);

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--no-explore", "--report", "junit=cases.xml");
        Assert.Equal(1, exit);
        var docs = Path.Combine(_root, "docs", "generated");
        var markdown = File.ReadAllText(Path.Combine(docs, "Probe.Quotes.md")).ReplaceLineEndings("\n");
        Assert.Equal([
            "- `Step([redacted]) → [redacted] (via OfPass \"pass\": (Pass { Serial: [redacted] }) == [redacted])`",
            "- `Step([redacted]) → [redacted] (via OfPattern \"pattern\": (Pass { Serial: [redacted] }) == [redacted])`",
            "- `Step(101) → 102 (via OfLine \"line\": (Line { Id: 101 }) == 102)`",
            "- `Step(105) → 106 (via OfLinePattern \"line pattern\": (Line { Id: 105 }) == 106)`",
        ], markdown.Split('\n').Where(line => line.StartsWith("- `Step(", StringComparison.Ordinal)));
        Assert.Contains("expected Line { Id = 104 }", output, StringComparison.Ordinal);
        Assert.Contains("Actual:   Line { Id = 103 }", File.ReadAllText(Path.Combine(_root, "cases.xml")), StringComparison.Ordinal);
        foreach (var text in new[] { output, markdown, File.ReadAllText(Path.Combine(docs, "docs.json")),
            File.ReadAllText(Path.Combine(docs, "index.html")), File.ReadAllText(Path.Combine(_root, "cases.xml")) })
            Assert.DoesNotContain("55500", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ACallerQuote_RedactsATaggedReturnsExpectedResult_InEveryFormat()
    {
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--no-explore", "--update-baseline");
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
        foreach (var row in new[] { "`1` == [redacted]", "`2` == [redacted]", "`3` != [redacted]", "`500` == [redacted]", "`1000` == [redacted]",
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
