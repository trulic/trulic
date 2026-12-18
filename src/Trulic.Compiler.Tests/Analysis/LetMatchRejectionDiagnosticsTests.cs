using System;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Diagnostics and single-use rewrite for a <c>match</c> on a name bound by a
/// <c>let</c> from a rejecting call (#1349).
/// </summary>
public sealed class LetMatchRejectionDiagnosticsTests
{
    private const string IssueReproducer = """
        module P.M

        error E {
          Neg
        }

        pure Risky(n: Integer): Integer
          rejects E
        {
          if (n < 0) {
            reject E.Neg
          }
          return n

          verify "risky" {
            (1) == 1
            (-1) rejects E.Neg
          }
        }

        pure Host(n: Integer): Integer
        {
          let r = Risky(n)
          return match r {
            Neg => 0
            v => v + 1
          }

          verify "host" {
            (1) == 2
          }
        }
        """;

    [Fact]
    public void BareRejectionArm_OverLetFromRejectingCall_ExplainsPropagationAndKeepsTRULIC2027()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(IssueReproducer)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UnhandledRejection);
        var armError = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.ForeignUnionVariantPattern);
        Assert.Contains("let r", armError.Message, StringComparison.Ordinal);
        Assert.Contains("propagated", armError.Message, StringComparison.Ordinal);
        Assert.Contains("Risky", armError.Message, StringComparison.Ordinal);
        Assert.Contains("directly", armError.Message, StringComparison.Ordinal);
    }

    /// <summary>A receiver call bound by the <c>let</c> is the call of the function it applies, so the arm error
    /// names that function's propagated rejection and the call as written.</summary>
    [Theory]
    [InlineData("Risky(n)")]
    [InlineData("n.Risky()")]
    public void BareRejectionArm_OverLetFromRejectingReceiverCall_ExplainsPropagation(string call)
    {
        var source = IssueReproducer.Replace("let r = Risky(n)", $"let r = {call}", StringComparison.Ordinal);
        var armError = Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Code == DiagnosticCodes.ForeignUnionVariantPattern);

        Assert.Equal(
            "Pattern 'Neg' is a variant of 'E', and match subject 'r' has type 'Integer', which declares no variants. "
            + "The arm can never match. The rejection of 'Risky' already propagated at `let r` (line 23), so 'r' holds only the success value; "
            + $"match `{call}` directly to handle it.",
            armError.Message);
    }

    [Fact]
    public void QualifiedRejectionArm_OverScalarOptionAndUnionLet_ExplainsPropagation()
    {
        const string source = """
            module P.Qualified

            error E {
              Neg
            }

            union Status {
              Active
              Closed
            }

            pure RiskyInt(n: Integer): Integer
              rejects E
            {
              if (n < 0) { reject E.Neg }
              return n

              verify "int" { (1) == 1
                (-1) rejects E.Neg }
            }

            pure RiskyOpt(n: Integer): Option<Integer>
              rejects E
            {
              if (n < 0) { reject E.Neg }
              return Some(n)

              verify "opt" { (1) == Some(1)
                (-1) rejects E.Neg }
            }

            pure RiskyStatus(n: Integer): Status
              rejects E
            {
              if (n < 0) { reject E.Neg }
              return Status.Active

              verify "status" { (1) == Status.Active
                (-1) rejects E.Neg }
            }

            pure OverInt(n: Integer): Integer
              rejects E
            {
              let r = RiskyInt(n)
              return match r {
                E.Neg => 0
                v => v
              }

              verify "x" { (1) == 1 }
            }

            pure OverOpt(n: Integer): Integer
              rejects E
            {
              let r = RiskyOpt(n)
              return match r {
                E.Neg => 0
                Some(v) => v
                None => 0
              }

              verify "x" { (1) == 1 }
            }

            pure OverStatus(n: Integer): Integer
              rejects E
            {
              let r = RiskyStatus(n)
              return match r {
                E.Neg => 0
                Active => 1
                Closed => 2
              }

              verify "x" { (1) == 1 }
            }
            """;

        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        var intDiag = Assert.Single(errors, d => d.Code == DiagnosticCodes.QualifiedPatternOverNonUnion);
        Assert.Contains("let r", intDiag.Message, StringComparison.Ordinal);
        Assert.Contains("RiskyInt", intDiag.Message, StringComparison.Ordinal);
        Assert.Contains("directly", intDiag.Message, StringComparison.Ordinal);

        var foreignDiags = errors.Where(d => d.Code == DiagnosticCodes.ForeignUnionVariantPattern).ToList();
        Assert.Equal(2, foreignDiags.Count);
        Assert.Contains(foreignDiags, d => d.Message.Contains("RiskyOpt", StringComparison.Ordinal)
            && d.Message.Contains("let r", StringComparison.Ordinal)
            && d.Message.Contains("directly", StringComparison.Ordinal));
        Assert.Contains(foreignDiags, d => d.Message.Contains("RiskyStatus", StringComparison.Ordinal)
            && d.Message.Contains("let r", StringComparison.Ordinal)
            && d.Message.Contains("directly", StringComparison.Ordinal));
    }

    [Fact]
    public void ChainedLet_TemporalCall_AndAliasCall_ExplainPropagationAtOriginatingLet()
    {
        const string source = """
            module P.Origins

            error E { Neg }

            type Positive: Integer
              check value > 0 rejects Low("too low")

            pure Risky(n: Integer): Integer
              rejects E
            {
              if (n < 0) { reject E.Neg }
              return n

              verify "r" { (1) == 1
                (-1) rejects E.Neg }
            }

            pure Chained(n: Integer): Integer
              rejects E
            {
              let a = Risky(n)
              let b = a
              return match b {
                Neg => 0
                v => v
              }

              verify "c" { (1) == 1 }
            }

            pure Temporal(dt: LocalDateTime, z: Zone): Instant
              rejects DaylightSavingFault
            {
              let at = dt.at(z)
              return match at {
                AmbiguousByDaylightSaving => Instant("2026-01-10T10:00:00Z")
                v => v
              }

              verify "t" { (LocalDateTime("2026-01-10T10:00"), Zone.Of("UTC")) == Instant("2026-01-10T10:00:00Z") }
            }

            pure AliasLet(n: Integer): Integer
              rejects Positive.Low
            {
              let p = Positive(n)
              return match p {
                Positive.Low => 0
                v => v.Value
              }

              verify "a" { (1) == 1 }
            }
            """;

        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        Assert.Contains(errors, d => d.Code == DiagnosticCodes.ForeignUnionVariantPattern
            && d.Message.Contains("let a", StringComparison.Ordinal)
            && d.Message.Contains("Risky", StringComparison.Ordinal));
        Assert.Contains(errors, d => d.Code == DiagnosticCodes.ForeignUnionVariantPattern
            && d.Message.Contains("let at", StringComparison.Ordinal)
            && d.Message.Contains("propagated", StringComparison.Ordinal));
        Assert.Contains(errors, d => d.Code == DiagnosticCodes.QualifiedPatternOverNonUnion
            && d.Message.Contains("let p", StringComparison.Ordinal)
            && d.Message.Contains("Positive", StringComparison.Ordinal));
    }

    [Fact]
    public void MultiOwnerRejectingLet_ExplainsPropagationWithoutSuggestingDirectMatch()
    {
        const string source = """
            module P.Multi

            error A { Bad }
            error B { Worse }

            pure BothErrs(n: Integer): Integer
              rejects A | B
            {
              if (n == 0) { reject A.Bad }
              if (n < 0) { reject B.Worse }
              return n

              verify "b" { (1) == 1
                (0) rejects A.Bad
                (-1) rejects B.Worse }
            }

            pure Host(n: Integer): Integer
              rejects A | B
            {
              let r = BothErrs(n)
              return match r {
                Bad => 0
                v => v
              }

              verify "h" { (1) == 1 }
            }
            """;

        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        var diag = Assert.Single(errors, d => d.Code == DiagnosticCodes.ForeignUnionVariantPattern);
        Assert.Contains("let r", diag.Message, StringComparison.Ordinal);
        Assert.Contains("more than one owner", diag.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("directly to handle", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NonRejectingLet_KeepsStandardTRULIC2098Message()
    {
        const string source = """
            module P.Plain

            error E { Neg }

            pure Safe(n: Integer): Integer
            {
              return n

              verify "s" { (1) == 1 }
            }

            pure Host(n: Integer): Integer
            {
              let r = Safe(n)
              return match r {
                Neg => 0
                v => v
              }

              verify "h" { (1) == 1 }
            }
            """;

        var diag = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Code == DiagnosticCodes.ForeignUnionVariantPattern);
        Assert.DoesNotContain("propagated", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rewriter_InlinesSingleUseLetIntoAdjacentMatch_AndProducesCleanModule()
    {
        var result = LetMatchRejectionRewriter.Rewrite(IssueReproducer);
        Assert.Equal(1, result.Applied);
        Assert.DoesNotContain("let r = Risky(n)", result.Output, StringComparison.Ordinal);
        Assert.Contains("return match Risky(n) {", result.Output, StringComparison.Ordinal);

        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(result.Output)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.Empty(errors);
    }

    [Fact]
    public void Rewriter_SkipsMultiUse_InterveningStatement_MultiOwner_AndComments()
    {
        const string multiUse = """
            module P.MultiUse
            error E { Neg }
            pure Risky(n: Integer): Integer rejects E
            {
              if (n < 0) { reject E.Neg } return n

              verify "r" { (1) == 1
                (-1) rejects E.Neg }
            }
            pure Host(n: Integer): Integer rejects E
            {
              let r = Risky(n)
              return match r {
                Neg => 0
                v => v + r
              }

              verify "h" { (1) == 3 }
            }
            """;
        Assert.Equal(0, LetMatchRejectionRewriter.Rewrite(multiUse).Applied);

        const string intervening = """
            module P.Intervening
            error E { Neg }
            pure Risky(n: Integer): Integer rejects E
            {
              if (n < 0) { reject E.Neg } return n

              verify "r" { (1) == 1
                (-1) rejects E.Neg }
            }
            pure Host(n: Integer): Integer rejects E
            {
              let r = Risky(n)
              let x = 1
              return match r {
                Neg => 0
                v => v + x
              }

              verify "h" { (1) == 2 }
            }
            """;
        Assert.Equal(0, LetMatchRejectionRewriter.Rewrite(intervening).Applied);

        const string multiOwner = """
            module P.MultiOwner
            error A { Bad }
            error B { Worse }
            pure BothErrs(n: Integer): Integer rejects A | B
            {
              if (n == 0) { reject A.Bad } if (n < 0) { reject B.Worse } return n

              verify "b" { (1) == 1
                (0) rejects A.Bad
                (-1) rejects B.Worse }
            }
            pure Host(n: Integer): Integer rejects A | B
            {
              let r = BothErrs(n)
              return match r {
                Bad => 0
                v => v
              }

              verify "h" { (1) == 1 }
            }
            """;
        Assert.Equal(0, LetMatchRejectionRewriter.Rewrite(multiOwner).Applied);

        const string withComment = """
            module P.Comment
            error E { Neg }
            pure Risky(n: Integer): Integer rejects E
            {
              if (n < 0) { reject E.Neg } return n

              verify "r" { (1) == 1
                (-1) rejects E.Neg }
            }
            pure Host(n: Integer): Integer
            {
              let r = Risky(n) // keep this comment
              return match r {
                Neg => 0
                v => v + 1
              }

              verify "h" { (1) == 2 }
            }
            """;
        Assert.Equal(0, LetMatchRejectionRewriter.Rewrite(withComment).Applied);
        const string trailingInitializerComment = """
            module P.TrailingComment
            error E { Neg }
            pure Risky(n: Integer): Integer rejects E
            {
              if (n < 0) { reject E.Neg; } return n;

              verify "r" { (1) == 1
                (-1) rejects E.Neg }
            }
            pure Host(n: Integer): Integer
            {
              let r = Risky(n) // keep
              ;
              return match r {
                Neg => 0
                v => v + 1
              };

              verify "h" { (1) == 2 }
            }
            """;
        Assert.Equal(0, LetMatchRejectionRewriter.Rewrite(trailingInitializerComment).Applied);

        // Opus review #1646: valid match whose bare case name collides with an error kind must NOT be rewritten.
        const string validSuccessCollision = """
            module P.Collision
            union Status {
              Active
              Expired
            }
            error CardError {
              Expired
              Blocked
            }
            pure StatusOf(n: Integer): Status
              rejects CardError
            {
              if (n == 0) { reject CardError.Expired }
              if (n < 0) { reject CardError.Blocked }
              if (n == 2) { return Status.Expired }
              return Status.Active

              verify "s" {
                (1) == Status.Active
                (2) == Status.Expired
                (0) rejects CardError.Expired
                (-1) rejects CardError.Blocked
              }
            }
            pure ReadStatus(n: Integer): Integer
              rejects CardError
            {
              let s = StatusOf(n)
              return match s {
                Expired => 2
                Active => 1
              }

              verify "r" {
                (1) == 1
                (2) == 2
                (0) rejects CardError.Expired
                (-1) rejects CardError.Blocked
              }
            }
            pure ReadWildcard(n: Integer): Integer
              rejects CardError
            {
              let s = StatusOf(n)
              return match s {
                Expired => 2
                _ => 1
              }

              verify "w" {
                (1) == 1
                (2) == 2
                (0) rejects CardError.Expired
                (-1) rejects CardError.Blocked
              }
            }
            """;
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(validSuccessCollision)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Equal(0, LetMatchRejectionRewriter.Rewrite(validSuccessCollision).Applied);
    }
}
