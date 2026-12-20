using System.Text.RegularExpressions;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// An expected rejection shows each payload field that a protected value fills as <c>[redacted]</c> in every format,
/// on a passed row and on a failed row (#1966). The value can come from a <c>reject</c>, a <c>check … rejects</c> clause
/// or a called function that forwards its rejection, also through labels in another order. The case, the other fields,
/// a case with no payload, and a case of another error with the same name stay shown. A private helper's evidence hides
/// the same fields in the rejection the run observed and in the caller row it quotes, events included.
/// </summary>
[Collection("CliConsole")]
public sealed class DocsRejectionPayloadRedactionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-rejection-payloads-" + Guid.NewGuid().ToString("N"));

    // Each protected value is a code no other text of the output holds.
    private const string Source = """
        module Probe.Rejections

        tag Secret

        error Bad {
          Leak(Code: String)
          Pair(Code: String, N: Integer)
          Plain
        }

        error Other {
          Leak(Code: String)
        }

        union Audit {
          Coded(Code: String)
        }

        pure Check(token: @Secret String, n: Integer): Integer
          rejects Bad
          check n > 0 rejects Bad.Pair { Code: token, N: n }
        {
          if (token == "KEY6660001") {
            reject Bad.Leak(token)
          }
          if (token == "KEY6660002") {
            reject Bad.Pair { Code: token, N: n }
          }
          if (token == "KEY6660003") {
            reject Bad.Plain
          }
          return 1

          verify "rejects" {
            ("KEY6660001", 1) rejects Bad.Leak("KEY6660001")
            ("KEY6660002", 1) rejects Bad.Pair { Code: "KEY6660002", N: 1 }
            ("KEY6660004", 0) rejects Bad.Pair { Code: "KEY6660004", N: 0 }
            ("KEY6660003", 1) rejects Bad.Plain
            ("KEY6660005", 1) == 1
          }

          verify "wrong code" {
            ("KEY6660006", 0) rejects Bad.Pair { Code: "KEY6660007", N: 0 }
          }
        }

        pure Relay(token: @Secret String, n: Integer): Integer
          rejects Bad
        {
          return Check(token, n)

          verify "forwarded" {
            ("KEY6660008", 0) rejects Bad.Pair { Code: "KEY6660008", N: 0 }
            ("KEY6660009", 1) == 1
          }
        }

        pure Mixed(token: @Secret String, code: String): Integer
          rejects Bad.Leak | Other.Leak
        {
          if (code == "PUB6660001") {
            reject Other.Leak(code)
          }
          if (code == "x") {
            reject Bad.Leak(token)
          }
          return 1

          verify "same case name" {
            ("KEY6660010", "PUB6660001") rejects Other.Leak("PUB6660001")
            ("KEY6660011", "x") rejects Bad.Leak("KEY6660011")
            ("KEY6660012", "y") == 1
          }
        }

        error Block {
          Refused(Reference: String, Region: String)
        }

        private pure Gate(region: String, reference: @Secret String, open: Boolean): Integer
          rejects Block.Refused
          check open rejects Block.Refused { Reference: reference, Region: region }
        {
          return 1
        }

        pure Submit(reference: @Secret String, region: String, open: Boolean): Integer
          rejects Block.Refused
        {
          emit Audit.Coded(reference)
          return Gate(reference: reference, open: open, region: region)

          verify "decision" {
            (region: "PUB6660002", open: false, reference: "KEY6660013") rejects Block.Refused { Reference: "KEY6660013", Region: "PUB6660002" }
            (region: "PUB6660002", open: true, reference: "KEY6660014") == 1 emits [Audit.Coded("KEY6660014")]
          }
        }

        pure Open(code: String): Integer
          rejects Bad.Leak
        {
          if (code != "ok") {
            reject Bad.Leak(code)
          }
          return 1

          verify "public" {
            ("PUB6660003") rejects Bad.Leak("PUB6660003")
            ("ok") == 1
          }
        }
        """;

    private static readonly string[] Protected =
    [
        "KEY6660001", "KEY6660002", "KEY6660004", "KEY6660006", "KEY6660007", "KEY6660008", "KEY6660011", "KEY6660013",
        "KEY6660014",
    ];

    public DocsRejectionPayloadRedactionTests()
    {
        CliCommandHarness.MakeRoot(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{ "docs": { "formats": ["markdown", "json", "html"] } }""");
        File.WriteAllText(Path.Combine(_root, "Probe.trulic"), Source);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void AnExpectedRejection_HidesEachFieldAProtectedValueFills_InEveryFormat()
    {
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.Equal(1, exit);
        Assert.Contains("FAIL Probe.trulic(43,5) Check \"wrong code\" row 1 ([redacted])\n", output.ReplaceLineEndings("\n"), StringComparison.Ordinal);

        var generated = Path.Combine(_root, "docs", "generated");
        var markdown = File.ReadAllText(Path.Combine(generated, "Probe.Rejections.md")).ReplaceLineEndings("\n");
        var html = File.ReadAllText(Path.Combine(generated, "index.html"));
        var json = File.ReadAllText(Path.Combine(generated, "docs.json"));

        static string Row(string line) =>
            Regex.Replace(line.Substring(4, line.LastIndexOf(" — ", StringComparison.Ordinal) - 4), "^<a id=\"[^\"]+\"></a>", "");
        Assert.Equal(
            [
                "`([redacted], 1)` rejects Bad.Leak([redacted]) _[verified]_",
                "`([redacted], 1)` rejects Bad.Pair { Code: [redacted], N: 1 } _[verified]_",
                "`([redacted], 0)` rejects Bad.Pair { Code: [redacted], N: 0 } _[verified]_",
                "`([redacted], 1)` rejects Bad.Plain _[verified]_",
                "`([redacted], 0)` rejects Bad.Pair { Code: [redacted], N: 0 } _[failed]_",
                "`([redacted], 0)` rejects Bad.Pair { Code: [redacted], N: 0 } _[verified]_",
                "`([redacted], \"PUB6660001\")` rejects Other.Leak(\"PUB6660001\") _[verified]_",
                "`([redacted], \"x\")` rejects Bad.Leak([redacted]) _[verified]_",
                "`(region: \"PUB6660002\", open: false, reference: [redacted])` rejects Block.Refused { Reference: [redacted], Region: \"PUB6660002\" } _[verified]_",
                "`\"PUB6660003\"` rejects Bad.Leak(\"PUB6660003\") _[verified]_",
            ],
            markdown.Split('\n')
                .Where(line => line.StartsWith("  - ", StringComparison.Ordinal) && line.Contains("` rejects ", StringComparison.Ordinal))
                .Select(Row));

        // The private helper's evidence: the rejection the run observed, and each caller row it quotes.
        Assert.Equal(
            [
                "- `Gate(PUB6660002, [redacted], False) → rejects Block.Refused { Reference: [redacted], Region: \"PUB6660002\" } "
                    + "(via Submit \"decision\": (region: \"PUB6660002\", open: false, reference: [redacted]) "
                    + "rejects Block.Refused { Reference: [redacted], Region: \"PUB6660002\" })`",
                "- `Gate(PUB6660002, [redacted], True) → 1 "
                    + "(via Submit \"decision\": (region: \"PUB6660002\", open: true, reference: [redacted]) == 1 emits [Audit.Coded([redacted])])`",
            ],
            markdown.Split('\n').Where(line => line.StartsWith("- `Gate(", StringComparison.Ordinal)));

        foreach (var (name, text) in new[] { ("markdown", markdown), ("html", html), ("docs.json", json) })
        {
            foreach (var value in Protected)
                Assert.False(text.Contains(value, StringComparison.Ordinal), $"{name} shows {value}");
            foreach (var value in new[] { "PUB6660001", "PUB6660002", "PUB6660003" })
                Assert.True(text.Contains(value, StringComparison.Ordinal), $"{name} hides the public {value}");
        }
    }
}
