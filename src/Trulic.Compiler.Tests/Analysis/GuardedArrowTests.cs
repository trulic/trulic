using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Guarded arrows (#744): <c>From =&gt; To when cond</c>, read top down, first
/// match wins. A chain over a listed source closes on an unguarded arrow or on
/// <c>otherwise rejects E.Member</c> (TRULIC2097 otherwise); an arrow an earlier
/// unguarded arrow already takes is unreachable (TRULIC2049); several creation
/// arrows are a chain when guarded (TRULIC2163 otherwise); and a guarded
/// transition owes a row per distinct target (TRULIC3001) and one for its
/// <c>otherwise</c> (TRULIC3002). Each fire test has a silence test.
/// </summary>
public class GuardedArrowTests
{
    private const string Header = """
        module Test.Guarded

        union FailureReason {
          Transient
          Permanent
        }

        error DeletionError {
          GaveUp
        }

        """;

    private static string Machine(string entries, string rows = "") => Header + $$"""
        union Deletion {
          Candidate
          Deleted
          Failed
          Manual

          transitions {
        {{entries}}
            verify "rows" {
        {{rows}}
            }
          }
        }
        """;

    private const string FailChain = """
            Fail(reason: FailureReason, attempts: Integer) {
              Candidate => Manual when reason == Permanent || attempts >= 3
              Candidate => Failed
            }
        """;

    private const string FailRows = """
              Fail(Candidate, Permanent, 1) == Manual
              Fail(Candidate, Transient, 2) == Failed
        """;

    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static List<Diagnostic> Coded(string source, string code) =>
        [.. Analyze(source).Where(d => d.Code == code)];

    private static TransitionEntry Entry(string source, string name) =>
        TrulicParser.Parse(source).Declarations.OfType<UnionDecl>()
            .Single(u => u.Transitions is not null).Transitions!.Entries.Single(e => e.Name == name);

    // ---- parse and format ----------------------------------------------

    [Fact]
    public void AGuard_ParsesAfterTheTarget_AndBeforeTheClauses()
    {
        var entry = Entry(Machine("""
                Fail(attempts: Integer) {
                  Candidate => Manual when attempts >= 3
                    check attempts < 100 rejects DeletionError.GaveUp
                  Candidate => Failed
                }
            """), "Fail");

        var guarded = entry.Arrows[0];
        var guard = Assert.IsType<BinaryExpr>(guarded.Guard);
        Assert.Equal(">=", guard.Operator);
        Assert.Single(guarded.Checks);
        Assert.Null(entry.Arrows[1].Guard);
        Assert.Null(entry.OtherwiseRejects);
    }

    [Fact]
    public void Otherwise_ParsesAsTheLastMemberOfTheBlock()
    {
        var entry = Entry(Machine("""
                Fail(attempts: Integer) {
                  Candidate => Manual when attempts >= 3
                  otherwise rejects DeletionError.GaveUp
                }
            """), "Fail");

        Assert.Equal(["DeletionError", "GaveUp"], Assert.IsType<QualifiedIdentifierExpr>(entry.OtherwiseRejects).Parts);
        Assert.NotNull(entry.OtherwiseLocation);
    }

    [Fact]
    public void AnArrowAfterOtherwise_IsAParseError_NamingTheTransition()
    {
        var ex = Assert.ThrowsAny<Exception>(() => TrulicParser.Parse(Machine("""
                Fail(attempts: Integer) {
                  Candidate => Manual when attempts >= 3
                  otherwise rejects DeletionError.GaveUp
                  Candidate => Failed
                }
            """)));
        Assert.Contains("`otherwise` is the last member of the transition `Fail`", ex.Message);
    }

    [Fact]
    public void TheFormatter_KeepsGuardsAndOtherwise_AndIsIdempotent()
    {
        var source = Machine("""
                Fail(attempts: Integer) {
                  Candidate => Manual when attempts >= 3
                  Candidate => Failed when attempts == 2
                  otherwise rejects DeletionError.GaveUp
                }
                Retry(n: Integer): Failed => Candidate when n > 0
            """);
        var once = Formatter.FormatOrThrow(source.ReplaceLineEndings("\n"), new FormattingOptions(100, IndentStyle.Spaces2));
        Assert.Contains("      Candidate => Manual when attempts >= 3\n", once);
        Assert.Contains("      Candidate => Failed when attempts == 2\n", once);
        Assert.Contains("      otherwise rejects DeletionError.GaveUp\n", once);
        Assert.Contains("    Retry(n: Integer): Failed => Candidate when n > 0\n", once);
        Assert.Equal(once, Formatter.FormatOrThrow(once, new FormattingOptions(100, IndentStyle.Spaces2)));
    }

    // ---- the closing rule (TRULIC2097) ------------------------------------

    [Fact]
    public void AChainThatDoesNotClose_Produces_TRULIC2097_NamingTheTransitionAndTheSource()
    {
        var hit = Assert.Single(Coded(Machine("""
                Fail(attempts: Integer) {
                  Candidate => Manual when attempts >= 3
                  Candidate => Failed when attempts == 2
                }
            """), DiagnosticCodes.GuardedArmCannotCloseMatch));
        Assert.Equal(
            "Transition 'Fail' in union 'Deletion' does not close its chain from 'Candidate': every arrow "
            + "from it carries a `when` guard, so when the guards are false no arrow is taken, and "
            + "`NotAllowed` is only for a state the transition does not list",
            hit.Message);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Equal(new SourceLocation(20, 7), hit.Location);
    }

    [Fact]
    public void AChainClosedByAnUnguardedArrow_OrByOtherwise_IsSilent()
    {
        Assert.Empty(Coded(Machine(FailChain, FailRows), DiagnosticCodes.GuardedArmCannotCloseMatch));
        Assert.Empty(Coded(Machine("""
                Fail(attempts: Integer) {
                  Candidate => Manual when attempts >= 3
                  otherwise rejects DeletionError.GaveUp
                }
            """), DiagnosticCodes.GuardedArmCannotCloseMatch));
    }

    [Fact]
    public void EachOpenSource_IsReported_AndAnUnguardedSourceIsNot()
    {
        var hits = Coded(Machine("""
                Move(n: Integer) {
                  [Candidate, Failed] => Manual when n > 0
                  Failed => Deleted when n == 0
                  Deleted => Failed
                }
            """), DiagnosticCodes.GuardedArmCannotCloseMatch);
        Assert.Equal(2, hits.Count);
        Assert.Contains("from 'Candidate'", hits[0].Message);
        Assert.Contains("from 'Failed'", hits[1].Message);
    }

    [Fact]
    public void AGuardedCreationChainThatDoesNotClose_NamesInit()
    {
        var hit = Assert.Single(Coded(Machine("""
                Open(n: Integer) {
                  init => Candidate when n > 0
                }
            """), DiagnosticCodes.GuardedArmCannotCloseMatch));
        Assert.Contains("does not close its chain from `init`", hit.Message);
    }

    // ---- shadowing and the dead otherwise (TRULIC2049) ----------------------

    [Fact]
    public void AnArrowAfterAnUnguardedArrowOfTheSameSource_Produces_TRULIC2049()
    {
        var hit = Assert.Single(Coded(Machine("""
                Fail(attempts: Integer) {
                  Candidate => Failed
                  Candidate => Manual when attempts >= 3
                }
            """), DiagnosticCodes.UnreachableMatchArm));
        Assert.Equal(
            "An arrow of transition 'Fail' in union 'Deletion' is never taken from 'Candidate': an earlier "
            + "arrow from there has no `when` guard and is taken first",
            hit.Message);
        Assert.Equal(DiagnosticSeverity.Warning, hit.Severity);
    }

    [Fact]
    public void AnOtherwiseNoChainReaches_Produces_TRULIC2049()
    {
        var hit = Assert.Single(Coded(Machine("""
                Fail(attempts: Integer) {
                  Candidate => Manual when attempts >= 3
                  Candidate => Failed
                  otherwise rejects DeletionError.GaveUp
                }
            """), DiagnosticCodes.UnreachableMatchArm));
        Assert.Contains("The `otherwise` of transition 'Fail' in union 'Deletion' is never reached", hit.Message);
    }

    [Fact]
    public void AGuardedChain_IsNotShadowed()
    {
        Assert.Empty(Coded(Machine(FailChain, FailRows), DiagnosticCodes.UnreachableMatchArm));
    }

    // ---- creation chains (TRULIC2163) ------------------------------------

    [Fact]
    public void SeveralCreationArrows_AreAChain_WhenGuarded()
    {
        var source = Machine("""
                Open(n: Integer) {
                  init => Candidate when n > 0
                  init => Failed
                }
            """, """
                  Open(1) == Candidate
                  Open(0) == Failed
            """);
        Assert.DoesNotContain(Analyze(source), d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void SeveralUnguardedCreationArrows_StayTRULIC2163()
    {
        var hit = Assert.Single(Coded(Machine("""
                Open {
                  init => Candidate
                  init => Failed
                }
            """), DiagnosticCodes.CreationArrowNotAllowed));
        Assert.Equal(
            "Transition 'Open' in union 'Deletion' has 2 creation arrows and no `when` guard, so only the "
            + "first is ever taken",
            hit.Message);
        Assert.Empty(Coded(Machine("""
                Open {
                  init => Candidate
                  init => Failed
                }
            """), DiagnosticCodes.UnreachableMatchArm));
    }

    [Fact]
    public void ACreationChainThatClosesBeforeItsLastArrow_StaysTRULIC2163()
    {
        // A guard after the unguarded arrow does not make a chain: the first
        // arrow is always taken (#744 N3).
        var source = Machine("""
                Open(n: Integer) {
                  init => Candidate
                  init => Failed when n > 0
                }
            """, """
                  Open(1) == Candidate
            """);
        var hit = Assert.Single(Coded(source, DiagnosticCodes.CreationArrowNotAllowed));
        Assert.Equal(
            "Transition 'Open' in union 'Deletion' closes its chain of 2 creation arrows at arrow 1, which "
            + "has no `when` guard, so the arrows after it are never taken",
            hit.Message);
        Assert.Equal(new SourceLocation(20, 7), hit.Location);
        Assert.Empty(Coded(source, DiagnosticCodes.UnreachableMatchArm));
    }

    // ---- guards read like checks ----------------------------------------

    [Fact]
    public void AGuard_ReadsTheParametersAndAnUndefinedNameIsRefused()
    {
        var hit = Assert.Single(Coded(Machine("""
                Fail(attempts: Integer) {
                  Candidate => Manual when tries >= 3
                  Candidate => Failed
                }
            """), DiagnosticCodes.UndefinedSymbol));
        Assert.Contains("'tries'", hit.Message);
    }

    // ---- obligations (TRULIC3001, TRULIC3002) ----------------------------

    [Fact]
    public void AGuardedTransition_OwesARowPerDistinctTarget()
    {
        var hits = Coded(Machine(FailChain, """
                  Fail(Candidate, Transient, 2) == Failed
            """), DiagnosticCodes.MissingHappyPathVerification);
        var hit = Assert.Single(hits);
        Assert.Equal(
            "Transition 'Deletion.Fail' has no verify row that ends in 'Manual': a guarded transition owes "
            + "a row for each arrow with a distinct target",
            hit.Message);
        Assert.Equal(new SourceLocation(19, 7), hit.Location);
    }

    [Fact]
    public void ARowPerTarget_DischargesTheObligation()
    {
        Assert.Empty(Coded(Machine(FailChain, FailRows), DiagnosticCodes.MissingHappyPathVerification));
    }

    [Fact]
    public void AChainThatCanReject_OwesARejectsRow()
    {
        var entries = """
                Fail(attempts: Integer) {
                  Candidate => Manual when attempts >= 3
                  otherwise rejects DeletionError.GaveUp
                }
            """;
        var hit = Assert.Single(Coded(Machine(entries, """
                  Fail(Candidate, 3) == Manual
            """), DiagnosticCodes.MissingRejectionVerification));
        Assert.Equal(
            "Rejection 'GaveUp' is declared on transition 'Deletion.Fail' but has no verification",
            hit.Message);
        Assert.Empty(Coded(Machine(entries, """
                  Fail(Candidate, 3) == Manual
                  Fail(Candidate, 1) rejects DeletionError.GaveUp
            """), DiagnosticCodes.MissingRejectionVerification));
    }

    [Fact]
    public void AnUnlistedSource_OwesNothing()
    {
        // `Deleted` is not listed by `Fail`: its NotAllowed owes no row.
        var diagnostics = Analyze(Machine(FailChain, FailRows));
        Assert.DoesNotContain(diagnostics, d => d.Code is DiagnosticCodes.MissingHappyPathVerification
            or DiagnosticCodes.MissingRejectionVerification);
    }

    private static string Door(string rows) => """
        module Test.Door

        union Phase {
          Open
          Shut
          Locked
        }

        shape Door {
          Status: Phase
          Count: Integer

          example Open1 {
            Status: Phase.Open
            Count: 1
          }

          transitions on Status {
            Bump(n: Integer) {
              Open => Locked when n > 3
              Open => Shut
            }

            verify "bump" {
        """ + rows + """

            }
          }
        }
        """;

    [Fact]
    public void OnAFieldMachine_AnEqualityRow_EndsInTheGovernedFieldOfItsRecord()
    {
        // A record literal and a `with` both name the governed field's state.
        Assert.Empty(Coded(Door("""
                  Bump(Door.Open1, 5) == Door { Status: Phase.Locked, Count: 1 }
                  Bump(Door.Open1, 1) == Door.Open1 with { Status: Phase.Shut }
            """), DiagnosticCodes.MissingHappyPathVerification));

        // The arrow no row ends in still owes one.
        var hit = Assert.Single(Coded(Door("""
                  Bump(Door.Open1, 5) == Door { Status: Phase.Locked, Count: 1 }
            """), DiagnosticCodes.MissingHappyPathVerification));
        Assert.Equal(
            "Transition 'Door.Bump' has no verify row that ends in 'Shut': a guarded transition owes "
            + "a row for each arrow with a distinct target",
            hit.Message);
    }

    [Fact]
    public void OnAFieldMachine_AWithOverARecord_KeepsTheGovernedFieldOfItsBase()
    {
        // The outer `with` leaves `Status` alone, so the row ends in the
        // state its base sets.
        Assert.Empty(Coded(Door("""
                  Bump(Door.Open1, 5) == Door { Status: Phase.Locked, Count: 1 } with { Count: 2 }
                  Bump(Door.Open1, 1) == (Door.Open1 with { Status: Phase.Shut }) with { Count: 1 }
            """), DiagnosticCodes.MissingHappyPathVerification));
    }

    [Fact]
    public void AnUnchangedArrowFromSeveralStates_OwesARowFromEachState()
    {
        var entries = """
                Hold(attempts: Integer) {
                  [Candidate, Failed] => unchanged when attempts < 3
                  [Candidate, Failed] => Manual
                }
            """;
        var hit = Assert.Single(Coded(Machine(entries, """
                  Hold(Candidate, 1) == Candidate
                  Hold(Failed, 3) == Manual
            """), DiagnosticCodes.MissingHappyPathVerification));
        Assert.Equal(
            "Transition 'Deletion.Hold' has no verify row that ends in 'Failed': a guarded transition owes "
            + "a row for each arrow with a distinct target",
            hit.Message);

        Assert.Empty(Coded(Machine(entries, """
                  Hold(Candidate, 1) == Candidate
                  Hold(Failed, 1) == Failed
                  Hold(Failed, 3) == Manual
            """), DiagnosticCodes.MissingHappyPathVerification));
    }

    [Fact]
    public void AnArrowOnlyTheSolverShowsShadowed_StillOwesItsRow_ButADeadArrowDoesNot()
    {
        // `attempts >= 5` after `attempts >= 3` is never taken, which only the
        // proof sees; the analysis still asks for its row (the PR 2 decision).
        var solverShadow = """
                Fail(attempts: Integer) {
                  Candidate => Manual when attempts >= 3
                  Candidate => Deleted when attempts >= 5
                  Candidate => Failed
                }
            """;
        var hit = Assert.Single(Coded(Machine(solverShadow, """
                  Fail(Candidate, 3) == Manual
                  Fail(Candidate, 1) == Failed
            """), DiagnosticCodes.MissingHappyPathVerification));
        Assert.Contains("ends in 'Deleted'", hit.Message, StringComparison.Ordinal);

        // An arrow after an unguarded arrow of its state is TRULIC2049 and is
        // never emitted, so no row could reach it: it owes none.
        var dead = """
                Fail(attempts: Integer) {
                  Candidate => Manual when attempts >= 3
                  Candidate => Failed
                  Candidate => Deleted when attempts >= 5
                }
            """;
        var diagnostics = Analyze(Machine(dead, """
                  Fail(Candidate, 3) == Manual
                  Fail(Candidate, 1) == Failed
            """));
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UnreachableMatchArm);
    }
}
