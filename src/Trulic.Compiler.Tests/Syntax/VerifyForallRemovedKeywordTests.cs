using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// The parse errors of the universal-claim syntax: the removed <c>proof</c> and
/// <c>conjecture</c> keywords, a <c>rejects</c> row inside <c>forall</c>, and a
/// <c>forall</c> on a verify block that is neither a function's nor a
/// <c>transitions</c> block's.
/// </summary>
public class VerifyForallRemovedKeywordTests
{
    private static Diagnostic SingleError(string source)
    {
        var (_, diagnostics) = TrulicParser.TryParse(source);
        return Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("proof")]
    [InlineData("conjecture")]
    public void TheRemovedKeyword_IsAParseErrorThatNamesTheVerifyForallSpelling(string keyword)
    {
        var error = SingleError($$"""
            module Test.Removed

            pure Identity(n: Integer): Integer
              verify "zero" {
                (0) == 0
              }
              {{keyword}} "identity" forall (n) {
                (n) == n
              }
            {
              return n;
            }
            """);

        Assert.Equal(
            $"`{keyword}` is not a keyword; a universal claim is a `verify` block with `forall`",
            error.Message);
        Assert.Equal(
            "write `verify \"identity\" forall (...) { ... }`: Z3 proves it, or samples it when Z3 refuses",
            error.Help);
        Assert.Equal(7, error.Location.Line);
        Assert.Equal(3, error.Location.Column);
    }

    [Fact]
    public void ARejectsRowInsideForall_IsAParseError()
    {
        var error = SingleError("""
            module Test.Removed

            error Fault {
              Negative
            }

            pure Checked(n: Integer): Integer
              rejects Fault
              verify "never negative" forall (n) {
                (n) rejects Fault.Negative
              }
            {
              return n;
            }
            """);

        Assert.Equal(
            "a `rejects` row cannot sit inside a `forall` block, because a universal claim states a value, not a rejection",
            error.Message);
        Assert.Equal(
            "move the row to a `verify` block without `forall`: `verify \"...\" { (input) rejects Error.Kind }`",
            error.Help);
        Assert.Equal(10, error.Location.Line);
        Assert.Equal(9, error.Location.Column);
    }

    [Fact]
    public void ForallOnAProjectionVerify_IsAParseError()
    {
        var error = SingleError("""
            module Test.Removed

            union Counted {
              Added
            }

            shape Tally {
              Count: Integer
            }

            projection Tally handles Counted {
              init {
                Count: 0,
              }

              when Added(evt) {
                return state with { Count: state.Count + 1 };
              }

              verify "adds" forall (n: Integer) {
                [] == Tally { Count: 0 }
              }
            }
            """);

        Assert.Equal("`forall` is only allowed on a function's or a `transitions` block's `verify` block", error.Message);
        Assert.Equal(20, error.Location.Line);
        Assert.Equal(17, error.Location.Column);
    }
}
