using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// A transition states why it exists with <c>because</c> (§3.6.3, #744). A
/// rationale is written in one of two places:
/// <list type="bullet">
/// <item><description>on the transition's header, <c>Submit because "…" { … }</c>;</description></item>
/// <item><description>on one arrow, right after the arrow and its <c>when</c>,
/// before any <c>check</c>: <c>Remind: [Draft, Submitted] =&gt; unchanged</c>
/// with <c>because "…"</c> on the next line.</description></item>
/// </list>
/// A <c>because</c> after a <c>check</c> is still that check's. The rationale
/// is documentation: the docs show it next to the arrow, as they show
/// <c>fulfills</c>, and it moves no Logic Hash.
/// </summary>
public class TransitionBecauseTests
{
    private static string Order(string members) => $$"""
        module Test.Because

        error OrderError {
          WrongAmount
          TooMuch
        }

        union OrderStatus {
          Draft
          Submitted
          Paid

          transitions {
            init Draft
        {{members}}

            verify "paying" {
              Pay(Submitted, 25) == Paid
              Pay(Submitted, 0) rejects OrderError.WrongAmount
              Pay(Submitted, 1000) rejects OrderError.TooMuch
            }
          }
        }
        """;

    private const string Members = """
            Submit because "an order is checked before it is paid" {
              Draft => Submitted
            }
            Remind: [Draft, Submitted] => unchanged
              because "a reminder never changes the order"
            Pay(amount: Integer) {
              Submitted => Paid when amount > 0
                because "any positive amount settles the order"
                check amount < 1000 rejects OrderError.TooMuch
                  because "a large payment is reviewed by hand"
              otherwise rejects OrderError.WrongAmount
            }
        """;

    private static TransitionsBlock Block(string source) =>
        TrulicParser.Parse(source).Declarations.OfType<UnionDecl>().Single().Transitions!;

    private static IReadOnlyList<string> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}: {d.Message}")];

    [Fact]
    public void ARationale_IsTheTransitionsOnItsHeader_AndTheArrowsAfterTheArrow()
    {
        var block = Block(Order(Members));

        var submit = block.Entries.Single(e => e.Name == "Submit");
        Assert.Equal("an order is checked before it is paid", submit.StatedRationale);
        Assert.Null(Assert.Single(submit.Arrows).StatedRationale);

        var remind = block.Entries.Single(e => e.Name == "Remind");
        Assert.Null(remind.StatedRationale);
        Assert.Equal("a reminder never changes the order", Assert.Single(remind.Arrows).StatedRationale);

        var pay = Assert.Single(block.Entries.Single(e => e.Name == "Pay").Arrows);
        Assert.Equal("any positive amount settles the order", pay.StatedRationale);
        Assert.Equal("a large payment is reviewed by hand", Assert.Single(pay.Checks).Because);

        Assert.Empty(Errors(Order(Members)));
    }

    [Fact]
    public void ABecauseAfterACheck_IsTheChecks()
    {
        var block = Block(Order("""
                Submit: Draft => Submitted
                  check true rejects OrderError.WrongAmount
                  because "the check's reason"
                Pay(amount: Integer): Submitted => Paid
            """));

        var arrow = Assert.Single(block.Entries.Single(e => e.Name == "Submit").Arrows);
        Assert.Null(arrow.StatedRationale);
        Assert.Equal("the check's reason", Assert.Single(arrow.Checks).Because);
    }

    [Fact]
    public void ABecauseAfterAWithOrAFulfills_IsAParseError_NamingWhereItGoes()
    {
        var (_, diagnostics) = TrulicParser.TryParse(Order("""
                Submit: Draft => Submitted
                  fulfills("SHOP-1")
                  because "too late"
                Pay(amount: Integer): Submitted => Paid
            """));

        var error = diagnostics.First(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("an arrow's `because` follows the arrow, before its clauses", error.Message);
        Assert.Equal(
            "move it up to the line after the arrow; a `because` after a `check` is that check's",
            error.Help);
        Assert.Equal((17, 7), (error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void ARationale_MovesNoLogicHash()
    {
        static ulong HashOf(string source) =>
            LogicHasher.NodeHash(TrulicParser.Parse(source).Declarations.OfType<UnionDecl>().Single());

        var plain = Order("""
                Submit {
                  Draft => Submitted
                }
                Remind: [Draft, Submitted] => unchanged
                Pay(amount: Integer) {
                  Submitted => Paid when amount > 0
                    check amount < 1000 rejects OrderError.TooMuch
                      because "a large payment is reviewed by hand"
                  otherwise rejects OrderError.WrongAmount
                }
            """);

        Assert.Equal(HashOf(plain), HashOf(Order(Members)));
    }

    [Fact]
    public void TheFormatter_KeepsEachRationaleWhereItBelongs()
    {
        var formatted = Formatter.FormatOrThrow(Order(Members));

        Assert.Contains(
            "        Submit because \"an order is checked before it is paid\" {\n            Draft => Submitted\n        }\n",
            formatted, StringComparison.Ordinal);
        Assert.Contains(
            "        Remind: [Draft, Submitted] => unchanged\n            because \"a reminder never changes the order\"\n",
            formatted, StringComparison.Ordinal);
        Assert.Contains(
            "            Submitted => Paid when amount > 0\n" +
            "                because \"any positive amount settles the order\"\n" +
            "                check amount < 1000 rejects OrderError.TooMuch\n" +
            "                    because \"a large payment is reviewed by hand\"\n",
            formatted, StringComparison.Ordinal);
        Assert.Equal(formatted, Formatter.FormatOrThrow(formatted));
    }

    [Fact]
    public void ThePage_ShowsEachRationaleNextToItsTransition()
    {
        var md = DocumentationMarkdownEmitter.Emit(TrulicParser.Parse(Order(Members)));

        Assert.Contains(
            "**Transition rationale:**\n\n" +
            "- **Submit** — an order is checked before it is paid\n" +
            "- **Remind: Draft|Submitted -> unchanged** — a reminder never changes the order\n" +
            "- **Pay: Submitted -> Paid when amount > 0** — any positive amount settles the order\n\n",
            md, StringComparison.Ordinal);
    }

    [Fact]
    public void DocsJson_CarriesEachRationaleOnItsEdge()
    {
        var module = TrulicParser.Parse(Order(Members));
        var json = DocumentationJsonEmitter.Emit([module], SemanticAnalyzer.Analyze([module]));
        using var doc = JsonDocument.Parse(json);

        var edges = doc.RootElement.GetProperty("modules")[0].GetProperty("unions")
            .EnumerateArray().Single(u => u.GetProperty("name").GetString() == "OrderStatus")
            .GetProperty("transitionGraph").GetProperty("transitions").EnumerateArray().ToList();

        string? Because(string name, string from) =>
            edges.Single(e => e.GetProperty("name").GetString() == name && e.GetProperty("from").GetString() == from)
                .TryGetProperty("because", out var because) ? because.GetString() : null;
        string? TransitionBecause(string name) =>
            edges.First(e => e.GetProperty("name").GetString() == name)
                .TryGetProperty("transitionBecause", out var because) ? because.GetString() : null;

        Assert.Equal("an order is checked before it is paid", TransitionBecause("Submit"));
        Assert.Null(Because("Submit", "Draft"));
        Assert.Equal("a reminder never changes the order", Because("Remind", "Draft"));
        Assert.Equal("a reminder never changes the order", Because("Remind", "Submitted"));
        Assert.Null(TransitionBecause("Remind"));
        Assert.Equal("any positive amount settles the order", Because("Pay", "Submitted"));
    }

    [Fact]
    public void AWholeRecordsCommand_CarriesItsRationaleInDocsJson()
    {
        var module = TrulicParser.Parse("""
            module Test.Because

            shape Counter {
              Count: Integer

              transitions {
                init { Count: 0 }
                Reset because "a new day starts from zero" {
                  _ => with { Count: 0 }
                }
                Bump: _ => with { Count: Count + 1 }
                  because "each visit counts once"
              }
            }
            """);
        var json = DocumentationJsonEmitter.Emit([module], SemanticAnalyzer.Analyze([module]));
        using var doc = JsonDocument.Parse(json);

        var commands = doc.RootElement.GetProperty("modules")[0].GetProperty("shapes")[0]
            .GetProperty("transitionGraph").GetProperty("commands").EnumerateArray().ToList();
        var reset = commands.Single(c => c.GetProperty("name").GetString() == "Reset");
        Assert.Equal("a new day starts from zero", reset.GetProperty("because").GetString());
        var bump = commands.Single(c => c.GetProperty("name").GetString() == "Bump");
        Assert.False(bump.TryGetProperty("because", out _));
        Assert.Equal("each visit counts once", bump.GetProperty("arrows")[0].GetProperty("because").GetString());
    }
}
