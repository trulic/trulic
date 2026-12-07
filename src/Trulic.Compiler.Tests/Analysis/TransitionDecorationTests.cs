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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DecoratedOwners_ChargeOnlyTheirOwnDecisionBody(bool ownClauses)
    {
        var source = Order(ownClauses ? Clauses : "").Replace("Pay: Draft => Paid", "Pay { Draft => Paid when true\n Draft => Draft }", StringComparison.Ordinal);
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal(new[] {
            ("Test.Decorated.OrderStatus.Pay", 3),
            ("Test.Decorated.OrderStatus.Ship", 1),
            ("Test.Decorated.Order.Pay", ownClauses ? 2 : 1),
            ("Test.Decorated.Order.Ship", 1),
        }, TransitionOwners.Of(analysis.Modules[0]).Select(owner => (owner.Target, owner.Complexity(ModuleAnalysis.Build(analysis.Modules[0], analysis.Modules)))));
        Assert.Equal(new[] { false, true, !ownClauses, true }, TransitionOwners.Of(analysis.Modules[0])
            .Select(owner => TransitionOwners.IsPlain(owner.Arrows.First())));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void FixtureEdit_RemovesExactlyTheRequiredRow(string newline)
    {
        var source = "verify \"payment\" {\n  Pay(4) rejects Bad\n  Pay(5) == Paid\n}".ReplaceLineEndings(newline);
        Assert.Equal("verify \"payment\" {\n  Pay(5) == Paid\n}",
            FixtureText.ReplaceOnce(source, "  Pay(4) rejects Bad\n", ""));
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("row\nrow\n", 2)]
    public void FixtureEdit_RefusesMissingOrRepeatedTargets(string source, int count)
    {
        Assert.Equal(count, source.Split("row\n", StringSplitOptions.None).Length - 1);
        Assert.Throws<Xunit.Sdk.EqualException>(() => FixtureText.ReplaceOnce(source, "row\n", ""));
    }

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
        """.ReplaceLineEndings("\n");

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

    [Theory]
    [InlineData(false, "condition")]
    [InlineData(false, "rejection")]
    [InlineData(false, "update")]
    [InlineData(true, "condition")]
    [InlineData(true, "rejection")]
    [InlineData(true, "update")]
    public void TablesInTransitionClauses_ReportEachWrongWidthOnce(bool copied, string position)
    {
        var result = position switch
        {
            "condition" => "amount == Total",
            "rejection" => "OrderError.WrongAmount",
            "update" => "amount",
            _ => throw new ArgumentOutOfRangeException(nameof(position)),
        };
        var table = $"table (amount) {{ () => {result}, (1, 2) => {result}, (_) => {result} }}";
        var clause = "check amount == Total rejects OrderError.WrongAmount";
        var decorated = position switch
        {
            "condition" => FixtureText.ReplaceOnce(Clauses, clause, $"check {table} rejects OrderError.WrongAmount"),
            "rejection" => FixtureText.ReplaceOnce(Clauses, clause, $"check amount == Total rejects {table}"),
            _ => FixtureText.ReplaceOnce(Clauses, "PaidAmount: amount", $"PaidAmount: {table}"),
        };
        var source = Order(decorated);
        if (copied)
            source = source.Replace("Pay: Draft => Paid", "Pay { Draft => Paid\n    Paid => Paid }",
                StringComparison.Ordinal);
        var module = TrulicParser.Parse(source);
        var expanded = TransitionDecoration.Expand([module]).Single();
        var shape = expanded.Declarations.OfType<ShapeDecl>().Single();
        var arrows = shape.Transitions!.Entries.Single(entry => entry.Name == "Pay").Arrows;
        Assert.Equal(copied ? new[] { false, true } : new[] { false }, arrows.Select(arrow => arrow.ClauseCopy));

        var lines = source.Split('\n');
        var line = Array.FindIndex(lines, text => text.Contains(table, StringComparison.Ordinal));
        var errors = Errors(source).Where(diagnostic => diagnostic.Code == DiagnosticCodes.TableRowWidthMismatch);
        Assert.Collection(errors,
            error => AssertWidth(error, "() =>", "Table row has 0 cells, but the table has 1 column."),
            error => AssertWidth(error, "(1, 2)", "Table row has 2 cells, but the table has 1 column."));

        void AssertWidth(Diagnostic error, string row, string message)
        {
            Assert.Equal(new SourceLocation(line + 1, lines[line].IndexOf(row, StringComparison.Ordinal) + 1), error.Location);
            Assert.Equal(message, error.Message);
        }
    }

    [Fact]
    public void ATableInARefusedClause_StillReportsItsWidth()
    {
        var source = Order("""
                Refund(amount: Integer)
                  with { PaidAmount: table (amount) { (1, 2) => amount, (_) => 0 } }
            """);

        var errors = Errors(source);
        Assert.Equal(2, errors.Count);
        Assert.Single(errors, error => error.Code == DiagnosticCodes.UndefinedSymbol);
        var width = Assert.Single(errors, error => error.Code == DiagnosticCodes.TableRowWidthMismatch);
        Assert.Equal("Table row has 2 cells, but the table has 1 column.", width.Message);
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
        // The union's arrow as its sources and target: no guard, and the
        // shape's own check only.
        Assert.Null(arrow.Guard);
        Assert.Single(arrow.Checks);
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

    private const string PayEvent = """
        union PayEvent {
          Captured
          Refunded
        }
        """;

    /// <summary>
    /// A fact's arrow that enters a state is an edge of the union's graph,
    /// which the union declares once: the union's <c>never</c>, reachability
    /// and diagrams would not see it. A fact that keeps the state adds to the
    /// shape's record only, so it stays.
    /// </summary>
    [Theory]
    [InlineData("Captured: _ => Paid", "Captured")]
    [InlineData("Captured: Paid => Paid", "Captured")]
    [InlineData("Refunded: Draft => Draft\n          with { PaidAmount: 0 }", "Refunded")]
    public void AFactArrowThatEntersAStateInADecoratingBlock_IsTRULIC2003_NamingTheUnion(string arrow, string fact)
    {
        var others = fact == "Captured" ? "Refunded: _ => unchanged" : "Captured: _ => unchanged";
        var hit = Assert.Single(Errors(Order($$"""
                init { Status: Draft, Total: 5, PaidAmount: 0 }
                PayEvent {
                  {{arrow}}
                  {{others}}
                }

                verify "facts" {
                  [PayEvent.Captured] is { Status: OrderStatus.Paid }
                }
            """, PayEvent)));
        Assert.Equal(DiagnosticCodes.DuplicateDeclaration, hit.Code);
        Assert.Equal(
            $"fact '{fact}' of `PayEvent` in the `transitions on Status` block of shape 'Order' enters a state, "
            + "but union 'OrderStatus' declares its graph in its own `transitions` block; this block adds clauses only, "
            + "and a fact that enters a state is an arrow of that graph",
            hit.Message);
        Assert.Equal(
            "keep the state here (`=> unchanged`, or `=> with { ... }`), or give union 'OrderStatus' a transition "
            + "for the move and call it from the code that takes the fact",
            hit.Help);
    }

    [Fact]
    public void AFactThatKeepsTheStateInADecoratingBlock_AnalysesClean()
    {
        Assert.Empty(Errors(Order("""
                init { Status: Draft, Total: 5, PaidAmount: 0 }
                PayEvent {
                  Captured: _ => with { PaidAmount: Total }
                  Refunded: _ => unchanged
                }

                verify "facts" {
                  [PayEvent.Captured] is { PaidAmount: 5 }
                }
            """, PayEvent)));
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
        // F6: the refused block is left out, so the clash is the only error.
        var hit = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.DuplicateDeclaration, hit.Code);
        Assert.StartsWith("parameter 'amount' of transition 'Pay' is already a parameter", hit.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnArrowInADecoratingBlock_WithRows_RaisesNoFollowOnError()
    {
        // F6: a block Check refuses is not expanded, so its rows are not
        // read against a machine the block never declared.
        var hit = Assert.Single(Errors(Order("""
                Refund: Paid => Draft

                verify "refund" {
                  Refund(Order { Status: OrderStatus.Paid, Total: 5, PaidAmount: 5 }) is { Status: OrderStatus.Draft }
                }
            """)));
        Assert.Equal(DiagnosticCodes.DuplicateDeclaration, hit.Code);
        Assert.StartsWith("transition 'Refund' in the `transitions on Status` block of shape 'Order' declares an arrow", hit.Message, StringComparison.Ordinal);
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
    public void AnInheritedArrow_ResolvesTheUnionsParameters_InTheShapesClauses(string pay, string rows)
    {
        var source = Order(Clauses)
            .ReplaceOnce("  WrongAmount\n", "  WrongAmount\n  BadStamp\n")
            .ReplaceOnce("    Pay: Draft => Paid\n", pay + "\n")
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
        Assert.NotEqual("==", Assert.IsType<BinaryExpr>(arrow.Checks[0].Condition).Operator);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([relational.Module]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
    }
    private const string LifecycleModule = """
        module Cross.Lifecycle

        error StampError {
          BadStamp
          WrongAmount
        }

        union Stamp {
          Inked
          Blank
        }

        union OrderStatus {
          Draft
          Paid
          Shipped

          transitions {
            Pay(at: Integer, stamp: Stamp): Draft => Paid
              check at > 0 rejects StampError.BadStamp
            Ship: Paid => Shipped

            verify "lifecycle" {
              Pay(Draft, 1, Stamp.Inked) is Paid
              Pay(Draft, 0, Stamp.Inked) rejects StampError.BadStamp
              Ship(Paid) is Shipped
            }
          }
        }
        """;

    private static string OrderModule(string imports) => $$"""
        module Cross.Order

        import Cross.Lifecycle { {{imports}} }

        shape Order {
          Status: OrderStatus
          Total: Integer
          PaidAmount: Integer

          transitions on Status {
            Pay(amount: Integer)
              with { PaidAmount: amount }

            verify "pay" {
              Pay(Order { Status: OrderStatus.Draft, Total: 5, PaidAmount: 0 }, 1, Stamp.Inked, 5) is { Status: OrderStatus.Paid, PaidAmount: 5 }
            }
          }
        }
        """;

    [Theory]
    [InlineData("OrderStatus, Stamp", "StampError", "`rejects StampError.BadStamp`")]
    [InlineData("OrderStatus, StampError", "Stamp", "parameter 'stamp'")]
    public void AnInheritedClause_NamingATypeTheShapesModuleDoesNotSee_IsTRULIC2001_AtTheDecoratingBlock(
        string imports, string missing, string clause)
    {
        // F1: the shape's entries take the union's parameters and pass on
        // its rejections, so their types are named in the shape's module. A
        // type the shape's module does not import is reported once, in the
        // shape's module, at its decorating block, and nothing is reported at
        // the union's positions under the shape's file.
        var order = OrderModule(imports);
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(LifecycleModule), TrulicParser.Parse(order)]);
        var errors = analysis.ModuleDiagnostics.Where(d => d.Diagnostic.Severity == DiagnosticSeverity.Error).ToList();

        var hit = Assert.Single(errors);
        Assert.Equal("Cross.Order", hit.ModuleName);
        Assert.Equal(DiagnosticCodes.UndefinedType, hit.Diagnostic.Code);
        Assert.Equal(Array.FindIndex(order.Split('\n'), line => line.Contains("transitions on Status", StringComparison.Ordinal)) + 1,
            hit.Diagnostic.Location.Line);
        Assert.Equal(
            "the `transitions on Status` block of shape 'Order' takes over transition 'Pay' of union 'OrderStatus', "
                + $"whose {clause} names '{missing}' of module 'Cross.Lifecycle'; module 'Cross.Order' does not import it, "
                + "and the shape's entries name it",
            hit.Diagnostic.Message);
        Assert.Equal($"import it: `import Cross.Lifecycle {{ {missing} }}`", hit.Diagnostic.Help);
    }

    [Theory]
    [InlineData("Big(at)")]
    [InlineData("SizeOf(at) == Large")]
    public void AnInheritedGuard_NamingWhatOnlyTheUnionsModuleSees_IsNotReadAgainOnTheShape(string guard)
    {
        // Recheck F1 (probe G): the union's guard calls a function of its
        // own module, or compares with a bare variant of a union only its
        // module sees. The shape's module imports the state union only, and
        // the shape's entry runs the union's arrows through the union's own
        // entry, so nothing of the guard is read in the shape's module.
        var lifecycle = $$"""
            module Cross.Lifecycle

            union Size {
              Small
              Large
            }

            pure Big(n: Integer): Boolean
              verify "big" {
                (10) == true
                (9) == false
              }
            {
              return n > 9;
            }

            pure SizeOf(n: Integer): Size
              verify "size" {
                (10) == Size.Large
                (9) == Size.Small
              }
            {
              return if (n > 9) { Large } else { Small };
            }

            union OrderStatus {
              Draft
              Paid
              Shipped

              transitions {
                Pay(at: Integer) {
                  Draft => Shipped when {{guard}}
                  Draft => Paid
                }
                Ship: Paid => Shipped

                verify "lifecycle" {
                  Pay(Draft, 10) is Shipped
                  Pay(Draft, 1) is Paid
                  Ship(Paid) is Shipped
                }
              }
            }
            """;
        var order = """
            module Cross.Order

            import Cross.Lifecycle { OrderStatus }

            shape Order {
              Status: OrderStatus
              PaidAmount: Integer

              transitions on Status {
                Pay(amount: Integer)
                  with { PaidAmount: amount }

                verify "pay" {
                  Pay(Order { Status: OrderStatus.Draft, PaidAmount: 0 }, 1, 5) is { Status: OrderStatus.Paid, PaidAmount: 5 }
                  Pay(Order { Status: OrderStatus.Draft, PaidAmount: 0 }, 10, 5) is { Status: OrderStatus.Shipped, PaidAmount: 5 }
                }
              }
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(lifecycle), TrulicParser.Parse(order)]);
        Assert.DoesNotContain(analysis.ModuleDiagnostics, d => d.Diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void ADecoratingBlock_InAnotherModule_AnalysesClean_WhenItImportsWhatTheUnionsClausesName()
    {
        var analysis = SemanticAnalyzer.Analyze(
            [TrulicParser.Parse(LifecycleModule), TrulicParser.Parse(OrderModule("OrderStatus, Stamp, StampError"))]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void ADecoratingBlock_RejectingAnotherErrorUnionThanItsUnion_IsTRULIC2056_NamingTheUnions()
    {
        // F2: one error channel per block. The union's transitions reject
        // StampError, so the shape's clauses may not reject OrderError.
        var source = Order(Clauses)
            .Replace("error OrderError {", "error StampError {\n  BadStamp\n}\n\nerror OrderError {", StringComparison.Ordinal)
            .Replace("Pay: Draft => Paid", "Pay(at: Integer): Draft => Paid\n      check at > 0 rejects StampError.BadStamp", StringComparison.Ordinal)
            .Replace("Pay(Draft) is Paid", "Pay(Draft, 1) is Paid\n      Pay(Draft, 0) rejects StampError.BadStamp", StringComparison.Ordinal)
            .Replace("Pay(Order.Fresh, 5)", "Pay(Order.Fresh, 1, 5)", StringComparison.Ordinal)
            .Replace("Pay(Order.Fresh, 4)", "Pay(Order.Fresh, 1, 4)", StringComparison.Ordinal);

        var hit = Assert.Single(Errors(source));
        Assert.Equal(DiagnosticCodes.MixedTransitionRejectionUnions, hit.Code);
        Assert.Equal(
            "the `transitions on Status` block of shape 'Order' rejects OrderError, but union 'OrderStatus' rejects StampError "
                + "in the transitions the block takes over; a transition block rejects a single error union, so its helpers "
                + "share one typed error channel",
            hit.Message);
        Assert.Equal(Array.FindIndex(source.ReplaceLineEndings("\n").Split('\n'), line => line.Contains("check amount == Total", StringComparison.Ordinal)) + 1,
            hit.Location.Line);
    }

    [Theory]
    [InlineData("init Draft")]
    [InlineData("Open: init => Draft")]
    public void ADecoratingBlock_HasItsUnionsEntry_SoItsFinalStatesAreTheUnions(string entry)
    {
        // F5: `Found` is entered by an arrow but no route from the entry
        // reaches it, so it is not final on the union, and not on the shape.
        var source = $$"""
            module Test.Entry

            union OrderStatus {
              Draft
              Paid
              Lost
              Found

              transitions {
                {{entry}}
                Pay: Draft => Paid
                Recover: Lost => Found
              }
            }

            shape Order {
              Status: OrderStatus

              transitions on Status { }
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        // The union reports its unreachable states; the shape, whose graph
        // is the union's, does not repeat them.
        Assert.All(analysis.Diagnostics.Where(d => d.Code == DiagnosticCodes.UnreachableState),
            d => Assert.Contains("union 'OrderStatus'", d.Message, StringComparison.Ordinal));

        var declarations = analysis.Modules[0].Declarations;
        var union = declarations.OfType<UnionDecl>().Single();
        var shape = declarations.OfType<ShapeDecl>().Single().Transitions!;
        Assert.Equal(["Paid"], TransitionGraph.Of(union.Transitions!, union).FinalStates);
        Assert.Equal(["Paid"], TransitionGraph.Of(shape, union).FinalStates);
        Assert.Equal(["Draft"], TransitionGraph.Of(shape, union).StartStates);
    }

    [Fact]
    public void AClauseOnATwoArrowTransition_IsMutatedOnEveryArrow()
    {
        // F3: the shape's `check` stands on both arrows of `Pay`; the one
        // variant that edits it edits both copies.
        var source = Order(Clauses)
            .Replace("Pay: Draft => Paid", "Pay(at: Integer) {\n      Draft => Shipped when at > 9\n      Draft => Paid\n    }", StringComparison.Ordinal)
            .Replace("Pay(Draft) is Paid", "Pay(Draft, 10) is Shipped\n      Pay(Draft, 1) is Paid", StringComparison.Ordinal)
            .Replace("Pay(Order.Fresh, 5)", "Pay(Order.Fresh, 1, 5)", StringComparison.Ordinal)
            .Replace("Pay(Order.Fresh, 4)", "Pay(Order.Fresh, 1, 4)", StringComparison.Ordinal);
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var variants = MutationVariantGenerator.Generate(analysis.Modules[0], analysis.Modules);
        var relational = Assert.Single(variants, v => v.TargetFqn == "Test.Decorated.Order" && v.Op == MutationOp.RelationalSwap);
        var pay = relational.Module.Declarations.OfType<ShapeDecl>().Single().Transitions!.Entries[0];
        Assert.Equal(2, pay.Arrows.Count);
        Assert.All(pay.Arrows, arrow =>
            Assert.NotEqual("==", Assert.IsType<BinaryExpr>(arrow.Checks[0].Condition).Operator));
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
        Assert.Equal(Array.LastIndexOf(source.ReplaceLineEndings("\n").Split('\n'), "  Status: OrderStatus") + 1, hint.Location.Line);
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
    /// <summary>
    /// A decorating block in another module over a union with type cases
    /// (#744 with #1241, D8; Codex on ef640db8): the union's arrow
    /// <c>Go: Idle =&gt; Card { Number: 1 }</c> enters its type case, which
    /// the union's module's typed table reads. The shape's module inherits
    /// the arrow, and its graph checks read the same table, so the target is
    /// no unrecognised state there.
    /// </summary>
    [Fact]
    public void ADecoratingBlock_InAnotherModule_ReadsTheCaseAnInheritedTargetEnters()
    {
        var seats = """
            module Cross.Seats

            shape Card {
              Number: Integer
            }

            union Seat(Card) {
              Idle
              Taken

              transitions {
                init Idle
                Go: Idle => Card { Number: 1 }
                Sit: Card => Taken

                verify "seat" {
                  Go(Idle) == Card { Number: 1 }
                  Sit(Card { Number: 1 }) == Taken
                }
              }
            }
            """;
        var booking = """
            module Cross.Booking

            import Cross.Seats { Seat, Card }

            shape Booking {
              State: Seat
              Count: Integer

              transitions on State {
                Go
                  with { Count: Count + 1 }

                verify "go" {
                  Go(Booking { State: Seat.Idle, Count: 0 }) is { Count: 1 }
                }
              }
            }
            """;

        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(seats), TrulicParser.Parse(booking)]);

        var errors = analysis.ModuleDiagnostics.Where(d => d.Diagnostic.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0,
            string.Join("\n", errors.Select(e => $"{e.ModuleName} {e.Diagnostic.Code} {e.Diagnostic.Location.Line}:{e.Diagnostic.Location.Column} {e.Diagnostic.Message}")));
    }
}
