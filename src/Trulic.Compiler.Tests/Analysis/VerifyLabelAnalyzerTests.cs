using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The <c>verify</c> labels of one declaration — a function (with or without
/// <c>forall</c>), a type alias, a shape's or entity's transitions, a
/// projection — are one namespace (<c>TRULIC2156</c>, #922): a label names
/// the block's verification entry, so a duplicate would merge two claims into
/// one entry.
/// </summary>
public class VerifyLabelAnalyzerTests
{
    private static List<Diagnostic> Duplicates(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.DuplicateVerifyLabel)
            .ToList();

    private static string Message(string label, string owner) =>
        $"verify label '{label}' is declared more than once on {owner}; the verify labels of one "
        + "declaration, with or without `forall`, must be unique because each names one verification "
        + "entry — rename one";

    private static void AssertReported(
        List<Diagnostic> diags, string label, string owner, params (int Line, int Column)[] at)
    {
        Assert.All(diags, d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.Equal(Message(label, owner), d.Message);
        });
        Assert.Equal(at, diags.Select(d => (d.Location.Line, d.Location.Column)));
    }

    [Fact]
    public void TwoForallBlocksWithOneLabel_AreReportedOnEachBlock()
    {
        var diags = Duplicates("""
            module Test.Labels

            pure Double(n: Integer): Integer
              verify "concrete" { (2) == 4 }
              verify "doubles" forall (n) where n >= 0 && n <= 100 {
                (n) == n + n
              }
              verify "doubles" forall (n) where n >= 0 && n <= 100 {
                (n) >= n
              }
            {
              return n * 2;
            }
            """);

        AssertReported(diags, "doubles", "function `Double`", (5, 3), (8, 3));
    }

    [Fact]
    public void TwoVerifyBlocksWithOneLabel_AreReported()
    {
        var diags = Duplicates("""
            module Test.Labels

            pure Double(n: Integer): Integer
              verify "rows" { (2) == 4 }
              verify "rows" { (3) == 6 }
            {
              return n * 2;
            }
            """);

        AssertReported(diags, "rows", "function `Double`", (4, 3), (5, 3));
    }

    [Fact]
    public void AVerifyAndAForallWithOneLabel_ShareTheNamespace()
    {
        var diags = Duplicates("""
            module Test.Labels

            pure Double(n: Integer): Integer
              verify "shared" { (2) == 4 }
              verify "shared" forall (n) where n >= 0 && n <= 100 {
                (n) == n + n
              }
            {
              return n * 2;
            }
            """);

        AssertReported(diags, "shared", "function `Double`", (4, 3), (5, 3));
    }

    /// <summary>
    /// A type alias names each verify block <c>type_{Alias}_{label}</c>, so two
    /// blocks with one label were two rows with one name, and both reported
    /// PASS under it.
    /// </summary>
    [Fact]
    public void TwoAliasBlocksWithOneLabel_AreReported()
    {
        var diags = Duplicates("""
            module Repro.AliasDup

            error SmallError {
              TooBig
            }

            type Small: Integer
              check "small" value < 10 rejects SmallError.TooBig
                because "small values only"
              verify "bounds" {
                (3) == 3
              }
              verify "bounds" {
                (30) rejects SmallError.TooBig
              }
            """);

        AssertReported(diags, "bounds", "type alias `Small`", (10, 3), (13, 3));
    }

    [Theory]
    [InlineData("shape")]
    [InlineData("entity")]
    public void TwoTransitionBlocksWithOneLabel_AreReported(string declKind)
    {
        var diags = Duplicates($$"""
            module Test.Labels

            union DocStatus {
              Draft
              Done
            }

            {{declKind}} Doc {
              Id: Uuid
              State: DocStatus

              transitions on State {
                Finish() {
                  Draft => Done
                }

                verify "lifecycle" {
                  Finish(Doc.Start) is { State: DocStatus.Done }
                }

                verify "lifecycle" {
                  Finish(Doc.Start) is { State: DocStatus.Done }
                }
              }

              example Start {
                Id: "11111111-1111-1111-1111-111111111111"
                State: DocStatus.Draft
              }
            }
            """);

        AssertReported(diags, "lifecycle", $"the transitions of {declKind} `Doc`", (17, 5), (21, 5));
    }

    [Fact]
    public void TwoProjectionBlocksWithOneLabel_AreReported()
    {
        var diags = Duplicates("""
            module Test.Labels

            union Ev {
              Added(Amount: Integer)
            }

            projection Counter handles Ev {
              init {
                Total: 0,
              }

              when Added(evt) {
                return state with { Total: state.Total + evt.Amount };
              }

              verify "counts" {
                [
                  Ev.Added { Amount: 1 },
                ] is { Total: 1 }
              }

              verify "counts" {
                [
                  Ev.Added { Amount: 2 },
                ] is { Total: 2 }
              }
            }
            """);

        AssertReported(diags, "counts", "projection `Counter`", (16, 3), (22, 3));
    }

    /// <summary>
    /// The scope is the declaration: one label on two functions, on two
    /// aliases, or on an alias and a function names distinct entries.
    /// </summary>
    [Fact]
    public void OneLabelOnDistinctDeclarations_IsClean()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test.Labels

            error SizeError {
              TooBig
            }

            type Small: Integer
              check "small" value < 10 rejects SizeError.TooBig
              verify "bounds" {
                (3) == 3
              }

            type Tiny: Integer
              check "tiny" value < 5 rejects SizeError.TooBig
              verify "bounds" {
                (2) == 2
              }

            pure Double(n: Integer): Integer
              verify "bounds" { (2) == 4 }
              verify "doubles" forall (n) where n >= 0 && n <= 100 {
                (n) == n + n
              }
            {
              return n * 2;
            }

            pure Triple(n: Integer): Integer
              verify "bounds" { (2) == 6 }
              verify "doubles" forall (n) where n >= 0 && n <= 100 {
                (n) >= n
              }
            {
              return n * 3;
            }
            """)]);

        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }
}
