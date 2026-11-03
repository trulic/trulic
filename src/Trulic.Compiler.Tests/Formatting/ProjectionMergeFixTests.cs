using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// <c>trulic compile fix</c> over the retired <c>projection</c> (#744, D4 A):
/// a projection merges into the shape of its name in the same module, as its
/// whole-record <c>transitions</c> block, and is left as written, with the
/// reason, when it cannot. Each output is pinned whole, analyses clean, and
/// a second run changes nothing.
/// </summary>
public class ProjectionMergeFixTests
{
    private static ProjectionMergeRewriter.RewriteResult Rewrite(string source) =>
        ProjectionMergeRewriter.Rewrite(source.Replace("\r\n", "\n", StringComparison.Ordinal));

    private static string Fix(string source)
    {
        var rewritten = Rewrite(source);
        Assert.NotNull(rewritten.Output);
        return Formatter.FormatOrThrow(rewritten.Output!, new FormattingOptions(100, IndentStyle.Spaces2));
    }

    private const string Dashboard = """
        module M

        union OrderEvent {
          Submitted
          PaymentCaptured(Amount: Integer)
          Reserved
        }

        shape Dashboard {
          OrdersSubmitted: Integer
          TotalPaid: Integer
        }

        projection Dashboard handles OrderEvent {
          init {
            OrdersSubmitted: 0,
            TotalPaid: 0,
          }

          when Submitted(evt) {
            return state with { OrdersSubmitted: state.OrdersSubmitted + 1 };
          }

          when PaymentCaptured(evt) {
            return state with { TotalPaid: state.TotalPaid + evt.Amount };
          }

          when Reserved(evt) {
            return state;
          }

          /// The fold of a day.
          verify "a day" {
            [OrderEvent.Submitted, OrderEvent.PaymentCaptured(5)] is { OrdersSubmitted: 1, TotalPaid: 5 }
          }
        }

        pure Paid(d: Dashboard): Integer
          verify "paid" {
            (Dashboard { OrdersSubmitted: 0, TotalPaid: 3 }) == 3
          }
        {
          return d.TotalPaid;
        }
        """;

    /// <summary>
    /// A merge is checked against the system the next compile reads: every
    /// merge accepted before it, in this module and in the modules before
    /// it, already written in (#744 PR 4, review N10).
    /// </summary>
    [Fact]
    public void AMergeIsChecked_AgainstTheSystemWithEveryEarlierMergeIn()
    {
        var systems = new List<IReadOnlyList<Trulic.Compiler.Ast.ModuleDecl>>();
        var results = ProjectionMergeRewriter.Rewrite(
            [Dashboard.Replace("module M", "module A", StringComparison.Ordinal),
                Dashboard.Replace("module M", "module B", StringComparison.Ordinal)],
            config: null, paths: null, configDirectory: null, analysed: systems.Add);

        Assert.Equal([1, 1], results.Select(result => result.Applied));
        static bool HasProjection(Trulic.Compiler.Ast.ModuleDecl module) =>
            module.Declarations.OfType<Trulic.Compiler.Ast.ProjectionDecl>().Any();
        var checksOfB = systems.Where(system => !HasProjection(system[1])).ToList();
        Assert.NotEmpty(checksOfB);
        Assert.All(checksOfB, system => Assert.False(HasProjection(system[0]), "module A is merged when B's merge is checked"));
    }

    [Fact]
    public void AProjection_MergesIntoItsShape_AsAWholeRecordBlock()
    {
        var fixedOnce = Fix(Dashboard);

        Assert.Equal("""
            module M

            union OrderEvent {
              Submitted
              PaymentCaptured(Amount: Integer)
              Reserved
            }

            shape Dashboard {
              OrdersSubmitted: Integer
              TotalPaid: Integer

              transitions {
                init { OrdersSubmitted: 0, TotalPaid: 0 }
                OrderEvent {
                  Submitted: _ => with { OrdersSubmitted: OrdersSubmitted + 1 }
                  PaymentCaptured evt: _ => with { TotalPaid: TotalPaid + evt.Amount }
                  Reserved: _ => unchanged
                }

                /// The fold of a day.
                verify "a day" {
                  [OrderEvent.Submitted, OrderEvent.PaymentCaptured(5)] is { OrdersSubmitted: 1, TotalPaid: 5 }
                }
              }
            }

            pure Paid(d: Dashboard): Integer
              verify "paid" {
                (Dashboard { OrdersSubmitted: 0, TotalPaid: 3 }) == 3
              }
            {
              return d.TotalPaid;
            }

            """.Replace("\r\n", "\n", StringComparison.Ordinal), fixedOnce);
        Assert.Equal(1, Rewrite(Dashboard).Applied);
        Assert.Equal(fixedOnce, Fix(fixedOnce));
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([TrulicParser.Parse(fixedOnce)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>
    /// A <c>rejects</c> row in a projection without a contract would merge
    /// into a group that declares no <c>rejects</c>, where the row is
    /// TRULIC2007 (UndeclaredRejection). The merge is checked by analysing
    /// the merged module, so the projection is left as written and that error
    /// is the reason (review B4: <c>compile fix</c> never writes code the next
    /// compile refuses).
    /// </summary>
    [Fact]
    public void AProjectionsRejectsRowWithoutAContract_IsLeftAsWritten_NamingTheUndeclaredRejection()
    {
        var source = Dashboard.Replace("\r\n", "\n", StringComparison.Ordinal)
            .ReplaceOnce("module M\n", "module M\n\nerror DashError {\n  Late\n}\n")
            .ReplaceOnce("""
                    [OrderEvent.Submitted, OrderEvent.PaymentCaptured(5)] is { OrdersSubmitted: 1, TotalPaid: 5 }
                """.ReplaceLineEndings("\n").TrimEnd('\n'), """
                    [OrderEvent.Submitted, OrderEvent.PaymentCaptured(5)] is { OrdersSubmitted: 1, TotalPaid: 5 }
                    [OrderEvent.Reserved] rejects DashError.Late
                """.ReplaceLineEndings("\n").TrimEnd('\n'));

        var result = Rewrite(source);

        Assert.Equal(source, result.Output);
        Assert.Equal(0, result.Applied);
        var reason = Assert.Single(result.Refused);
        Assert.StartsWith(
            $"projection 'Dashboard': merged, the next compile would refuse it: {DiagnosticCodes.UndeclaredRejection} ",
            reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("shape Dashboard {\n  OrdersSubmitted: Integer\n  TotalPaid: Integer\n}\n", "",
        "projection 'Dashboard': this module declares no `shape Dashboard` to merge it into")]
    [InlineData("  TotalPaid: Integer\n}", "  TotalPaid: Integer\n\n  transitions {\n    Reset: _ => with { TotalPaid: 0 }\n  }\n}",
        "projection 'Dashboard': `shape Dashboard` already has a `transitions` block")]
    [InlineData("return state;", "let s = state;\n    return s;",
        "projection 'Dashboard': the handler for 'Reserved' is not `return state;` or `return state with { ... };`, " +
            "so it has no arrow to become; write it as a fact by hand")]
    [InlineData("when Reserved(evt) {", "// nothing to count\n  when Reserved(evt) {",
        "projection 'Dashboard': a comment outside its verify blocks would be lost; move it, then run `compile fix` again")]
    [InlineData("return state with { TotalPaid: state.TotalPaid + evt.Amount };",
        "return state with { TotalPaid: Total(state) + evt.Amount };",
        "projection 'Dashboard': the handler for 'PaymentCaptured' is not `return state;` or `return state with { ... };`, " +
            "so it has no arrow to become; write it as a fact by hand")]
    public void AProjectionThatCannotMerge_IsLeftAsWritten_WithTheReason(string from, string to, string reason)
    {
        var source = Dashboard.Replace("\r\n", "\n", StringComparison.Ordinal).Replace(from, to, StringComparison.Ordinal);

        var result = Rewrite(source);

        Assert.Equal(source, result.Output);
        Assert.Equal(0, result.Applied);
        Assert.Equal([reason], result.Refused);
    }
    private static string Tally(string count, string row) => $$"""
        module M

        shape Line {
          Count: Integer
        }

        union Ev {
          Added(Lines: List<Line>, Prior: Option<Line>, Extra: Option<Integer>, Bonus: Integer)
        }

        shape Tally {
          Count: Integer
        }

        projection Tally handles Ev {
          init {
            Count: 0,
          }

          when Added(evt) {
            return state with { Count: {{count}} };
          }

          verify "added" {
            {{row}}
          }
        }
        """;

    /// <summary>
    /// <c>state.Field</c> becomes <c>Field</c> only where <c>state</c> is the
    /// accumulator. A lambda parameter, a match binding or a <c>let</c> named
    /// <c>state</c> shadows it, and a read of that binding is left as written:
    /// rewritten, it would read the record's field and still compile,
    /// computing something else (Codex P2 on #1269 at c9e44713). The shared
    /// binder (<c>BoundSites</c>) tells the two apart.
    /// </summary>
    [Theory]
    [InlineData(
        "state.Count + evt.Lines.sum(state => state.Count)",
        "[Ev.Added { Lines: [Line { Count: 2 }], Prior: None, Extra: None, Bonus: 0 }] is { Count: 2 }",
        "Added evt: _ => with { Count: Count + evt.Lines.sum(state => state.Count) }")]
    [InlineData(
        "match evt.Prior { Some(state) => state.Count, None => state.Count }",
        "[Ev.Added { Lines: [], Prior: Some(Line { Count: 3 }), Extra: None, Bonus: 0 }] is { Count: 3 }",
        "Added evt: _ => with { Count: match evt.Prior { Some(state) => state.Count, None => Count } }")]
    public void AStateReadUnderABindingNamedState_IsLeftAsWritten(string count, string row, string fact)
    {
        var source = Tally(count, row);
        var result = Rewrite(source);
        Assert.Equal([], result.Refused);
        Assert.Equal(1, result.Applied);
        Assert.Contains(fact, result.Output, StringComparison.Ordinal);

        var fixedOnce = Fix(source);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([TrulicParser.Parse(fixedOnce)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(fixedOnce, Fix(fixedOnce));
    }

    /// <summary>
    /// A <c>let</c> named <c>state</c> shadows the accumulator for the rest of
    /// the handler. A <c>let</c> is a statement, and an arrow is one
    /// expression: a lambda's body is an expression and a block-bodied arm is
    /// refused in an expression <c>match</c> (TRULIC2050), so a <c>let</c> is
    /// never inside the <c>with</c> the merge rewrites. A handler that binds
    /// one is two statements, and is left as written with the reason, its
    /// <c>state.Count</c> reads untouched.
    /// </summary>
    [Fact]
    public void AHandlerWithALetNamedState_IsLeftAsWritten_WithTheReason()
    {
        var source = Tally("state.Count", "[Ev.Added { Lines: [], Prior: None, Extra: None, Bonus: 4 }] is { Count: 4 }")
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace(
                "return state with { Count: state.Count };",
                "let state = Line { Count: state.Count + evt.Bonus };\n    return Tally { Count: state.Count };",
                StringComparison.Ordinal);

        var result = Rewrite(source);

        Assert.Equal(source, result.Output);
        Assert.Equal(0, result.Applied);
        Assert.Equal(
            ["projection 'Tally': the handler for 'Added' is not `return state;` or `return state with { ... };`, " +
                "so it has no arrow to become; write it as a fact by hand"],
            result.Refused);
    }

    /// <summary>
    /// The same class the other way: a read of the accumulator whose field
    /// name a binding at the read takes would, written bare, read the
    /// binding. A value name starts lowercase (#1241, D16) and a field name
    /// is PascalCase, so no binding can take a field's name: <c>Some(Count)</c>
    /// names a case, which nothing declares. The merge the rewriter writes
    /// is checked like every other one, and that check refuses it, so the
    /// projection is left as written, with the reason.
    /// </summary>
    [Fact]
    public void AnAccumulatorReadWhoseFieldNameABindingTakes_IsLeftAsWritten_WithTheReason()
    {
        var source = Tally(
            "match evt.Extra { Some(Count) => state.Count + Count, None => state.Count }",
            "[Ev.Added { Lines: [], Prior: None, Extra: Some(2), Bonus: 0 }] is { Count: 2 }").Replace("\r\n", "\n", StringComparison.Ordinal);

        var result = Rewrite(source);

        Assert.Equal(source, result.Output);
        Assert.Equal(0, result.Applied);
        Assert.StartsWith("projection 'Tally': merged, the next compile would", Assert.Single(result.Refused), StringComparison.Ordinal);
    }
}
