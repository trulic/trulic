using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// The docs of facts and read models (#744, PR 4). A block that handles a
/// union says so, "Built from `OrderEvent`"; a fact arrow is an edge of the
/// diagram, labelled with its variant; a whole-record block has no diagram
/// and no "Commands by state" table, and its rows render as any block's do.
/// </summary>
public class TransitionFactsDocsTests
{
    private const string Source = """
        module Test.Docs

        union OrderEvent {
          Submitted
          PaymentCaptured(Amount: Integer)
        }

        shape Dashboard {
          OrdersSubmitted: Integer
          TotalPaid: Integer

          transitions {
            init { OrdersSubmitted: 0, TotalPaid: 0 }
            handles OrderEvent {
              Submitted: _ => with { OrdersSubmitted: OrdersSubmitted + 1 }
              PaymentCaptured(evt): _ => with { TotalPaid: TotalPaid + evt.Amount }
            }

            verify "a day of orders" {
              [OrderEvent.Submitted, OrderEvent.PaymentCaptured(5)] is { OrdersSubmitted: 1, TotalPaid: 5 }
            }
          }
        }

        union LockResult {
          Locked
          LockFailed
        }

        union Booking {
          AwaitingLock
          Locked
          Failed

          transitions {
            init AwaitingLock
            Cancel: [AwaitingLock, Locked] => Failed
            handles LockResult {
              Locked: AwaitingLock => Locked
              Locked: _ => unchanged
              LockFailed: AwaitingLock => Failed
              LockFailed: _ => unchanged
            }

            verify "locks" {
              [LockResult.Locked] == Locked
              [LockResult.LockFailed] == Failed
            }
          }
        }
        """;

    private static string Markdown()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(Source)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        return DocumentationMarkdownEmitter.Emit(analysis.Modules[0], config: null, externTaint: null, out _);
    }

    /// <summary>A declaration's section: its heading, up to the next one.</summary>
    private static string Section(string md, string heading)
    {
        var start = md.IndexOf(heading, StringComparison.Ordinal);
        Assert.True(start >= 0, heading);
        var after = start + heading.Length;
        var ends = new[] { md.IndexOf("\n### ", after, StringComparison.Ordinal), md.IndexOf("\n## ", after, StringComparison.Ordinal) }
            .Where(at => at >= 0).ToList();
        return md[start..(ends.Count == 0 ? md.Length : ends.Min())];
    }

    [Fact]
    public void AReadModel_IsBuiltFromItsUnion_WithNoDiagramOrMatrix_AndItsRows()
    {
        var dashboard = Section(Markdown(), "### `Dashboard`");

        Assert.Contains("**Built from:** `OrderEvent`", dashboard, StringComparison.Ordinal);
        Assert.DoesNotContain("```mermaid", dashboard, StringComparison.Ordinal);
        Assert.DoesNotContain("Commands by state", dashboard, StringComparison.Ordinal);
        Assert.Contains("a day of orders", dashboard, StringComparison.Ordinal);
    }

    /// <summary>
    /// A read model's page shows what it folds: the record its <c>init</c>
    /// seeds and each fact's arrow, as a projection's page showed its
    /// <c>init</c> and its handlers.
    /// </summary>
    [Fact]
    public void AReadModel_ListsItsInitRecordAndItsFacts()
    {
        var dashboard = Section(Markdown(), "### `Dashboard`");

        Assert.Contains("**Initial record:** `OrdersSubmitted: 0`, `TotalPaid: 0`\n", dashboard, StringComparison.Ordinal);
        Assert.Contains(
            "| Fact | Arrow |\n"
            + "|------|-------|\n"
            + "| `Submitted` | `_ => with { OrdersSubmitted: OrdersSubmitted + 1 }` |\n"
            + "| `PaymentCaptured(evt)` | `_ => with { TotalPaid: TotalPaid + evt.Amount }` |\n",
            dashboard, StringComparison.Ordinal);
    }

    /// <summary>A union's facts list each arrow, from its sources to its
    /// target or <c>unchanged</c>.</summary>
    [Fact]
    public void AUnionsFacts_AreListedArrowByArrow()
    {
        var booking = Section(Markdown(), "### `Booking`");

        Assert.Contains(
            "| `Locked` | `AwaitingLock => Locked` |\n"
            + "| `Locked` | `_ => unchanged` |\n"
            + "| `LockFailed` | `AwaitingLock => Failed` |\n"
            + "| `LockFailed` | `_ => unchanged` |\n",
            booking, StringComparison.Ordinal);
        Assert.DoesNotContain("**Initial record:**", booking, StringComparison.Ordinal);
    }

    [Fact]
    public void AUnionsFacts_AreEdgesOfItsDiagram_LabelledWithTheirVariant()
    {
        var booking = Section(Markdown(), "### `Booking`");

        Assert.Contains("**Built from:** `LockResult`", booking, StringComparison.Ordinal);
        var diagram = booking[booking.IndexOf("```mermaid", StringComparison.Ordinal)..];
        diagram = diagram[..diagram.IndexOf("```\n", 10, StringComparison.Ordinal)];
        Assert.Contains("AwaitingLock -->|\"Locked\"| Locked", diagram, StringComparison.Ordinal);
        Assert.Contains("AwaitingLock -->|\"LockFailed\"| Failed", diagram, StringComparison.Ordinal);
        Assert.Contains("AwaitingLock -->|\"Cancel\"| Failed", diagram, StringComparison.Ordinal);
    }

    /// <summary>
    /// A fact's arrow that an earlier unguarded arrow takes first (TRULIC2049)
    /// is no arm of <c>Apply</c>, so the docs draw no edge for it and list
    /// only the sources it is taken from.
    /// </summary>
    [Fact]
    public void AFactArrowNeverTaken_IsNotDrawn_NorListed_NorAnEdgeInDocsJson()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(Analysis.TransitionHandlesTests.ShadowedLamp)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var lamp = Section(
            DocumentationMarkdownEmitter.Emit(analysis.Modules[0], config: null, externTaint: null, out _), "### `LampState`");

        var diagram = lamp[lamp.IndexOf("```mermaid", StringComparison.Ordinal)..];
        diagram = diagram[..diagram.IndexOf("```\n", 10, StringComparison.Ordinal)];
        Assert.DoesNotContain("Lit -->|\"Surge\"| Dim", diagram, StringComparison.Ordinal);
        Assert.DoesNotContain("Dim -->|\"Restored\"| Broken", diagram, StringComparison.Ordinal);
        Assert.DoesNotContain("-->|\"Restored\"| Lit", diagram.Replace("Dim -->|\"Restored\"| Lit", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("Lit -->|\"Surge\"| Broken", diagram, StringComparison.Ordinal);
        Assert.Contains("Dim -->|\"Restored\"| Lit", diagram, StringComparison.Ordinal);
        Assert.Contains("Broken -->|\"Restored\"| Broken", diagram, StringComparison.Ordinal);

        Assert.Contains(
            "| Fact | Arrow |\n"
            + "|------|-------|\n"
            + "| `Surge` | `_ => Broken` |\n"
            + "| `Restored` | `Dim => Lit` |\n"
            + "| `Restored` | `Broken => Broken` |\n"
            + "| `Restored` | `_ => unchanged` |\n\n",
            lamp, StringComparison.Ordinal);

        using var json = JsonDocument.Parse(DocumentationJsonEmitter.Emit(analysis.Modules, analysis));
        var union = json.RootElement.GetProperty("modules")[0].GetProperty("unions").EnumerateArray()
            .Single(u => u.GetProperty("name").GetString() == "LampState");
        var edges = union.GetProperty("transitionGraph").GetProperty("transitions").EnumerateArray()
            .Select(e => $"{e.GetProperty("from").GetString()} {e.GetProperty("name").GetString()} {e.GetProperty("to").GetString()}")
            .ToList();
        Assert.DoesNotContain("Lit Surge Dim", edges);
        Assert.DoesNotContain("Dim Restored Broken", edges);
        Assert.DoesNotContain("Broken Restored Lit", edges);
        Assert.DoesNotContain("Lit Restored Lit", edges);
        Assert.Contains("Lit Surge Broken", edges);
        Assert.Contains("Broken Restored Broken", edges);
    }

    [Fact]
    public void DocsJson_NamesTheUnionsABlockHandles()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(Source)]);
        using var json = JsonDocument.Parse(DocumentationJsonEmitter.Emit(analysis.Modules, analysis));

        var shape = json.RootElement.GetProperty("modules")[0].GetProperty("shapes").EnumerateArray()
            .Single(s => s.GetProperty("name").GetString() == "Dashboard");
        Assert.Equal(["OrderEvent"],
            shape.GetProperty("transitionGraph").GetProperty("handles").EnumerateArray().Select(h => h.GetProperty("union").GetString()));
    }
}
