using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// A <c>match</c> over several inputs is a decision table in the guide (ADR-0081): its columns are the inputs as
/// written, field paths included, a rejecting row shows its <c>reject</c>, and each row names the verify rows that
/// took it. A row that reads a protected value stays hidden in every format.
/// </summary>
[Collection("CliConsole")]
public sealed class DocsDecisionTableTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-decision-table-" + Guid.NewGuid().ToString("N"));

    // 94731 is the protected zip code; no other text of the output holds it.
    private const string Source = """
        module Probe.Fees

        tag Secret redacts

        error ShippingError {
          UnsupportedZip
        }

        shape Order {
          Zip: String
          Total: Integer
        }

        shape SealedOrder {
          @Secret
          PostCode: String
          Total: Integer
        }

        pure Fee(order: Order): Integer
          rejects ShippingError
        {
          return match (order.Zip, order.Total) {
            ("00000", _) => reject ShippingError.UnsupportedZip
            (_, < -1) => 3
            (_, _) => 5
          }

          verify "rows" {
            (Order { Zip: "00000", Total: -5 }) rejects ShippingError.UnsupportedZip
            (Order { Zip: "10001", Total: -2 }) == 3
            (Order { Zip: "10001", Total: -1 }) == 5
          }
        }

        pure SealedFee(order: SealedOrder): Integer
          rejects ShippingError
        {
          return match (order.PostCode, order.Total) {
            ("94731", _) => reject ShippingError.UnsupportedZip
            (_, < -1) => 3
            (_, _) => 5
          }

          verify "rows" {
            (SealedOrder { PostCode: "94731", Total: -5 }) rejects ShippingError.UnsupportedZip
            (SealedOrder { PostCode: "10001", Total: -2 }) == 3
            (SealedOrder { PostCode: "10001", Total: -1 }) == 5
          }
        }

        pure Band(total: Integer): Integer
          rejects ShippingError
        {
          return match total {
            < -1 => reject ShippingError.UnsupportedZip
            _ => 5
          }

          verify "rows" {
            (-2) rejects ShippingError.UnsupportedZip
            (-1) == 5
          }
        }
        """;

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public DocsDecisionTableTests()
    {
        CliCommandHarness.MakeRoot(_root);
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{ "docs": { "formats": ["markdown", "json", "html"] } }""");
        File.WriteAllText(Path.Combine(_root, "Probe.trulic"), Source);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void AMatchOverSeveralInputs_IsATableOfItsFieldPaths_WithItsRejectionAndEvidence_InEveryFormat()
    {
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile", "--update-baseline");
        Assert.True(exit == 0, output);
        var generated = Path.Combine(_root, "docs", "generated");
        var markdown = File.ReadAllText(Path.Combine(generated, "Probe.Fees.md")).ReplaceLineEndings("\n");
        var html = File.ReadAllText(Path.Combine(generated, "index.html"));
        var json = File.ReadAllText(Path.Combine(generated, "docs.json"));

        Assert.Contains("""
            **Rule:** decision table

            | `order.Zip` | `order.Total` | result | shown by |
            |---|---|---|---|
            | `"00000"` | `_` | `reject ShippingError.UnsupportedZip` | ["rows", row 1](Probe.Fees.md#/functions/Fee/verify/1/row/1) |
            | `_` | `< -1` | `3` | ["rows", row 2](Probe.Fees.md#/functions/Fee/verify/1/row/2) |
            | `_` | `_` | `5` | ["rows", row 3](Probe.Fees.md#/functions/Fee/verify/1/row/3) |

            """, markdown, StringComparison.Ordinal);
        Assert.Contains("""
            | `order.PostCode` | `order.Total` | result | shown by |
            |---|---|---|---|
            | `[redacted]` | `_` | `reject ShippingError.UnsupportedZip` | ["rows", row 1](Probe.Fees.md#/functions/SealedFee/verify/1/row/1) |
            | `_` | `< -1` | `3` | ["rows", row 2](Probe.Fees.md#/functions/SealedFee/verify/1/row/2) |
            | `_` | `_` | `5` | ["rows", row 3](Probe.Fees.md#/functions/SealedFee/verify/1/row/3) |

            """, markdown, StringComparison.Ordinal);
        Assert.Contains("""
            **Rule:** cases of `total`

            | case | result | shown by |
            |---|---|---|
            | `< -1` | `reject ShippingError.UnsupportedZip` | ["rows", row 1](Probe.Fees.md#/functions/Band/verify/1/row/1) |
            | `_` | `5` | ["rows", row 2](Probe.Fees.md#/functions/Band/verify/1/row/2) |

            """, markdown, StringComparison.Ordinal);

        var functions = JsonNode.Parse(json)!["modules"]![0]!["functions"]!.AsArray().Select(f => f!).ToList();
        Assert.Equal(
            """{"kind":"table","columns":[{"kind":"shown","text":"order.Zip"},{"kind":"shown","text":"order.Total"}],"rows":[{"cells":[{"kind":"shown","text":"\"00000\""},{"kind":"shown","text":"_"}],"result":{"kind":"shown","text":"reject ShippingError.UnsupportedZip"},"outcome":{"owner":"Probe.Fees.Fee","line":23,"column":10,"kind":"Table","ordinal":0}},{"cells":[{"kind":"shown","text":"_"},{"kind":"shown","text":"< -1"}],"result":{"kind":"shown","text":"3"},"outcome":{"owner":"Probe.Fees.Fee","line":23,"column":10,"kind":"Table","ordinal":1}},{"cells":[{"kind":"shown","text":"_"},{"kind":"shown","text":"_"}],"result":{"kind":"shown","text":"5"},"outcome":{"owner":"Probe.Fees.Fee","line":23,"column":10,"kind":"Table","ordinal":2}}]}""",
            functions.Single(f => f["name"]!.GetValue<string>() == "Fee")["rule"]!.ToJsonString(Relaxed));
        Assert.Equal("""[{"kind":"redacted"},{"kind":"shown","text":"_"}]""",
            functions.Single(f => f["name"]!.GetValue<string>() == "SealedFee")["rule"]!["rows"]![0]!["cells"]!.ToJsonString(Relaxed));

        Assert.Contains("reject ShippingError.UnsupportedZip", html, StringComparison.Ordinal);
        foreach (var (name, text) in new[] { ("markdown", markdown), ("html", html), ("docs.json", json) })
        {
            Assert.False(text.Contains("94731", StringComparison.Ordinal), $"{name} shows the protected zip code");
            Assert.False(text.Contains("unsupported expr", StringComparison.Ordinal), $"{name} shows an unformatted result");
        }
    }
}
