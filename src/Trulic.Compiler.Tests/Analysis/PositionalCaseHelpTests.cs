using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// TRULIC2067's help (ADR-0013): where a record literal in the place of a
/// positional call or pattern builds the same case of the same instance, the
/// help writes it, keeping each argument and binder; written in place, it
/// analyzes. Elsewhere the help writes none.
/// </summary>
public class PositionalCaseHelpTests
{
    private const string OverloadedClause = """
        module Test

        error OrderError {
          Wrong(Got: Integer, Want: Integer)
        }

        union First {
          Item(A: Integer, B: Integer)
          Empty
        }

        union Second {
          Item({{X}}: Integer, {{Y}}: Integer)
          NoneItem
        }

        union OrderStatus {
          Draft
          Paid

          transitions {
            Pay(n: First): Draft => Paid
            Pay(n: Second, extra: Integer): Draft => Paid

            verify "lifecycle" {
              Pay(Draft, First.Item { A: 1, B: 2 }) is Paid
            }

            verify "lifecycle with extra" {
              Pay(Draft, Second.Item { {{X}}: 1, {{Y}}: 2 }, 0) is Paid
            }
          }
        }

        shape Order {
          Status: OrderStatus
          Total: Integer

          example Fresh {
            Status: OrderStatus.Draft
            Total: 5
          }

          transitions on Status {
            Pay
              check (match n { Item(a, b) => a == b, _ => true }) rejects OrderError.Wrong { Got: 0, Want: 1 }
          }
        }
        """;

    /// <summary>The record literal keeps each argument and a whole-case binder
    /// as written: a <c>?:</c> argument, a grouped one, and <c>rect</c> in
    /// <c>Rect rect(w, h)</c>. The help writes the same literal, which parses
    /// and analyzes in the call's place.</summary>
    [Theory]
    [InlineData("Rect(n > 0 ? n : 0, 2)", "Rect { W: n > 0 ? n : 0, H: 2 }")]
    [InlineData("Rect((n + 1) * 2, n)", "Rect { W: (n + 1) * 2, H: n }")]
    [InlineData("Fig.Rect((n + 1) * 2, n)", "Fig.Rect { W: (n + 1) * 2, H: n }")]
    [InlineData("Rect rect(w, h)", "Rect rect { W: w, H: h }")]
    [InlineData("Fig.Rect rect(w, h)", "Fig.Rect rect { W: w, H: h }")]
    public void TheRecordLiteral_KeepsEachArgumentAndBinder(string value, string record)
    {
        var body = value.Contains(" rect(", StringComparison.Ordinal)
            ? $"pure Area(s: Fig): Integer {{\n  return match s {{\n    {value} => w * h + rect.H,\n    Dot => 0,\n  }}\n}}"
            : $"pure F(n: Integer): Fig {{\n  return {value}\n}}";
        var source = "module Test\nunion Fig {\n  Rect(W: Integer, H: Integer)\n  Dot\n}\n" + body + "\n";
        Assert.Equal("write `" + record + "`", Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Code == DiagnosticCodes.PositionalVariantConstruction).Help);
        var output = source.Replace(value, record, StringComparison.Ordinal);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([TrulicParser.Parse(output)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal));
    }

    /// <summary>A bare positional case of the module's own union gets the
    /// help's literal in a transition's source pattern and a fact's head, in
    /// a <c>forall</c>'s <c>where</c>, inside a <c>rejects</c> value and head,
    /// in a decorating clause, a tag and beside type arguments. With the
    /// literal in place, the module analyzes clean.</summary>
    [Theory]
    [InlineData("source", "Checking(r, n)", "Checking { Rid: r, Nights: n }")]
    [InlineData("fact", "Adjusted(a, r)", "Adjusted { Amount: a, Reason: r }")]
    [InlineData("where", "Rect(k, k)", "Rect { W: k, H: k }")]
    [InlineData("rejects", "Rect(1, 2)", "Rect { W: 1, H: 2 }")]
    [InlineData("rejects head", "Bad(1, 2)", "Bad { W: 1, H: 2 }")]
    [InlineData("decorating clause", "OrderError.Wrong(amount, Total)", "OrderError.Wrong { Got: amount, Want: Total }")]
    [InlineData("tagged", "Rect(1, 2)", "Rect { W: 1, H: 2 }")]
    [InlineData("type arguments", "Rect(Pair<Integer, String> { A: n, B: \"x\" }, n)", "Rect { W: Pair<Integer, String> { A: n, B: \"x\" }, H: n }")]
    public void ABarePositionalCaseInAPatternOrClaim_GetsTheLiteral(string position, string value, string record)
    {
        var source = position switch
        {
            "source" => """
                module Test
                union Room {
                  Free
                  Booking(Rid: Integer)
                  Checking(Rid: Integer, Nights: Integer)

                  transitions {
                    init Free
                    Book(rid: Integer): Free => Booking(rid)
                    Check(n: Integer): Booking(rid) => Checking { Rid: rid, Nights: n }
                    Leave: Checking(r, n) => Free

                    verify "v" {
                      Book(Free, 7) == Booking(7)
                      Check(Booking(7), 2) == Checking { Rid: 7, Nights: 2 }
                      Leave(Checking { Rid: 7, Nights: 2 }) == Free
                    }
                  }
                }
                """,
            "fact" => """
                module Test
                union Pay {
                  Captured(Amount: Integer)
                  Adjusted(Amount: Integer, Reason: String)
                  Voided
                }
                shape Ledger {
                  Total: Integer
                  Count: Integer

                  transitions {
                    init { Total: 0, Count: 0 }
                    Pay {
                      Captured(amount): _ => with { Total: Total + amount }
                      Adjusted(a, r): _ => with { Total: Total + a, Count: Count + 1 }
                      Voided: _ => with { Total: 0 }
                    }

                    verify "ledger" {
                      [Pay.Captured(5), Pay.Adjusted { Amount: 2, Reason: "fee" }] is { Total: 7, Count: 1 }
                      [Pay.Captured(5), Pay.Voided] is { Total: 0, Count: 0 }
                    }
                  }
                }
                """,
            "where" => """
                module Test
                union Fig {
                  Rect(W: Integer, H: Integer)
                  Dot
                }
                pure F(n: Integer): Fig
                {
                  return Fig.Rect { W: n, H: n }

                  verify "f" { (1) == Fig.Rect { W: 1, H: 1 } }
                  verify "all" forall (k: Integer) where Rect(k, k) != Fig.Dot {
                    (k) == Fig.Rect { W: k, H: k }
                  }
                }
                """,
            "rejects head" => """
                module Test
                error RequestError {
                  Bad(W: Integer, H: Integer)
                }
                pure F(n: Integer): Integer
                  rejects RequestError
                  check n > 0 rejects RequestError.Bad { W: 1, H: 2 }
                {
                  return n

                  verify "f" {
                    (0) rejects Bad(1, 2)
                    (1) == 1
                  }
                }
                """,
            "decorating clause" => """
                module Test

                error OrderError {
                  Wrong(Got: Integer, Want: Integer)
                }

                union OrderStatus {
                  Draft
                  Paid

                  transitions {
                    Pay: Draft => Paid

                    verify "lifecycle" {
                      Pay(Draft) is Paid
                    }
                  }
                }

                shape Order {
                  Status: OrderStatus
                  Total: Integer

                  example Fresh {
                    Status: OrderStatus.Draft
                    Total: 5
                  }

                  transitions on Status {
                    Pay(amount: Integer)
                      check amount == Total rejects OrderError.Wrong(amount, Total)
                  }
                }
                """,
            "tagged" => """
                module Test

                union Fig {
                  Rect(W: Integer, H: Integer)
                  Dot
                }

                tag Marked {
                  Ok: Boolean
                }

                pure F(n: Integer): Integer
                {
                  return n

                  verify "tagged" {
                    (1) is 1 tagged [@Marked(Ok: Rect(1, 2) == Fig.Dot)]
                  }
                }
                """,
            "type arguments" => """
                module Test
                shape Pair<A, B> {
                  A: A
                  B: B
                }
                union Fig {
                  Rect(W: Pair<Integer, String>, H: Integer)
                  Dot
                }
                pure F(n: Integer): Fig
                {
                  return Rect(Pair<Integer, String> { A: n, B: "x" }, n)

                  verify "f" { (2) == Fig.Rect { W: Pair<Integer, String> { A: 2, B: "x" }, H: 2 } }
                }
                """,
            _ => """
                module Test
                union Fig {
                  Rect(W: Integer, H: Integer)
                  Dot
                }
                error Bad {
                  Wrap(F: Fig)
                }
                pure F(n: Integer): Integer rejects Bad
                {
                  if (n == 0) {
                    reject Wrap(Fig.Rect { W: 1, H: 2 })
                  }
                  return n

                  verify "r" {
                    (0) rejects Wrap(Rect(1, 2))
                  }
                }
                """,
        };
        Assert.Equal("write `" + record + "`", Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Code == DiagnosticCodes.PositionalVariantConstruction).Help);
        var output = source.Replace(value, record, StringComparison.Ordinal);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([TrulicParser.Parse(output)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal));
    }

    /// <summary>A decorating clause stands on each overload's arrow, where a
    /// positional pattern can name a different case: `Item(a, b)` is
    /// `First.Item { A, B }` on one overload and `Second.Item { X, Y }` on the
    /// other. No one literal holds on both, so the help names none; with the
    /// same fields on both, it writes the one literal.</summary>
    [Theory]
    [InlineData("X", "Y", null)]
    [InlineData("A", "B", "Item { A: a, B: b }")]
    public void AClauseSharedByOverloads_IsRepairedOnlyWithOneLiteralForAll(string first, string second, string? record)
    {
        var source = OverloadedClause.Replace("{{X}}", first, StringComparison.Ordinal).Replace("{{Y}}", second, StringComparison.Ordinal);
        var helps = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.PositionalVariantConstruction).Select(d => d.Help).Distinct().ToList();
        Assert.Equal([record is null ? null : "write `" + record + "`"], helps);
        var output = record is null ? source : source.Replace("Item(a, b)", record, StringComparison.Ordinal);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([TrulicParser.Parse(output)]).Diagnostics,
            d => d.Code == DiagnosticCodes.InvalidVariantConstructionField);
    }

    /// <summary>A literal that names its case but holds another literal's
    /// error keeps its own spelling: beside `shape Box`, `Box(n, n)` is
    /// written under its owner, and `Rect(Take(w), n)`, which reads the box,
    /// stays bare.</summary>
    [Theory]
    [InlineData("""
        module Test
        shape Box {
          Z: String
          Q: Integer
        }
        union Fig {
          Rect(W: Integer, H: Integer)
          Dot
        }
        union Wrap {
          Box(X: Integer, Y: Integer)
          Empty
        }
        private pure Take(w: Wrap): Integer {
          return match w {
            Wrap.Box { X: x, Y: y } => x + y,
            Wrap.Empty => 0,
          }
        }
        pure F(n: Integer): Fig
        {
          let w = Box(n, n)
          return Rect(Take(w), n)

          verify "f" { (2) == Fig.Rect { W: 4, H: 2 } }
        }
        """, "Rect { W: Take(w), H: n }")]
    [InlineData("""
        module Test
        shape Inner {
          X: Integer
        }
        union Fig {
          Inner(W: Integer, H: Integer)
          Outer(A: Fig, B: Integer)
          Dot
        }
        pure F(n: Integer): Fig
        {
          return Outer(Inner(n, 2), 3)

          verify "f" { (1) == Fig.Outer { A: Fig.Inner { W: 1, H: 2 }, B: 3 } }
        }
        """, "Outer { A: Inner(n, 2), B: 3 }")]
    [InlineData("""
        module Test
        shape Box {
          A: String
          B: Integer
        }
        union Fig1 {
          Rect(W: Integer, H: Integer)
          Dot
        }
        union Fig2 {
          Rect(W: Integer, H: Integer)
          Dot
        }
        union Wrap {
          Box(A: Fig1, B: Integer)
          Empty
        }
        pure F(n: Integer): Wrap
        {
          return Box(Rect(n, n), n)

          verify "f" { (2) == Wrap.Box { A: Fig1.Rect { W: 2, H: 2 }, B: 2 } }
        }
        """, "Rect { W: n, H: n }")]
    public void ALiteralBesideANeighboursNamesake_KeepsItsOwnSpelling(string source, string record)
    {
        Assert.Contains("write `" + record + "`", SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.PositionalVariantConstruction).Select(d => d.Help));
    }

    /// <summary>A decorating clause's pattern that one overload reads as a
    /// two-field case and another as a one-field case has no literal that
    /// holds on both: no help.</summary>
    [Fact]
    public void AClauseSharedByOverloadsOfOtherArities_GetsNoLiteral()
    {
        var source = OverloadedClause
            .Replace("Item({{X}}: Integer, {{Y}}: Integer)", "Item(X: Integer)", StringComparison.Ordinal)
            .Replace("Second.Item { {{X}}: 1, {{Y}}: 2 }", "Second.Item(1)", StringComparison.Ordinal);
        Assert.All(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.PositionalVariantConstruction), d => Assert.Null(d.Help));
    }

    /// <summary>A decorating block's own transition parameter is the block's
    /// to repair. The corrected literal still needs the attribute check.</summary>
    [Fact]
    public void ADecoratingBlocksOwnParameterTag_GetsTheLiteral()
    {
        const string source = """
            module Test

            union Fig {
              Rect(W: Integer, H: Integer)
              Dot
            }

            tag Marked {
              Ok: Boolean
            }

            error OrderError {
              Bad
            }

            union Status {
              Draft
              Paid

              transitions {
                Pay(x: Integer): Draft => Paid
              }
            }

            shape Order {
              Status: Status
              Total: Integer

              transitions on Status {
                Pay(extra: @Marked(Ok: Rect(1, 2) == Fig.Dot) Integer)
                  check x + extra > 0 rejects OrderError.Bad
              }
            }
            """;
        Assert.Equal("write `Rect { W: 1, H: 2 }`", Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Code == DiagnosticCodes.PositionalVariantConstruction).Help);
        var corrected = source.Replace("Rect(1, 2)", "Rect { W: 1, H: 2 }", StringComparison.Ordinal);
        var error = Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(corrected)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal));
        Assert.Equal((DiagnosticCodes.TagAttributeConstant, 30, 28), (error.Code, error.Location.Line, error.Location.Column));
    }

    /// <summary>A lambda is no field value of a record literal, so a
    /// positional case holding one gets no literal: the help names none.</summary>
    [Fact]
    public void ALambdaArgument_GetsNoLiteral()
    {
        var source = "module Test\nunion Fig {\n  Rect(W: Integer, H: Integer)\n  Dot\n}\nprivate pure F(n: Integer): Fig { return Rect(x => x, n) }\n";
        Assert.Null(Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Code == DiagnosticCodes.PositionalVariantConstruction).Help);
    }

    /// <summary>A bare positional case of the module's own union gets the
    /// help's literal outside code too: in a row's input and expected value,
    /// in an <c>is { … }</c> item and in an example. With the literal in
    /// place, the module analyzes clean.</summary>
    [Theory]
    [InlineData("input")]
    [InlineData("expected")]
    [InlineData("is")]
    [InlineData("example")]
    public void ABarePositionalCaseOutsideCode_GetsTheLiteral(string position)
    {
        string At(string here, string value) => position == here ? "Pair(1, 2)" : value;
        var source = $$"""
            module Test
            union Status {
              Pair(X: Integer, Y: Integer)
              Done
            }
            shape M {
              St: Status
              example One {
                St: {{At("example", "Status.Done")}}
              }
            }
            pure F(s: Status): M
            {
              return M { St: s }

              verify "f" {
                ({{At("input", "Status.Done")}}) == M { St: Status.Done }
                (Status.Pair { X: 1, Y: 2 }) == M { St: {{At("expected", "Status.Pair { X: 1, Y: 2 }")}} }
                (Status.Pair { X: 1, Y: 2 }) is { St: {{At("is", "Status.Pair { X: 1, Y: 2 }")}} }
              }
            }
            """;
        const string record = "Pair { X: 1, Y: 2 }";
        Assert.Equal("write `" + record + "`", Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Code == DiagnosticCodes.PositionalVariantConstruction).Help);
        var output = source.Replace("Pair(1, 2)", record, StringComparison.Ordinal);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([TrulicParser.Parse(output)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal));
    }

    /// <summary>A positional pattern beside a shape of the case's name gets
    /// the case's record pattern with its binders kept, and with it in place
    /// the module analyzes clean. A bare record pattern is read against the
    /// subject's union, so it stays bare.</summary>
    [Theory]
    [InlineData("Rect(w, h)", "Rect { Width: w, Height: h }")]
    [InlineData("Shape.Rect(w, h)", "Shape.Rect { Width: w, Height: h }")]
    public void APositionalPatternBesideASameNamedShape_GetsTheCasesRecordPattern(string pattern, string record)
    {
        var source = $$"""
            module Test
            union Shape {
              Rect(Width: Integer, Height: Integer)
              Dot
            }
            shape Rect {
              Width: Integer
              Height: Integer
            }
            pure Area(s: Shape): Integer {
              return match s {
                {{pattern}} => w * h,
                Dot => 0,
              }
            }
            """;
        Assert.Equal("write `" + record + "`", Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Code == DiagnosticCodes.PositionalVariantConstruction).Help);
        var output = source.Replace(pattern, record, StringComparison.Ordinal);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([TrulicParser.Parse(output)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal));
    }

    /// <summary>A decorating clause lends one written check to each overload
    /// of its arrow, so one place holds a copy per overload. The copies of
    /// the inner `Box(1, 2)` share one span and none encloses another: they
    /// retry the bare spelling together after the outer `Over` fails, and the
    /// help writes that spelling, which clears the inner TRULIC2067.</summary>
    [Fact]
    public void CopiesOfOneNestedCall_RetryTheirHeadTogether()
    {
        const string source = """
            module App
            error RuleError {
              Bad
            }
            shape Over {
              A: String
              B: Integer
            }
            union Wrap1 {
              Box(A: Integer, B: Integer)
              Empty
            }
            union Wrap2 {
              Box(A: Integer, B: Integer)
              Empty
            }
            union First {
              Over(A: Wrap1, B: Integer)
              Empty
            }
            union Second {
              Over(A: Wrap2, B: Integer)
              Empty
            }
            union Status {
              Draft
              Paid
              transitions {
                Pay(n: First): Draft => Paid
                Pay(n: Second, extra: Integer): Draft => Paid
              }
            }
            shape Order {
              State: Status
              transitions on State {
                Pay
                  check n == Over(Box(1, 2), 3) rejects RuleError.Bad
              }
            }
            """;
        static Diagnostic[] Positional(string text) => [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(text)]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.PositionalVariantConstruction)];
        Assert.Contains(Positional(source), d => d.Help == "write `Box { A: 1, B: 2 }`");
        var output = source.Replace("Box(1, 2)", "Box { A: 1, B: 2 }", StringComparison.Ordinal);
        Assert.DoesNotContain(Positional(output), d => d.Message.Contains("Box", StringComparison.Ordinal));
    }

    /// <summary>A whole-case binder written after the pattern's arguments
    /// (`Rect(w, h) rect`) keeps its name in the help's record pattern, and
    /// with it in place the module analyzes clean.</summary>
    [Fact]
    public void ATrailingWholeCaseBinder_KeepsItsNameInTheLiteral()
    {
        const string source = """
            module Test
            union Fig {
              Rect(W: Integer, H: Integer)
              Dot
            }
            pure Area(s: Fig): Integer {
              return match s {
                Rect(w, h) rect => w * h + rect.H,
                Dot => 0,
              }
            }
            """;
        Assert.Equal("write `Rect rect { W: w, H: h }`", Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Code == DiagnosticCodes.PositionalVariantConstruction).Help);
        var output = source.Replace("Rect(w, h) rect", "Rect rect { W: w, H: h }", StringComparison.Ordinal);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([TrulicParser.Parse(output)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && !d.Code.StartsWith("TRULIC3", StringComparison.Ordinal));
    }
}
