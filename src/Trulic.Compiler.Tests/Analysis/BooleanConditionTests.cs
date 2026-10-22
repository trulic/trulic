using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A <c>check</c> condition and a <c>when</c> guard fill a <c>Boolean</c>
/// slot, so a value of another type there is TRULIC2004 at the condition
/// (#744). Before this rule the program passed analysis and failed in the
/// host compiler (TRULIC0001, "cannot convert long to bool"). An alias of
/// <c>Boolean</c> is a <c>Boolean</c>.
/// </summary>
public class BooleanConditionTests
{
    private static List<Diagnostic> Mismatches(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.TypeMismatch)];

    [Fact]
    public void AFunctionCheckOverAnInteger_IsTRULIC2004_AtTheCondition()
    {
        var mismatch = Assert.Single(Mismatches("""
            module Test.Conditions

            error Nope {
              No
            }

            pure Check(n: Integer): Integer
              rejects Nope
              check n rejects Nope.No
              verify "c" {
                (1) == 1
                (0) rejects Nope.No
              }
            {
              return n;
            }
            """));
        Assert.Equal(DiagnosticSeverity.Error, mismatch.Severity);
        Assert.Equal(new SourceLocation(9, 9), mismatch.Location);
        Assert.Equal("A `check` condition must be a `Boolean`, but `n` has the type `Integer`", mismatch.Message);
    }

    [Fact]
    public void AMatchArmGuardOverAnInteger_IsTRULIC2004_AtTheGuard()
    {
        var mismatch = Assert.Single(Mismatches("""
            module Test.Conditions

            pure Pick(n: Integer): Integer
              verify "p" {
                (1) == 1
              }
            {
              return match n {
                _ when n => 1
                _ => 0
              };
            }
            """));
        Assert.Equal(new SourceLocation(9, 12), mismatch.Location);
        Assert.Equal("A `when` guard must be a `Boolean`, but `n` has the type `Integer`", mismatch.Message);
    }

    [Fact]
    public void AnArrowGuardAndAnArrowCheckOverAnInteger_AreTRULIC2004()
    {
        var mismatches = Mismatches("""
            module Test.Conditions

            error JobError {
              GaveUp
            }

            union Job {
              Candidate
              Failed

              transitions {
                Fail(attempts: Integer) {
                  Candidate => Failed when attempts
                    check attempts rejects JobError.GaveUp
                  Candidate => Candidate
                }
                verify "f" {
                  Fail(Candidate, 1) == Failed
                  Fail(Candidate, 0) == Candidate
                  Fail(Candidate, 2) rejects JobError.GaveUp
                }
              }
            }
            """);
        Assert.Equal(
            [
                (new SourceLocation(13, 32), "A `when` guard must be a `Boolean`, but `attempts` has the type `Integer`"),
                (new SourceLocation(14, 15), "A `check` condition must be a `Boolean`, but `attempts` has the type `Integer`"),
            ],
            mismatches.Select(d => (d.Location, d.Message)).OrderBy(p => p.Location.Line));
    }

    [Fact]
    public void BooleanConditions_AndAnAliasOfBoolean_AreSilent()
    {
        Assert.Empty(Mismatches("""
            module Test.Conditions

            type Flag: Boolean

            error Nope {
              No
            }

            pure Check(n: Integer, flag: Flag): Integer
              rejects Nope
              check n > 0 rejects Nope.No
              check flag rejects Nope.No
              verify "c" {
                (1, true) == 1
                (0, true) rejects Nope.No
              }
            {
              return match n {
                _ when flag => 1
                _ => 0
              };
            }
            """));
    }
}
