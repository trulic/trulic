using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// The coverage matrix of a <c>transitions</c> block (#744 R3.4): one row per
/// state, one column per command, and in each cell what the command does from
/// that state. A cell reads "→ `Paid` when `amount &gt;= 10`" for an arrow,
/// "not allowed" for a state the command does not list, "otherwise rejects
/// `E.M`" where a guarded chain falls through, and "uncertified" where the
/// solver could not state a guard of the chain. The Markdown page carries it
/// as a table (the HTML page renders that table), the JSON artifact as
/// <c>transitionCoverage</c>.
/// </summary>
public class TransitionCoverageDocsTests
{
    private const string Lifecycle = """
        module Test.Cov

        error PayError {
          Short
        }

        union Order {
          Draft
          Paid
          Cancelled

          transitions {
            Open: init => Draft
            Pay(amount: Integer) {
              Draft => Paid when amount >= 10
              otherwise rejects PayError.Short
            }
            Cancel: [Draft, Paid] => Cancelled
            Touch: Cancelled => unchanged
          }
        }
        """;

    private static string Markdown(string source, IReadOnlyDictionary<string, string>? status = null)
    {
        var module = TrulicParser.Parse(source);
        return DocRender.Markdown(
            module, config: null, out _, verificationStatus: status);
    }

    private static string Matrix(string markdown)
    {
        var start = markdown.IndexOf("**Commands by state:**", StringComparison.Ordinal);
        Assert.True(start >= 0, markdown);
        var end = markdown.IndexOf("\n\n", markdown.IndexOf("| ---", start, StringComparison.Ordinal), StringComparison.Ordinal);
        return markdown[start..(end + 2)].ReplaceLineEndings("\n");
    }

    [Fact]
    public void AUnionBlock_PrintsOneRowPerState_AndOneColumnPerCommand()
    {
        Assert.Equal(
            "**Commands by state:**\n"
            + "\n"
            + "| State | `Open` | `Pay` | `Cancel` | `Touch` |\n"
            + "| --- | --- | --- | --- | --- |\n"
            + "| `init` | → `Draft` (plain arrow; no row owed) | — | — | — |\n"
            + "| `Draft` | — | → `Paid` when `amount >= 10`; otherwise rejects `PayError.Short` | → `Cancelled` (plain arrow; no row owed) | not allowed |\n"
            + "| `Paid` | — | not allowed | → `Cancelled` (plain arrow; no row owed) | not allowed |\n"
            + "| `Cancelled` | — | not allowed | not allowed | keeps `Cancelled` (plain arrow; no row owed) |\n"
            + "\n",
            Matrix(Markdown(Lifecycle)));
    }

    [Fact]
    public void TheMatrix_SitsBeforeTheDiagram()
    {
        var md = Markdown(Lifecycle);
        var matrix = md.IndexOf("**Commands by state:**", StringComparison.Ordinal);
        Assert.True(matrix >= 0 && matrix < md.IndexOf("**State transitions:**", StringComparison.Ordinal), md);
    }

    [Fact]
    public void AGuardWithAPipe_IsEscapedInItsCell()
    {
        var md = Markdown("""
            module Test.Cov

            union Door {
              Open
              Closed

              transitions {
                Shut(force: Boolean, wind: Boolean) {
                  Open => Closed when force || wind
                  Open => unchanged
                }
              }
            }
            """);
        Assert.Contains("| `Open` | → `Closed` when `force \\|\\| wind`; keeps `Open` (plain arrow; no row owed) |", Matrix(md));
    }

    [Fact]
    public void AFieldMachine_ReadsItsRowsFromTheGovernedUnion()
    {
        var md = Markdown("""
            module Test.Cov

            union Status {
              Draft
              Shipped
            }

            shape Order {
              State: Status
              transitions on State {
                Make: init => Draft
                Ship: Draft => Shipped
              }
            }
            """);
        Assert.Equal(
            "**Commands by state:**\n"
            + "\n"
            + "| State | `Make` | `Ship` |\n"
            + "| --- | --- | --- |\n"
            + "| `init` | → `Draft` (plain arrow; no row owed) | — |\n"
            + "| `Draft` | — | → `Shipped` (plain arrow; no row owed) |\n"
            + "| `Shipped` | — | not allowed |\n"
            + "\n",
            Matrix(md));
    }

    [Fact]
    public void ADecoratingBlocksPage_SaysWhichUnionItDecorates_AndThatItsParametersComeFirst()
    {
        // #744 F8: the shape's rows pass the union's arguments first.
        var md = DocRender.Markdown(TransitionDecoration.Expand([TrulicParser.Parse("""
            module Test.Decorated

            union OrderStatus {
              Draft
              Paid

              transitions {
                Pay(reference: Integer): Draft => Paid
              }
            }

            shape Order {
              Status: OrderStatus
              PaidAmount: Integer

              transitions on Status {
                Pay(amount: Integer)
                  with { PaidAmount: amount }
              }
            }
            """)])[0], config: null, out _);
        var shape = md[md.IndexOf("### `Order`", StringComparison.Ordinal)..];
        Assert.Contains(
            "**Decorates:** the transitions of union `OrderStatus`, which declares the graph. "
                + "Each transition takes the union's parameters first, then this block's own.\n\n",
            shape,
            StringComparison.Ordinal);
        Assert.True(shape.IndexOf("**Decorates:**", StringComparison.Ordinal) < shape.IndexOf("**Commands by state:**", StringComparison.Ordinal));
        // The union's own page does not say it.
        Assert.DoesNotContain("**Decorates:**", md[..md.IndexOf("### `Order`", StringComparison.Ordinal)], StringComparison.Ordinal);
    }

    [Fact]
    public void ADecoratingBlocksDiagram_StartsWhereItsUnionsCreationTransitionEnters()
    {
        // Recheck point 2: the shape's page says it starts as `Open`, so its
        // diagram draws the start node and the edge into `Open` too.
        var md = DocRender.Markdown(TransitionDecoration.Expand([TrulicParser.Parse("""
            module Test.Wallet

            union Account {
              Open
              Frozen
              Closed

              transitions {
                Start: init => Open
                Freeze: Open => Frozen
                Close: [Open, Frozen] => Closed
              }
            }

            shape Wallet {
              State: Account
              Balance: Integer

              transitions on State { }
            }
            """)])[0], config: null, out _);
        var shape = md[md.IndexOf("### `Wallet`", StringComparison.Ordinal)..];
        Assert.Contains("**Starts as:** `Open`", shape, StringComparison.Ordinal);
        var diagram = shape[shape.IndexOf("```mermaid", StringComparison.Ordinal)..];
        diagram = diagram[..diagram.IndexOf("```\n", 10, StringComparison.Ordinal)];
        Assert.Contains("__start((\" \"))", diagram, StringComparison.Ordinal);
        Assert.Contains("__start -->|\"Start\"| Open", diagram, StringComparison.Ordinal);
    }

    [Fact]
    public void ADecoratingBlock_OverAUnionThatOverloadsATransition_ShowsEveryOverload()
    {
        // Codex E2: two transitions of the union share the name `Go`. The
        // shape's page, its diagram and docs.json show both, each with its
        // own arrow, rather than failing on the shared name.
        var source = TrulicParser.Parse("""
            module Test.Lamp

            union Light {
              Off
              On
              Dim

              transitions {
                Go(x: Integer): Off => On
                Go(x: Integer, y: Integer): Off => Dim
              }
            }

            shape Lamp {
              State: Light

              transitions on State { }
            }
            """);
        var analysis = SemanticAnalyzer.Analyze([source]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var md = DocRender.Markdown(analysis.Modules[0], config: null, out _);
        var shape = md[md.IndexOf("### `Lamp`", StringComparison.Ordinal)..];
        Assert.Contains("Off -->|\"Go\"| On", shape, StringComparison.Ordinal);
        Assert.Contains("Off -->|\"Go\"| Dim", shape, StringComparison.Ordinal);

        using var json = JsonDocument.Parse(DocRender.Json(analysis.Modules, analysis));
        var lamp = json.RootElement.GetProperty("modules")[0].GetProperty("shapes")
            .EnumerateArray().Single(s => s.GetProperty("name").GetString() == "Lamp");
        Assert.Equal(["On", "Dim"],
            lamp.GetProperty("transitionGraph").GetProperty("transitions").EnumerateArray()
                .Select(edge => edge.GetProperty("to").GetString()));
    }

    [Fact]
    public void ABlockWithNoEntry_HasNoInitRow()
    {
        var md = Markdown("""
            module Test.Cov

            union Light {
              Red
              Green

              transitions {
                Go: Red => Green
              }
            }
            """);
        Assert.Equal(
            "**Commands by state:**\n"
            + "\n"
            + "| State | `Go` |\n"
            + "| --- | --- |\n"
            + "| `Red` | → `Green` (plain arrow; no row owed) |\n"
            + "| `Green` | not allowed |\n"
            + "\n",
            Matrix(md));
    }

    [Fact]
    public void ABlockWithNoCommand_PrintsNoMatrix()
    {
        var md = Markdown("""
            module Test.Cov

            union Light {
              Red
              Green

              transitions {
                never Green => Red
              }
            }
            """);
        Assert.DoesNotContain("**Commands by state:**", md);
    }

    [Fact]
    public void AChainTheSolverCouldNotState_IsUncertified_InEveryCellItCovers()
    {
        var module = TrulicParser.Parse(Lifecycle);
        var order = module.Declarations.OfType<UnionDecl>().Single();
        var pay = order.Transitions!.Entries.Single(e => e.Name == "Pay");
        var arrow = pay.Arrows.Single();
        var status = new Dictionary<string, string>
        {
            [DocVerificationStatus.KeyFor("Test.Cov.Order.Pay", DocVerificationStatus.Arrow, arrow.Location.Line, arrow.Location.Column)] =
                DocVerificationStatus.Uncertified,
        };

        var md = DocRender.Markdown(module, config: null, out _, verificationStatus: status);

        Assert.Contains(
            "| `Draft` | — | → `Paid` when `amount >= 10`; otherwise rejects `PayError.Short` (uncertified) | → `Cancelled` (plain arrow; no row owed) | not allowed |",
            Matrix(md));
        Assert.DoesNotContain("`Cancelled` (uncertified)", md);
    }

    [Fact]
    public void TheHtmlPage_RendersTheMatrixAsATable()
    {
        var html = MarkdownHtml.Render(Matrix(Markdown(Lifecycle)), new MarkdownHtml.Options(_ => null));
        Assert.Contains("<table>", html);
        Assert.Contains("<td>not allowed</td>", html);
        Assert.Contains("<td>→ <code>Paid</code> when <code>amount &gt;= 10</code>; otherwise rejects <code>PayError.Short</code></td>", html);
    }

    // =========================================================================
    // JSON
    // =========================================================================

    private static JsonElement Coverage(string source, string kind, IReadOnlyDictionary<string, string>? status = null)
    {
        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        var json = DocRender.Json([module], result, verificationStatus: status);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("modules")[0].GetProperty(kind)[0].GetProperty("transitionCoverage").Clone();
    }

    private static JsonElement Cells(string source, string kind, IReadOnlyDictionary<string, string>? status = null) =>
        Coverage(source, kind, status).GetProperty("cells");

    [Fact]
    public void TheJsonArtifact_NamesTheMatrixColumnsAndRows()
    {
        var coverage = Coverage(Lifecycle, "unions");
        Assert.Equal("""["Open","Pay","Cancel","Touch"]""", JsonSerializer.Serialize(coverage.GetProperty("commands")));
        Assert.Equal("""["init","Draft","Paid","Cancelled"]""", JsonSerializer.Serialize(coverage.GetProperty("rows")));
    }

    [Fact]
    public void TheJsonArtifact_CarriesOneCellPerStateAndCommand_TheCommandApplies()
    {
        Assert.Equal(
            """[{"state":"init","command":"Open","allowed":true,"arrows":[{"to":"Draft","requiresEvidence":false,"references":[]}]},"""
            + """{"state":"Draft","command":"Pay","allowed":true,"arrows":[{"to":"Paid","requiresEvidence":true,"references":[],"when":"amount \u003E= 10"}],"otherwise":"PayError.Short"},"""
            + """{"state":"Draft","command":"Cancel","allowed":true,"arrows":[{"to":"Cancelled","requiresEvidence":false,"references":[]}]},"""
            + """{"state":"Draft","command":"Touch","allowed":false},"""
            + """{"state":"Paid","command":"Pay","allowed":false},"""
            + """{"state":"Paid","command":"Cancel","allowed":true,"arrows":[{"to":"Cancelled","requiresEvidence":false,"references":[]}]},"""
            + """{"state":"Paid","command":"Touch","allowed":false},"""
            + """{"state":"Cancelled","command":"Pay","allowed":false},"""
            + """{"state":"Cancelled","command":"Cancel","allowed":false},"""
            + """{"state":"Cancelled","command":"Touch","allowed":true,"arrows":[{"to":"Cancelled","requiresEvidence":false,"references":[],"unchanged":true}]}]""",
            JsonSerializer.Serialize(Cells(Lifecycle, "unions")));
    }

    [Fact]
    public void TheJsonArtifact_MarksAnUncertifiedCell()
    {
        var module = TrulicParser.Parse(Lifecycle);
        var arrow = module.Declarations.OfType<UnionDecl>().Single().Transitions!.Entries.Single(e => e.Name == "Pay").Arrows.Single();
        var status = new Dictionary<string, string>
        {
            [DocVerificationStatus.KeyFor("Test.Cov.Order.Pay", DocVerificationStatus.Arrow, arrow.Location.Line, arrow.Location.Column)] =
                DocVerificationStatus.Uncertified,
        };

        var cell = Cells(Lifecycle, "unions", status).EnumerateArray()
            .Single(c => c.GetProperty("state").GetString() == "Draft" && c.GetProperty("command").GetString() == "Pay");

        Assert.True(cell.GetProperty("uncertified").GetBoolean());
    }

    [Fact]
    public void TheJsonArtifact_OmitsCoverage_ForADeclarationWithNoBlock()
    {
        var module = TrulicParser.Parse("""
            module Test.Cov

            union Light {
              Red
              Green
            }
            """);
        var json = DocRender.Json([module], SemanticAnalyzer.Analyze([module]));
        using var doc = JsonDocument.Parse(json);
        Assert.False(doc.RootElement.GetProperty("modules")[0].GetProperty("unions")[0].TryGetProperty("transitionCoverage", out _));
    }

    // =========================================================================
    // Type cases (#744 with #1241, D8)
    // =========================================================================

    /// <summary>
    /// A union whose type case is a state: the type case is a row, named by
    /// its type, and a cell whose arrow enters it with a value reads the
    /// state it enters, not the value's spelling.
    /// </summary>
    private const string TypeCaseStates = """
        module Test.Cov

        shape Card {
          Number: Integer
        }

        union St(Card) {
          Idle
          Running

          transitions {
            init Idle
            Start: Idle => Running
            Park(c: Card): Running => c
            Resume: Card => Idle
          }
        }
        """;

    [Fact]
    public void ATypeCaseState_IsARow_AndAnArrowIntoItReadsTheStateItEnters()
    {
        var analyzed = SemanticAnalyzer.Analyze([TrulicParser.Parse(TypeCaseStates)]);
        var markdown = DocRender.Markdown(analyzed.Modules[0], config: null, out _);

        Assert.Equal(
            "**Commands by state:**\n"
            + "\n"
            + "| State | `Start` | `Park` | `Resume` |\n"
            + "| --- | --- | --- | --- |\n"
            + "| `Card` | not allowed | not allowed | → `Idle` (plain arrow; no row owed) |\n"
            + "| `Idle` | → `Running` (plain arrow; no row owed) | not allowed | not allowed |\n"
            + "| `Running` | not allowed | → `Card` | not allowed |\n"
            + "\n",
            Matrix(markdown));

        using var doc = JsonDocument.Parse(DocRender.Json(analyzed.Modules, analyzed));
        var park = doc.RootElement.GetProperty("modules")[0].GetProperty("unions").EnumerateArray()
            .Single(u => u.GetProperty("name").GetString() == "St")
            .GetProperty("transitionCoverage").GetProperty("cells").EnumerateArray()
            .Single(c => c.GetProperty("state").GetString() == "Running" && c.GetProperty("command").GetString() == "Park");
        Assert.Equal("""[{"to":"Card","requiresEvidence":true,"references":[]}]""", JsonSerializer.Serialize(park.GetProperty("arrows")));
    }

    /// <summary>
    /// A fact's <c>_</c> arm is taken from every state no earlier arm of the
    /// fact takes, a type-case state included: the page lists the arm where
    /// it is taken only from the type case, and the JSON artifact gives it
    /// that source. It was left out as taken from no state.
    /// </summary>
    [Fact]
    public void AFactArmTakenOnlyFromATypeCaseState_IsListed()
    {
        var analyzed = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test.Cov

            shape Card {
              Number: Integer
            }

            union Signal {
              Go
            }

            union St(Card) {
              Idle
              Running

              transitions {
                init Idle
                Park(c: Card): Running => c
                Signal {
                  Go: Idle => Running
                  Go: Running => unchanged
                  Go: _ => unchanged
                }
              }
            }
            """)]);
        Assert.DoesNotContain(analyzed.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var markdown = DocRender.Markdown(analyzed.Modules[0], config: null, out _);
        Assert.Contains("| `Go` | `_ => unchanged` |", markdown, StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(DocRender.Json(analyzed.Modules, analyzed));
        var json = doc.RootElement.GetProperty("modules")[0].GetProperty("unions").EnumerateArray()
            .Single(u => u.GetProperty("name").GetString() == "St")
            .GetProperty("transitionGraph").GetProperty("handles").GetRawText();
        Assert.Contains("\"Card\"", json, StringComparison.Ordinal);
    }
}
