using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A row of facts that names the state it folds from (#744):
/// <c>[Ev.Refund] from Paid is Refunded</c>. <c>from</c> is a soft keyword
/// after the sequence. The state is one of the block's: a union block's
/// variant, or a field machine's governed state, set into its seed record. A
/// whole record is its one state, so <c>from</c> there is TRULIC2006, and a
/// state the union does not declare is TRULIC2002. The formatter, the
/// Markdown page and docs.json write the row as it is written.
/// </summary>
public class TransitionFactFromRowTests
{
    private static IReadOnlyList<Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)];

    private static string Union(string rows) => $$"""
        module Test.From

        union Ev {
          Refund
        }

        union OrderStatus {
          Draft
          Paid
          Refunded

          transitions {
            init Draft
            Pay: Draft => Paid
            handles Ev {
              Refund {
                Paid => Refunded
                _ => unchanged
              }
            }

            verify "refund" {
              Pay(Draft) is Paid
        {{rows}}
            }
          }
        }
        """;

    [Fact]
    public void ARowFromAState_ParsesAsTheSequenceAndTheState()
    {
        var module = TrulicParser.Parse(Union("      [Ev.Refund] from Paid is Refunded"));
        var union = module.Declarations.OfType<Trulic.Compiler.Ast.UnionDecl>().Single(u => u.Name == "OrderStatus");
        var row = union.Transitions!.VerifyBlocks[0].Assertions[1];

        Assert.NotNull(TransitionFacts.SequenceOf(row));
        Assert.Equal("Paid", TrulicExpressionFormatter.Format(TransitionFacts.FromStateOf(row)!));
        Assert.Null(TransitionFacts.FromStateOf(union.Transitions.VerifyBlocks[0].Assertions[0]));
        Assert.Equal([], Errors(Union("      [Ev.Refund] from Paid is Refunded")).Select(d => $"{d.Code} {d.Message}"));
    }

    [Fact]
    public void ARowFromAState_FormatsAsWritten_AndOnTheDocsPage()
    {
        var source = Union("      [Ev.Refund]   from   OrderStatus.Paid == Refunded");
        var formatted = Formatter.FormatOrThrow(source);
        Assert.Contains("      [Ev.Refund] from OrderStatus.Paid == Refunded\n", formatted, StringComparison.Ordinal);
        Assert.Equal(formatted, Formatter.FormatOrThrow(formatted), StringComparer.Ordinal);

        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(formatted)]);
        var markdown = DocumentationMarkdownEmitter.Emit(analysis.Modules[0], config: null, externTaint: null, out _);
        Assert.Contains("[Ev.Refund] from OrderStatus.Paid", markdown, StringComparison.Ordinal);

        var json = DocumentationJsonEmitter.Emit(analysis.Modules, analysis);
        Trulic.Compiler.Tests.CodeGen.DocArtifactSchemaTests.AssertConformsToSchema(json);
        using var doc = JsonDocument.Parse(json);
        var row = doc.RootElement.GetProperty("modules")[0].GetProperty("unions").EnumerateArray()
            .Single(u => u.GetProperty("name").GetString() == "OrderStatus")
            .GetProperty("transitionGraph").GetProperty("verifications")[0].GetProperty("assertions")[1];
        Assert.Equal(["[Ev.Refund]"], row.GetProperty("inputs").EnumerateArray().Select(i => i.GetString()));
        Assert.Equal("OrderStatus.Paid", row.GetProperty("from").GetString());
    }

    /// <summary>
    /// The parser's <c>from</c> marker moves no Logic Hash: the state is the
    /// row's second input, which the hash already reads. Hashing the marker
    /// would move the specified hash of every declaration with a verify row,
    /// and with it every accepted survivor in a mutation baseline.
    /// </summary>
    [Fact]
    public void TheFromMarker_MovesNoLogicHash()
    {
        var module = TrulicParser.Parse(Union("      [Ev.Refund] from Paid is Refunded"));
        var union = module.Declarations.OfType<Trulic.Compiler.Ast.UnionDecl>().Single(u => u.Name == "OrderStatus");
        var row = union.Transitions!.VerifyBlocks[0].Assertions[1];
        Assert.True(row.StartsFromState);

        Assert.Equal(LogicHasher.NodeHash(row with { StartsFromState = false }), LogicHasher.NodeHash(row));
    }

    /// <summary>
    /// A function row whose first argument is a list and which passes a
    /// second is no row of facts: only the parser's <c>from</c> marks one,
    /// not the shape of its inputs.
    /// </summary>
    [Fact]
    public void AFunctionRowWithAListAndASecondArgument_IsNoRowFromAState()
    {
        const string source = """
            module Test.NotFrom

            pure Pick(names: List<String>, locale: String): String
              verify "pick" {
                (["a", "b"], "x") == "x"
              }
            {
              return locale;
            }
            """;
        var module = TrulicParser.Parse(source);
        var row = module.Declarations.OfType<Trulic.Compiler.Ast.FunctionDecl>().Single().VerifyBlocks[0].Assertions[0];
        Assert.Null(TransitionFacts.SequenceOf(row));
        Assert.Null(TransitionFacts.FromStateOf(row));

        var analysis = SemanticAnalyzer.Analyze([module]);
        var markdown = DocumentationMarkdownEmitter.Emit(analysis.Modules[0], config: null, externTaint: null, out _);
        Assert.Contains("([\"a\", \"b\"], \"x\")", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain(" from \"x\"", markdown, StringComparison.Ordinal);

        var json = DocumentationJsonEmitter.Emit(analysis.Modules, analysis);
        using var doc = JsonDocument.Parse(json);
        var assertion = doc.RootElement.GetProperty("modules")[0].GetProperty("functions")[0]
            .GetProperty("verifications")[0].GetProperty("assertions")[0];
        Assert.Equal(["[\"a\", \"b\"]", "\"x\""], assertion.GetProperty("inputs").EnumerateArray().Select(i => i.GetString()));
        Assert.False(assertion.TryGetProperty("from", out _));
    }

    [Fact]
    public void ARowFromAStateTheUnionDoesNotDeclare_IsUndefined()
    {
        var error = Assert.Single(Errors(Union("      [Ev.Refund] from Shipped is Refunded")), d => d.Code != DiagnosticCodes.MissingHappyPathVerification);
        Assert.Equal(DiagnosticCodes.UndefinedSymbol, error.Code);
        Assert.Contains("Shipped", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ARowFromAState_OnAWholeRecord_IsRefused()
    {
        var errors = Errors("""
            module Test.FromWhole

            union Ev {
              Seen
            }

            shape Tally {
              Count: Integer

              transitions {
                init { Count: 0 }
                handles Ev {
                  Seen: _ => with { Count: Count + 1 }
                }

                verify "seen" {
                  [Ev.Seen] is { Count: 1 }
                  [Ev.Seen] from Tally { Count: 1 } is { Count: 2 }
                }
              }
            }
            """);
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.InvalidTransitionState, error.Code);
        Assert.Equal(
            "a row of facts in shape 'Tally' starts `from` a state, but the block governs the whole record, which is its one state",
            error.Message);
        Assert.Equal(18, error.Location.Line);
    }

    [Fact]
    public void AUnionBlockWithNoSeed_TakesARowFromAState_ButNotOneFromTheSeed()
    {
        var unseeded = Union("      [Ev.Refund] from Paid is Refunded").Replace("    init Draft\n", "", StringComparison.Ordinal);
        Assert.Equal([], Errors(unseeded).Select(d => $"{d.Code} {d.Message}"));

        var seedRow = Assert.Single(Errors(unseeded.Replace("[Ev.Refund] from Paid is Refunded", "[Ev.Refund] from Paid is Refunded\n      [Ev.Refund] is Draft", StringComparison.Ordinal)));
        Assert.Equal(DiagnosticCodes.InvalidTransitionState, seedRow.Code);
        Assert.Contains("folds from the block's `init`, which the block does not seed", seedRow.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AFieldMachineRowFromAState_NamesAStateOfItsField()
    {
        var errors = Errors("""
            module Test.FromField

            union Ev {
              Refund
            }

            union OrderStatus {
              Draft
              Paid
              Refunded
            }

            shape Order {
              Status: OrderStatus

              transitions on Status {
                init { Status: Draft }
                Pay: Draft => Paid
                handles Ev {
                  Refund {
                    Paid => Refunded
                    _ => unchanged
                  }
                }
                verify "refund" {
                  Pay(Order { Status: OrderStatus.Draft }) is { Status: OrderStatus.Paid }
                  [Ev.Refund] from Paid is { Status: OrderStatus.Refunded }
                  [Ev.Refund] from Lost is { Status: OrderStatus.Refunded }
                }
              }
            }
            """);
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.UndefinedSymbol, error.Code);
        Assert.Contains("Lost", error.Message, StringComparison.Ordinal);
    }
}
