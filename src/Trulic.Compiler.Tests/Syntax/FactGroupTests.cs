using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// A fact group (#744) is headed by the bare name of the union it takes:
/// <c>PaymentEvent { Captured(c): Draft =&gt; Paid }</c>. A member
/// <c>Name { … }</c> is a fact group when the lines inside are facts,
/// <c>Variant[(binding)]: …</c> or <c>Variant[(binding)] { … }</c>; a
/// command's block of arrows holds bare arrows (<c>Paid =&gt; Shipped</c>),
/// so the outline is never ambiguous. A command named after a union in scope
/// is <c>TRULIC2003</c>. A group's error union is the one its facts'
/// <c>check … rejects E.Member</c> names: no header declares it.
/// </summary>
public class FactGroupTests
{
    private static string Order(string members) => $$"""
        module Test.Facts

        union PaymentEvent {
          Captured(Amount: Integer)
          Refunded(Amount: Integer)
        }

        error PayError {
          Late
        }

        union Order {
          Draft
          Paid
          Shipped
          Refunded

          transitions {
            init Draft
        {{members}}
          }
        }
        """.ReplaceLineEndings("\n");

    private const string Members = """
            Pay(amount: Integer): Draft => Paid
            Ship {
              Paid => Shipped
            }
            PaymentEvent {
              Captured c: Draft => Paid
              Refunded r {
                Paid => Refunded
                _ => unchanged
              }
              Captured: _ => unchanged
            }
        """;

    private static TransitionsBlock Block(string source) =>
        TrulicParser.Parse(source).Declarations.OfType<UnionDecl>().Single(u => u.Name == "Order").Transitions!;

    private static IReadOnlyList<Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                && d.Code is not (DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.MissingRejectionVerification))];

    [Fact]
    public void AGroupHeadedByAUnionsName_HoldsItsFacts_AndACommandsBlockStaysACommand()
    {
        var block = Block(Order(Members));

        Assert.Equal(["Pay", "Ship"], block.Entries.Select(e => e.Name));
        var group = Assert.Single(block.Handles);
        Assert.Equal("PaymentEvent", group.Union.Name);
        Assert.Equal(["Captured", "Refunded", "Captured"], group.Facts.Select(f => f.Name));
        Assert.Equal(["c", "r", null], group.Facts.Select(f => f.Binding));
        Assert.Equal((24, 5), (group.Location.Line, group.Location.Column));
        Assert.Equal((24, 5), (group.Union.Location.Line, group.Union.Location.Column));
        Assert.Equal(2, group.Facts[1].Arrows.Count);
        Assert.Empty(Errors(Order(Members)));
    }

    /// <summary>The parser records no channel: the group's error is the
    /// one analysis gives its first check.</summary>
    [Fact]
    public void AGroupsErrorUnion_IsTheOneItsFactsChecksName()
    {
        var analysed = SemanticAnalyzer.Analyze([TrulicParser.Parse(Order("""
                PaymentEvent {
                  Captured c: Draft => Paid
                    check c.Amount > 0 rejects PayError.Late
                  Refunded: _ => unchanged
                }
            """))]);
        var set = Assert.IsType<ModuleAnalysisSet>(analysed.Analyses);
        var module = set.Modules.Single();
        var group = Assert.Single(module.Declarations.OfType<UnionDecl>().Single(u => u.Name == "Order").Transitions!.Handles);

        Assert.Equal("PayError", TransitionRejections.FactError(group, set.For(module))?.Name);
    }

    [Fact]
    public void TheFormatter_WritesTheGroupHeadedByItsUnion()
    {
        var source = Order(Members);

        var formatted = Formatter.FormatOrThrow(source);

        Assert.Contains("\n        PaymentEvent {\n            Captured c: Draft => Paid\n", formatted, StringComparison.Ordinal);
        Assert.DoesNotContain("handles", formatted, StringComparison.Ordinal);
        Assert.Equal(formatted, Formatter.FormatOrThrow(formatted));
    }

    [Fact]
    public void TheRetiredHandlesHead_IsAParseError_NamingTheGroupToWrite()
    {
        var (_, diagnostics) = TrulicParser.TryParse(Order("""
                handles PaymentEvent {
                  Captured: _ => unchanged
                  Refunded: _ => unchanged
                }
            """));

        var error = diagnostics.First(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("a fact group is headed by its union's name alone: `handles` is not written", error.Message);
        Assert.Equal("write `PaymentEvent { ... }`, and give a fact that may be refused its own `check … rejects E.Member`", error.Help);
        Assert.Equal((20, 5), (error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void ACommandNamedAfterAUnionInScope_IsTRULIC2003()
    {
        var error = Assert.Single(Errors(Order("""
                PaymentEvent: Draft => Paid
                Close: Paid => Draft
            """)));

        Assert.Equal(DiagnosticCodes.DuplicateDeclaration, error.Code);
        Assert.Equal(
            "transition 'PaymentEvent' in union 'Order' is named after union 'PaymentEvent'; " +
                "a member named after a union is that union's fact group",
            error.Message);
        Assert.Equal(
            "rename the transition, or write the facts it takes as `PaymentEvent { Variant: From => To }`",
            error.Help);
    }

    [Fact]
    public void AnEmptyBlockNamedAfterAUnion_IsTRULIC2003_NotAnEmptyGroup()
    {
        var error = Assert.Single(Errors(Order("""
                PaymentEvent { }
            """)));

        Assert.Equal(DiagnosticCodes.DuplicateDeclaration, error.Code);
        Assert.StartsWith("transition 'PaymentEvent' in union 'Order' is named after union 'PaymentEvent'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A group is headed by its union's bare name, so a qualified head
    /// (<c>Test.Facts.PaymentEvent { … }</c>, <c>F.PaymentEvent { … }</c>)
    /// is a parse error that says so and names the head to write, not the
    /// bare "expected `{`" it gave at the first dot. Two spellings of one
    /// union therefore never head two groups of a block.
    /// </summary>
    [Theory]
    [InlineData("Test.Facts.PaymentEvent")]
    [InlineData("F.PaymentEvent")]
    public void AQualifiedGroupHead_IsAParseError_NamingTheBareHead(string head)
    {
        var (_, diagnostics) = TrulicParser.TryParse(Order($$"""
                {{head}} {
                  Captured: _ => unchanged
                  Refunded: _ => unchanged
                }
            """));

        var error = diagnostics.First(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal($"a fact group is headed by its union's bare name, and `{head}` is qualified", error.Message);
        Assert.Equal(
            "write `PaymentEvent { ... }`; where the module does not see the union by that name, import it: `import Module.Path { PaymentEvent }`",
            error.Help);
        Assert.Equal((20, 5), (error.Location.Line, error.Location.Column));
    }
}
