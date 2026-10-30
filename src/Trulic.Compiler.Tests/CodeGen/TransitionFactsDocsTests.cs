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
            OrderEvent {
              Submitted: _ => with { OrdersSubmitted: OrdersSubmitted + 1 }
              PaymentCaptured evt: _ => with { TotalPaid: TotalPaid + evt.Amount }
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
            LockResult {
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
            + "| `PaymentCaptured evt` | `_ => with { TotalPaid: TotalPaid + evt.Amount }` |\n",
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

    private const string EnteredCases = """
        module Exp.EnterCase

        shape Captured {
          Amount: Integer
        }

        shape Hold {
          Until: Integer
        }

        union Ev(Captured) {
          Voided
        }

        union Order(Hold) {
          Submitted
          Paid

          transitions {
            init Submitted
            Stay: Hold h => h
            Park(u: Integer): Submitted => Hold { Until: u }

            Ev {
              Captured c {
                Submitted => Hold { Until: c.Amount } when c.Amount > 0
                _ => unchanged
              }
              Voided: _ => Paid
            }

            verify "v" {
              Stay(Hold { Until: 2 }) == Hold { Until: 2 }
              Park(Submitted, 4) == Hold { Until: 4 }
              [Captured { Amount: 3 }] == Hold { Until: 3 }
              [Captured { Amount: 0 }] == Submitted
              [Ev.Voided] == Paid
            }
          }
        }
        """;

    private const string EnteredCasesOnAField = """
        module Exp.TypeCaseField

        shape Hold {
          Until: Integer
        }

        union Ev {
          Voided
          Tick
        }

        union Status(Hold) {
          Submitted
          Paid
          Cancelled
        }

        shape Order {
          Status: Status
          Count: Integer

          transitions on Status {
            init { Status: Submitted, Count: 0 }
            Park(h: Hold): Submitted => h
            Resume: Hold h => Submitted with { Count: h.Until }

            Ev {
              Voided: [Submitted, Hold] => Cancelled
              Voided: _ => unchanged
              Tick: Hold { Until: u } => Hold { Until: u + 1 }
              Tick: _ => unchanged
            }

            verify "v" {
              Park({ Status: Submitted, Count: 0 }, Hold { Until: 3 }) is { Status: Hold { Until: 3 } }
              Resume({ Status: Hold { Until: 3 }, Count: 0 }) is { Status: Submitted, Count: 3 }
              [Ev.Voided] is { Status: Cancelled }
              [Ev.Tick] from Hold { Until: 1 } is { Status: Hold { Until: 2 } }
            }
          }
        }
        """;

    private static JsonElement Declaration(JsonDocument json, string kind, string name) =>
        json.RootElement.GetProperty("modules")[0].GetProperty(kind).EnumerateArray()
            .Single(d => d.GetProperty("name").GetString() == name);

    /// <summary>
    /// docs.json names the state an arrow enters (#744 with #1241, D8; local
    /// review B1 of c90d0c02): a target that is a type case's value, a
    /// binder (<c>=&gt; h</c>) or a construction (<c>=&gt; Hold { Until: u }</c>),
    /// enters the case, as the diagram and the coverage matrix say. No edge
    /// names a state the union does not have.
    /// </summary>
    [Theory]
    [InlineData(nameof(EnteredCases), "unions", "Order", "Hold Stay Hold|Submitted Park Hold|Submitted Captured Hold")]
    [InlineData(nameof(EnteredCasesOnAField), "shapes", "Order", "Submitted Park Hold|Hold Tick Hold")]
    public void DocsJson_ATargetThatEntersATypeCase_NamesTheCase(string fixture, string kind, string name, string expected)
    {
        var source = (string)typeof(TransitionFactsDocsTests)
            .GetField(fixture, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        using var json = JsonDocument.Parse(DocumentationJsonEmitter.Emit(analysis.Modules, analysis));

        var graph = Declaration(json, kind, name).GetProperty("transitionGraph");
        var edges = graph.GetProperty("transitions").EnumerateArray()
            .Select(e => $"{e.GetProperty("from").GetString()} {e.GetProperty("name").GetString()} {e.GetProperty("to").GetString()}")
            .ToList();
        foreach (var edge in expected.Split('|'))
            Assert.Contains(edge, edges);
        var states = Declaration(json, "unions", kind == "unions" ? name : "Status").GetProperty("cases").EnumerateArray()
            .Select(c => c.GetProperty("name").GetString()).ToHashSet();
        Assert.All(graph.GetProperty("transitions").EnumerateArray(), e => Assert.Contains(e.GetProperty("to").GetString(), states));
        var factArrows = graph.GetProperty("handles")[0].GetProperty("members").EnumerateArray()
            .SelectMany(m => m.GetProperty("arrows").EnumerateArray())
            .Where(a => a.TryGetProperty("to", out _))
            .Select(a => a.GetProperty("to").GetString())
            .ToList();
        Assert.NotEmpty(factArrows);
        Assert.All(factArrows, to => Assert.Contains(to, states));
    }

    private const string CommandSourcePatterns = """
        module Exp.TypeCases

        shape PaymentCaptured {
          Amount: Integer
        }

        shape Hold {
          Until: Integer
        }

        union PaymentEvent(PaymentCaptured) {
          Voided
        }

        union Order(Hold) {
          Submitted
          Paid
          Cancelled

          transitions {
            init Submitted
            Park(h: Hold): Submitted => h
            Resume {
              Hold h => Submitted when h.Until < 10
              Hold => Cancelled
            }
            never Paid => Hold

            PaymentEvent {
              PaymentCaptured c: Submitted => Paid when c.Amount > 0
              PaymentCaptured: _ => unchanged
              Voided: [Submitted, Hold] => Cancelled
              Voided: _ => unchanged
            }

            verify "holds" {
              Park(Submitted, Hold { Until: 3 }) == Hold { Until: 3 }
              Resume(Hold { Until: 3 }) == Submitted
              Resume(Hold { Until: 30 }) == Cancelled
              Resume(Submitted) rejects NotAllowed
            }
            verify "payments" {
              [PaymentCaptured { Amount: 10 }] == Paid
              [PaymentCaptured { Amount: 0 }] == Submitted
              [PaymentEvent.Voided] from Hold { Until: 3 } == Cancelled
            }
          }
        }
        """;

    /// <summary>
    /// A command arrow's source pattern reaches the docs (#744 with #1241,
    /// D16; local review B4 of c90d0c02), as a fact member's does: the
    /// guard <c>h.Until &lt; 10</c> reads the <c>h</c> that
    /// <c>Hold h</c> binds, so the docs.json edge and coverage arrow carry
    /// the source as written in <c>pattern</c>, the "Commands by state"
    /// cell writes it before the arrow, and the diagram's edge label names
    /// it. A source that binds nothing carries none.
    /// </summary>
    [Fact]
    public void ACommandArrowsSourcePattern_ReachesTheGraphTheMatrixAndTheDiagram()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(CommandSourcePatterns)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var text = DocumentationJsonEmitter.Emit(analysis.Modules, analysis);
        DocArtifactSchemaTests.AssertConformsToSchema(text);
        using var json = JsonDocument.Parse(text);
        var order = Declaration(json, "unions", "Order");

        static string? Pattern(JsonElement e) => e.TryGetProperty("pattern", out var p) ? p.GetString() : null;
        var edges = order.GetProperty("transitionGraph").GetProperty("transitions").EnumerateArray()
            .Where(e => e.GetProperty("name").GetString() == "Resume")
            .ToDictionary(e => e.GetProperty("to").GetString()!, Pattern);
        Assert.Equal("Hold h", edges["Submitted"]);
        Assert.Null(edges["Cancelled"]);

        var cell = order.GetProperty("transitionCoverage").EnumerateArray()
            .Single(c => c.GetProperty("state").GetString() == "Hold" && c.GetProperty("command").GetString() == "Resume");
        Assert.Equal(["Hold h", null], cell.GetProperty("arrows").EnumerateArray().Select(Pattern));

        var md = DocumentationMarkdownEmitter.Emit(analysis.Modules[0], config: null, externTaint: null, out _);
        Assert.Contains("`Hold h` → `Submitted` when `h.Until < 10`; → `Cancelled`", md, StringComparison.Ordinal);
        Assert.Contains("Hold -->|\"Resume from Hold h when h.Until #lt; 10\"| Submitted", md, StringComparison.Ordinal);
    }

    /// <summary>
    /// A row written <c>is value</c> prints as written (#744; local review
    /// N6): <c>[Ev.Refund] from Paid is Refunded</c> used to read
    /// <c>== Refunded</c> on the page, the same meaning in the other
    /// keyword. A row written <c>==</c> still prints <c>==</c>, and a
    /// function's <c>is not</c> row prints as written too.
    /// </summary>
    [Fact]
    public void ARowWrittenWithIs_PrintsIs()
    {
        const string source = """
            module Exp.IsRow

            union Ev {
              Ping
            }

            union S {
              A
              B

              transitions {
                init A
                Ev {
                  Ping: A => B when true
                  Ping: _ => unchanged
                }

                verify "rows" {
                  [Ev.Ping] is B
                  [Ev.Ping] from B is B
                  [Ev.Ping] == B
                }
              }
            }

            pure Inc(n: Integer): Integer
              verify "adds one" {
                (1) is 2
                (1) is not 3
              }
            {
              return n + 1;
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var md = DocumentationMarkdownEmitter.Emit(analysis.Modules[0], config: null, externTaint: null, out _);

        Assert.Contains("`[Ev.Ping]` is B", md, StringComparison.Ordinal);
        Assert.Contains("`[Ev.Ping] from B` is B", md, StringComparison.Ordinal);
        Assert.Contains("`[Ev.Ping]` == B", md, StringComparison.Ordinal);
        Assert.Contains("`1` is 2", md, StringComparison.Ordinal);
        Assert.Contains("`1` is not 3", md, StringComparison.Ordinal);
        Assert.DoesNotContain("`1` == 2", md, StringComparison.Ordinal);
    }
}
