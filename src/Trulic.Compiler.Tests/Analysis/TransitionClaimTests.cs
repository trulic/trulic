using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A <c>transitions</c> block's <c>verify … forall</c> claim (#744, R2.6): a
/// block states a claim about one transition, a row calls it with the state
/// and its arguments, a binding that writes no type takes the transition
/// parameter's or, for <c>state</c>, the host's, and a claim row cannot be a
/// <c>rejects</c> row. A row that calls no transition of the block, or passes
/// the wrong count, is refused at analysis, since a claim row is never
/// emitted for the host compiler to refuse. Each fire test has a silence test.
/// </summary>
public class TransitionClaimTests
{
    private static string Machine(string claims) => $$"""
        module Test.Claims

        error JobError {
          GaveUp
        }

        union Job {
          Candidate
          Failed
          Done

          transitions {
            Fail(attempts: Integer) {
              Candidate => Failed when attempts >= 3
                check attempts < 10 rejects JobError.GaveUp
              Candidate => Candidate
            }
            Finish: Candidate => Done

            verify "f" {
              Fail(Candidate, 3) == Failed
              Fail(Candidate, 0) == Candidate
              Fail(Candidate, 10) rejects JobError.GaveUp
              Fail(Done, 1) rejects NotAllowed
              Finish(Candidate) == Done
            }
        {{claims}}
          }
        }
        """;

    private static List<Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    private static Diagnostic ParseError(string source)
    {
        var (_, diagnostics) = TrulicParser.TryParse(source);
        return Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    private const string TwoClaims = """
            verify "three attempts fail a candidate" forall (state, attempts) where attempts >= 3 {
              Fail(state, attempts) == Failed
            }
            verify "finish ends a candidate" forall (state: Job) {
              Finish(state) == Done
            }
        """;

    [Fact]
    public void AClaimBlock_ParsesIntoTheTransitionsBlock_AndAnalysesClean()
    {
        var source = Machine(TwoClaims);
        var module = TrulicParser.Parse(source);
        var transitions = module.Declarations.OfType<UnionDecl>().Single().Transitions!;

        Assert.Equal(["three attempts fail a candidate", "finish ends a candidate"],
            transitions.ForallBlocks.Select(b => b.Name));
        var first = transitions.ForallBlocks[0];
        Assert.Equal(["state", "attempts"], first.Bindings.Select(b => b.Name));
        Assert.All(first.Bindings, b => Assert.Null(b.Type));
        Assert.NotNull(first.Where);
        Assert.Equal("Fail", TransitionClaims.RowEntryName(Assert.Single(first.Assertions)));
        Assert.Single(transitions.VerifyBlocks);
        Assert.Empty(Errors(source));
    }

    [Fact]
    public void AnUntypedBinding_TakesTheParametersType_OrForStateTheHosts()
    {
        var module = TrulicParser.Parse(Machine(TwoClaims));
        var transitions = module.Declarations.OfType<UnionDecl>().Single().Transitions!;
        var block = transitions.ForallBlocks[0];
        var entry = TransitionClaims.EntryOf(block, transitions);
        var host = TypeRef.Simple("Job");

        Assert.Equal("Fail", entry!.Name);
        Assert.Equal("Job", TransitionClaims.BindingType(block.Bindings[0], entry, host)!.Name);
        Assert.Equal("Integer", TransitionClaims.BindingType(block.Bindings[1], entry, host)!.Name);
        Assert.Null(TransitionClaims.BindingType(new ForallBinding("other", null, block.Location), entry, host));
    }

    [Fact]
    public void AClaimBlockWhoseRowsCallTwoTransitions_IsAParseError_AtTheSecond()
    {
        var error = ParseError(Machine("""
                verify "both" forall (state, attempts) {
                  Fail(state, attempts) == Failed
                  Finish(state) == Done
                }
            """));

        Assert.Equal(
            "a `verify … forall` block states a claim about one transition, and this row calls `Finish` after `Fail`",
            error.Message);
        Assert.Equal(new SourceLocation(29, 7), error.Location);
    }

    [Fact]
    public void ARejectsRowInAClaimBlock_IsAParseError()
    {
        var error = ParseError(Machine("""
                verify "gives up" forall (state, attempts) {
                  Fail(state, attempts) rejects JobError.GaveUp
                }
            """));

        Assert.StartsWith("a `rejects` row cannot sit inside a `forall` block", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ADocCommentOnAClaimBlock_IsAParseError()
    {
        var error = ParseError(Machine("""
                /// Three attempts fail.
                verify "three" forall (state, attempts) {
                  Fail(state, attempts) == Failed
                }
            """));

        Assert.Equal("a doc comment cannot describe a `verify … forall` block", error.Message);
    }

    [Fact]
    public void ARowThatCallsNoTransitionOfTheBlock_IsTRULIC2002_AtTheName()
    {
        var error = Assert.Single(Errors(Machine("""
                verify "retry" forall (state) {
                  Retry(state) == Candidate
                }
            """)));

        Assert.Equal(DiagnosticCodes.UndefinedSymbol, error.Code);
        Assert.Equal("`Retry` names no transition of union 'Job'", error.Message);
        Assert.Equal(new SourceLocation(28, 7), error.Location);
    }

    [Fact]
    public void ARowThatPassesTheWrongCount_IsTRULIC2128()
    {
        var error = Assert.Single(Errors(Machine("""
                verify "fail" forall (state) {
                  Fail(state) == Failed
                }
            """)));

        Assert.Equal(DiagnosticCodes.FunctionCallArity, error.Code);
        Assert.Equal("'Fail' takes 2 arguments (the state and 1 parameter), and this row passes 1.", error.Message);
    }

    [Fact]
    public void ABindingThatWritesAnUndeclaredType_IsTRULIC2001_AsInAFunctionsClaim()
    {
        var error = Assert.Single(Errors(Machine("""
                verify "finish" forall (state, w: Nothing) {
                  Finish(state) == Done
                }
            """)));

        Assert.Equal(DiagnosticCodes.UndefinedType, error.Code);
        Assert.Equal("Type 'Nothing' is not defined", error.Message);
    }

    [Fact]
    public void TwoClaimBlocksWithOneLabel_AreADuplicateLabel()
    {
        var duplicates = SemanticAnalyzer.Analyze([TrulicParser.Parse(Machine("""
                verify "finish" forall (state) {
                  Finish(state) == Done
                }
                verify "finish" forall (state) {
                  Finish(state) == Done
                }
            """))]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.DuplicateVerifyLabel)
            .ToList();

        // Each block that shares the label is named, as for a function's.
        Assert.Equal([27, 30], duplicates.Select(d => d.Location.Line).Order());
        Assert.All(duplicates, d => Assert.Contains("on the transitions of union `Job`", d.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void AGuardFollowedByWith_KeepsTheWithOnTheArrow()
    {
        var module = TrulicParser.Parse("""
            module Test.Claims

            union OrderStatus {
              Draft
              Paid
            }

            shape Order {
              Status: OrderStatus
              Total: Integer
              PaidAmount: Integer

              transitions on Status {
                Pay(amount: Integer) {
                  Draft => Paid when amount >= Total with { PaidAmount: amount }
                  Draft => Draft
                }

                verify "pay" {
                  Pay(Order { Status: OrderStatus.Draft, Total: 5, PaidAmount: 0 }, 5) is { Status: OrderStatus.Paid }
                  Pay(Order { Status: OrderStatus.Draft, Total: 5, PaidAmount: 0 }, 4) is { Status: OrderStatus.Draft }
                }
              }
            }
            """);
        var arrow = module.Declarations.OfType<ShapeDecl>().Single().Transitions!.Entries[0].Arrows[0];

        Assert.IsType<BinaryExpr>(arrow.Guard);
        Assert.Single(arrow.WithUpdates);
    }

    [Fact]
    public void TheFormatter_KeepsAClaimBlock_AndIsAFixedPoint()
    {
        var once = Formatter.FormatOrThrow(Machine(TwoClaims));
        var twice = Formatter.FormatOrThrow(once);

        Assert.Equal(once, twice, StringComparer.Ordinal);
        Assert.Contains(
            "verify \"three attempts fail a candidate\" forall (state, attempts) where attempts >= 3 {",
            once,
            StringComparison.Ordinal);
        Assert.Contains("verify \"finish ends a candidate\" forall (state: Job) {", once, StringComparison.Ordinal);
        Assert.Equal(2, TrulicParser.Parse(once).Declarations.OfType<UnionDecl>().Single().Transitions!.ForallBlocks.Count);
    }

    [Fact]
    public void AClaimOnTheSecondOverloadOfAName_IsAboutThatOverload()
    {
        // `Go(x)` comes before `Go(x, y)`: a claim whose rows pass the state
        // and two arguments is about `Go(x, y)`, and its bindings take that
        // overload's parameter types.
        var module = TrulicParser.Parse("""
            module Test.Overloaded

            union Light {
              Off
              On
              Dim

              transitions {
                Go(x: Integer): Off => On
                Go(x: Decimal, y: Integer): Off => Dim

                verify "go" {
                  Go(Off, 1) is On
                  Go(Off, 1.5, 2) is Dim
                }
                verify "two arguments dim" forall (state, x, y) {
                  Go(state, x, y) == Dim
                }
              }
            }
            """);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var transitions = module.Declarations.OfType<UnionDecl>().Single().Transitions!;
        var block = transitions.ForallBlocks.Single();
        var entry = TransitionClaims.EntryOf(block, transitions);
        Assert.Same(transitions.Entries[1], entry);
        Assert.Equal("Decimal", TransitionClaims.BindingType(block.Bindings[1], entry, TypeRef.Simple("Light"))!.Name);
    }

    [Fact]
    public void AClaimRowPassingACountNoOverloadTakes_IsTRULIC2128_NamingEachCount()
    {
        var error = Assert.Single(Errors("""
            module Test.Overloaded

            union Light {
              Off
              On
              Dim

              transitions {
                Go(x: Integer): Off => On
                Go(x: Integer, y: Integer): Off => Dim

                verify "go" {
                  Go(Off, 1) is On
                  Go(Off, 1, 2) is Dim
                }
                verify "four" forall (state, x, y, z) {
                  Go(state, x, y, z) == Dim
                }
              }
            }
            """));
        Assert.Equal(DiagnosticCodes.FunctionCallArity, error.Code);
        Assert.StartsWith("'Go' takes 2 or 3 arguments", error.Message, StringComparison.Ordinal);
    }
}
