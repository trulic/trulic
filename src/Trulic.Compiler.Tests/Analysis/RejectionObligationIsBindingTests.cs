using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Contract Rejection Obligations are binding: a declared rejection kind with
/// no <c>verify</c> row producing it is
/// <see cref="DiagnosticCodes.MissingRejectionVerification"/> at
/// <see cref="DiagnosticSeverity.Error"/>, for functions. Transition and fact outcomes use the
/// outcome obligation after execution.
/// <para>
/// The severity is the claim, not the code. The obligation shipped for four
/// releases as a warning while four documents said the build failed, and it
/// survived because every existing test asserted only that a diagnostic with
/// this code existed. `Trulic.Cli.Tests.RejectionObligationExitCodeTests`
/// carries the other half — that the severity reaches the exit code.
/// </para>
/// </summary>
public class RejectionObligationIsBindingTests
{
    /// <summary>
    /// A function whose precondition rejects a kind no verify row produces.
    /// </summary>
    private const string FunctionSite = """
        module Test.Obligation.Function

        error DivisionError { DivideByZero }

        pure Ratio(a: Integer, b: Integer): Rational
          rejects DivisionError
          check b != 0 rejects DivisionError.DivideByZero
          verify "happy only" {
            (1, 4) == 0.25
          }
        {
          return a / b;
        }
        """;

    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static string Describe(IEnumerable<Diagnostic> diagnostics) =>
        string.Join("\n", diagnostics.Select(d => $"  {d.Code} {d.Severity}: {d.Message}"));

    /// <summary>
    /// Functions retain their static rejection obligation; commands and facts
    /// defer their outcomes until execution.
    /// </summary>
    [Fact]
    public void AFunctionRejectionWithoutARow_IsAnError()
    {
        var diagnostics = Analyze(FunctionSite);
        var owed = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
        Assert.Equal(DiagnosticSeverity.Error, owed.Severity);
        Assert.Contains("DivideByZero", owed.Message, System.StringComparison.Ordinal);
        Assert.True(owed.Location.Line > 0, "function: diagnostic carries no location");
    }

    /// <summary>
    /// The obligation is the ONLY thing wrong with each fixture, so the error
    /// the site reports is the error the severity flip is responsible for. A
    /// fixture that also tripped an unrelated error would make the exit-code
    /// half of this claim vacuous.
    /// </summary>
    [Fact]
    public void TheObligation_IsTheOnlyErrorTheFixtureCarries()
    {
        var errors = Analyze(FunctionSite)
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        Assert.Equal(DiagnosticCodes.MissingRejectionVerification, Assert.Single(errors).Code);
    }

    /// <summary>
    /// Supplying the row clears it: the same fixture with a rejection verify
    /// row analyses clean. Without this, escalating the severity would be
    /// indistinguishable from making the construct illegal.
    /// </summary>
    [Fact]
    public void SupplyingTheRow_ClearsTheObligation()
    {
        const string happyRow = "    (1, 4) == 0.25\n";
        var source = FunctionSite.ReplaceLineEndings("\n").Replace(
            happyRow,
            happyRow + "    (1, 0) rejects DivisionError.DivideByZero\n",
            System.StringComparison.Ordinal);
        Assert.NotEqual(FunctionSite.ReplaceLineEndings("\n"), source);

        var errors = Analyze(source)
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        Assert.True(errors.Count == 0, $"expected a clean analysis, got:\n{Describe(errors)}");
    }
}
