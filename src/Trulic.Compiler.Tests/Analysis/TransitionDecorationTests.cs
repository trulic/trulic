using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A union's graph is declared once (#744, Q5, R3.1). When the union declares
/// it, a shape's <c>transitions on Field</c> block over the union adds clauses
/// only: each member names a transition of the union with the shape's own
/// parameters, and the <c>check</c> and <c>with</c> clauses indented below it.
/// An arrow, a <c>never</c> or an <c>init</c> there, or a second such block, is
/// TRULIC2003.
/// </summary>
public class TransitionDecorationTests
{
    private static string Order(string block, string extra = "") => $$"""
        module Test.Decorated

        error OrderError {
          WrongAmount
        }

        union OrderStatus {
          Draft
          Paid
          Shipped

          transitions {
            Pay: Draft => Paid
            Ship: Paid => Shipped

            verify "lifecycle" {
              Pay(Draft) is Paid
              Ship(Paid) is Shipped
            }
          }
        }

        shape Order {
          Status: OrderStatus
          Total: Integer
          PaidAmount: Integer

          example Fresh {
            Status: OrderStatus.Draft
            Total: 5
            PaidAmount: 0
          }

          transitions on Status {
        {{block}}
          }
        }
        {{extra}}
        """;

    private const string Clauses = """
            Pay(amount: Integer)
              check amount == Total rejects OrderError.WrongAmount
              with { PaidAmount: amount }

            verify "pay" {
              Pay(Order.Fresh, 5) is { Status: OrderStatus.Paid, PaidAmount: 5 }
              Pay(Order.Fresh, 4) rejects OrderError.WrongAmount
            }
        """;

    private static IReadOnlyList<Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    [Fact]
    public void AClausesOnlyTransition_ParsesAsItsHeaderAndItsClauses()
    {
        var shape = TrulicParser.Parse(Order(Clauses)).Declarations.OfType<ShapeDecl>().Single();
        var pay = Assert.Single(shape.Transitions!.Entries);

        Assert.Equal("Pay", pay.Name);
        Assert.Equal(["amount"], pay.Params.Select(p => p.Name));
        Assert.Empty(pay.Arrows);
        Assert.Single(pay.Clauses!.Checks);
        Assert.Equal(["PaidAmount"], pay.Clauses.WithUpdates.Select(w => w.Path[0]));
    }

    [Fact]
    public void AClausesOnlyTransition_FormatsAsWritten()
    {
        var source = Order(Clauses);
        var formatted = Formatter.FormatOrThrow(source);

        Assert.Contains(
            "        Pay(amount: Integer)\n            check amount == Total rejects OrderError.WrongAmount\n            with { PaidAmount: amount }\n",
            formatted,
            StringComparison.Ordinal);
        Assert.Equal(formatted, Formatter.FormatOrThrow(formatted));
    }

    [Fact]
    public void ADecoratingBlock_AnalysesClean()
    {
        Assert.Empty(Errors(Order(Clauses)));
    }

    [Fact]
    public void ADecoratingBlock_GivesTheShapeEveryTransition_TheUnionsParametersFirst()
    {
        var source = Order(Clauses).Replace("Pay: Draft => Paid", "Pay(at: Integer): Draft => Paid", StringComparison.Ordinal)
            .Replace("Pay(Draft) is Paid", "Pay(Draft, 1) is Paid", StringComparison.Ordinal)
            .Replace("Pay(Order.Fresh, 5)", "Pay(Order.Fresh, 1, 5)", StringComparison.Ordinal)
            .Replace("Pay(Order.Fresh, 4)", "Pay(Order.Fresh, 1, 4)", StringComparison.Ordinal);
        Assert.Empty(Errors(source));

        var expanded = TransitionDecoration.Expand([TrulicParser.Parse(source)]);
        var declarations = expanded[0].Declarations;
        Assert.True(declarations.OfType<UnionDecl>().Single(u => u.Name == "OrderStatus").Transitions!.Decorated);
        var block = declarations.OfType<ShapeDecl>().Single().Transitions!;

        Assert.Equal(["Pay", "Ship"], block.Entries.Select(e => e.Name));
        var pay = block.Entries[0];
        Assert.Equal(["at", "amount"], pay.Params.Select(p => p.Name));
        var arrow = Assert.Single(pay.Arrows);
        Assert.True(arrow.Inherited);
        Assert.Equal(["Draft"], arrow.SourceVariants);
        Assert.Single(arrow.Checks);
        Assert.Equal(0, arrow.InheritedChecks);
        Assert.Equal(["PaidAmount"], arrow.WithUpdates.Select(w => w.Path[0]));
        Assert.Empty(block.Entries[1].Params);

        // Expanding again changes nothing.
        Assert.Same(expanded, TransitionDecoration.Expand(expanded));
    }

    [Fact]
    public void AnArrowInADecoratingBlock_IsTRULIC2003_NamingTheUnion()
    {
        var hit = Assert.Single(Errors(Order("""
                Ship: Paid => Shipped
            """)));
        Assert.Equal(DiagnosticCodes.DuplicateDeclaration, hit.Code);
        Assert.Equal(
            "transition 'Ship' in the `transitions on Status` block of shape 'Order' declares an arrow, but union 'OrderStatus' "
            + "declares its graph in its own `transitions` block; this block adds clauses only",
            hit.Message);
    }

    [Theory]
    [InlineData("    never Shipped => Draft")]
    [InlineData("    init Draft")]
    public void ANeverOrAnInitInADecoratingBlock_IsTRULIC2003(string member)
    {
        var hit = Assert.Single(Errors(Order(member + "\n" + Clauses)));
        Assert.Equal(DiagnosticCodes.DuplicateDeclaration, hit.Code);
        Assert.Contains("union 'OrderStatus' declares its graph", hit.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASecondDecoratingBlock_IsTRULIC2003()
    {
        var hit = Assert.Single(Errors(Order(Clauses, """
            shape Ledger {
              Status: OrderStatus

              transitions on Status {
                Ship
                  with { Status: OrderStatus.Shipped }
              }
            }
            """)));
        Assert.Equal(DiagnosticCodes.DuplicateDeclaration, hit.Code);
        Assert.StartsWith("union 'OrderStatus' is already decorated by shape 'Order'", hit.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AClausesOnlyTransition_NamingNoTransitionOfTheUnion_IsTRULIC2002()
    {
        var hit = Assert.Single(Errors(Order("""
                Refund(amount: Integer)
                  check amount > 0 rejects OrderError.WrongAmount
            """)));
        Assert.Equal(DiagnosticCodes.UndefinedSymbol, hit.Code);
        Assert.Equal("'Refund' names no transition of union 'OrderStatus', whose block declares `Pay`, `Ship`", hit.Message);
    }

    [Fact]
    public void AShapeParameter_NamedAsTheUnions_IsTRULIC2003()
    {
        var source = Order(Clauses).Replace("Pay: Draft => Paid", "Pay(amount: Integer): Draft => Paid", StringComparison.Ordinal)
            .Replace("Pay(Draft) is Paid", "Pay(Draft, 1) is Paid", StringComparison.Ordinal);
        var hit = Assert.Single(Errors(source), d => d.Code == DiagnosticCodes.DuplicateDeclaration);
        Assert.StartsWith("parameter 'amount' of transition 'Pay' is already a parameter", hit.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AClausesOnlyTransition_OverAUnionWithNoGraph_IsTRULIC2002()
    {
        var hit = Assert.Single(Errors("""
            module Test.NoGraph

            error OrderError {
              WrongAmount
            }

            union OrderStatus {
              Draft
              Paid
            }

            shape Order {
              Status: OrderStatus
              Total: Integer

              transitions on Status {
                Pay(amount: Integer)
                  check amount == Total rejects OrderError.WrongAmount
              }
            }
            """));
        Assert.Equal(DiagnosticCodes.UndefinedSymbol, hit.Code);
        Assert.StartsWith("transition 'Pay' declares clauses and no arrow", hit.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ARowOfTheDecoratingBlock_OwesItsClauses_AndNotTheUnionsArrows()
    {
        // The shape's `check` owes a `rejects` row (TRULIC3002); the union's
        // arrows owe nothing more on the shape, whose union block holds them.
        var source = Order(Clauses.Replace("      Pay(Order.Fresh, 4) rejects OrderError.WrongAmount\n", "", StringComparison.Ordinal));
        var hit = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.MissingRejectionVerification, hit.Code);
    }
    [Theory]
    [InlineData("""
            Pay(at: Integer): Draft => Paid
              check at > 0 rejects OrderError.BadStamp
        """, "Pay(Draft, 1) is Paid\n      Pay(Draft, 0) rejects OrderError.BadStamp")]
    [InlineData("""
            Pay(at: Integer) {
              Draft => Paid when at > 0
              otherwise rejects OrderError.BadStamp
            }
        """, "Pay(Draft, 1) is Paid\n      Pay(Draft, 0) rejects OrderError.BadStamp")]
    public void AnInheritedArrow_OwesTheShapeNoRow_ForTheUnionsClauses(string pay, string rows)
    {
        // The union's block owes, and holds, the rows for its own `check`
        // and its chain; the shape's rows pin its own clauses only.
        var source = Order(Clauses)
            .Replace("  WrongAmount\n", "  WrongAmount\n  BadStamp\n", StringComparison.Ordinal)
            .Replace("    Pay: Draft => Paid\n", pay + "\n", StringComparison.Ordinal)
            .Replace("Pay(Draft) is Paid", rows, StringComparison.Ordinal)
            .Replace("Pay(Order.Fresh, 5)", "Pay(Order.Fresh, 1, 5)", StringComparison.Ordinal)
            .Replace("Pay(Order.Fresh, 4)", "Pay(Order.Fresh, 1, 4)", StringComparison.Ordinal);
        Assert.Contains("BadStamp", source, StringComparison.Ordinal);
        Assert.Empty(Errors(source));
    }
    [Fact]
    public void TheClausesOfADecoratingBlock_AreMutationSites_AndTheUnionsArrowsAreNot()
    {
        // The shape's `check` reads the union's parameter `at` too: the
        // merged signature is in scope at the clause. The union's own `check`
        // and arrows are the union's mutation sites, not the shape's.
        var source = Order(Clauses)
            .Replace("Pay: Draft => Paid", "Pay(at: Integer): Draft => Paid\n      check at > 0 rejects OrderError.WrongAmount", StringComparison.Ordinal)
            .Replace("Pay(Draft) is Paid", "Pay(Draft, 1) is Paid\n      Pay(Draft, 0) rejects OrderError.WrongAmount", StringComparison.Ordinal)
            .Replace("check amount == Total", "check amount + at == Total + 1", StringComparison.Ordinal)
            .Replace("Pay(Order.Fresh, 5)", "Pay(Order.Fresh, 1, 5)", StringComparison.Ordinal)
            .Replace("Pay(Order.Fresh, 4)", "Pay(Order.Fresh, 1, 4)", StringComparison.Ordinal);
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var variants = MutationVariantGenerator.Generate(analysis.Modules[0], analysis.Modules);
        var shape = variants.Where(v => v.TargetFqn == "Test.Decorated.Order").ToList();

        var relational = Assert.Single(shape, v => v.Op == MutationOp.RelationalSwap);
        Assert.Equal(("==", 38), (relational.Original, relational.Location.Line));
        Assert.Equal(2, shape.Count(v => v.Op == MutationOp.ArithmeticSwap));
        Assert.DoesNotContain(shape, v => v.Op is MutationOp.ArrowTargetSwap or MutationOp.ArrowGuardEdit or MutationOp.ArrowReorder);
        // The union keeps its own: `at > 0` and its arrows.
        Assert.Single(variants, v => v.TargetFqn == "Test.Decorated.OrderStatus" && v.Op == MutationOp.RelationalSwap);
        Assert.Contains(variants, v => v.TargetFqn == "Test.Decorated.OrderStatus" && v.Op == MutationOp.ArrowTargetSwap);

        // The edit lands on the shape's clause, and the mutant analyses again.
        var arrow = relational.Module.Declarations.OfType<ShapeDecl>().Single().Transitions!.Entries[0].Arrows[0];
        Assert.NotEqual("==", Assert.IsType<BinaryExpr>(arrow.Checks[arrow.InheritedChecks].Condition).Operator);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([relational.Module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
    }
    private static IReadOnlyList<Diagnostic> Hints(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.UngovernedGraphField)];

    private const string Ledger = """

        shape Ledger {
          Status: OrderStatus
          Note: String
        }
        """;

    [Fact]
    public void AShapeHoldingAGraphBearingUnion_WithNoBlockOverIt_GetsTheHint()
    {
        var order = Order(Clauses);
        var source = order[..order.IndexOf("shape Order", StringComparison.Ordinal)] + Ledger.TrimStart('\n');

        var hint = Assert.Single(Hints(source));
        Assert.Equal(DiagnosticSeverity.Info, hint.Severity);
        Assert.Equal(
            "field 'Status' of shape 'Ledger' holds union 'OrderStatus', whose `transitions` block declares its graph, "
                + "but no `transitions on Status` block governs it: a `with` update can set it to any state",
            hint.Message);
        Assert.Equal(Array.LastIndexOf(source.Split('\n'), "  Status: OrderStatus") + 1, hint.Location.Line);
    }

    [Fact]
    public void TheHint_IsSilent_WhereABlockGovernsTheField_OrTheUnionHasNoGraph()
    {
        // Decorated here; held again by a shape after the union is decorated
        // (a second block would be TRULIC2003); a union without a graph.
        Assert.Empty(Hints(Order(Clauses)));
        Assert.Empty(Hints(Order(Clauses, Ledger)));
        Assert.Empty(Hints("""
            module Test.NoGraph

            union Colour {
              Red
              Blue
            }

            shape Pen {
              Ink: Colour
            }
            """));
    }

    [Fact]
    public void AnEmptyDecoratingBlock_GovernsTheField_WithEveryTransitionOfTheUnion()
    {
        var source = Order("");
        Assert.Empty(Errors(source));
        Assert.Empty(Hints(source));
        var block = TransitionDecoration.Expand([TrulicParser.Parse(source)])[0]
            .Declarations.OfType<ShapeDecl>().Single().Transitions!;
        Assert.Equal(["Pay", "Ship"], block.Entries.Select(e => e.Name));
    }

    [Fact]
    public void AWithUpdate_OfTheDecoratedField_IsTRULIC2092()
    {
        // R3.5: a clauses-only block governs the field as an arrow block does.
        var hit = Assert.Single(Errors(Order(Clauses, """

            pure Reopen(order: Order): Order
            {
              return order with { Status: OrderStatus.Draft };
            }
            """)), d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.StartsWith("Field 'Status' of shape 'Order' is governed by its 'transitions on Status' block", hit.Message, StringComparison.Ordinal);
    }
}
