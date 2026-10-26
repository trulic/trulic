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
                Finish {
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
    public void TwoReadModelBlocksWithOneLabel_AreReported()
    {
        // Re-expressed from a projection (#744, D5): a read model's rows are
        // its shape's `transitions` block's.
        var diags = Duplicates("""
            module Test.Labels

            union Ev {
              Added(Amount: Integer)
            }

            shape Counter {
              Total: Integer

              transitions {
                init { Total: 0 }

                handles Ev {
                  Added(evt): _ => with { Total: Total + evt.Amount }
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
            }
            """);

        AssertReported(diags, "counts", "the transitions of shape `Counter`", (17, 5), (23, 5));
    }

    private static string Collision(string label, string owner, string entry, string other, string otherOwner) =>
        $"verify label '{label}' on {owner} names the verification entry `{entry}`, as verify label "
        + $"'{other}' on {otherOwner} does; labels that name the same entry would merge two claims into "
        + "one — rename one";

    private static void AssertCollision(
        List<Diagnostic> diags, string entry,
        params (string Label, string Owner, string Other, string OtherOwner, int Line, int Column)[] expected)
    {
        Assert.All(diags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Equal(
            expected.Select(e => (Collision(e.Label, e.Owner, entry, e.Other, e.OtherOwner), e.Line, e.Column)),
            diags.Select(d => (d.Message, d.Location.Line, d.Location.Column)));
    }

    /// <summary>
    /// A forall claim's entry maps every character that is not a letter or a
    /// digit to <c>_</c>, so <c>a-b</c> and <c>a b</c> are one entry,
    /// <c>forall_Clamp_a_b</c>. Two descriptors with one identity crashed the
    /// mutation run's forall tier and overwrite each other in every store
    /// keyed by entry name.
    /// </summary>
    [Fact]
    public void TwoForallLabelsThatNameOneEntry_AreReported()
    {
        var diags = Duplicates("""
            module Test.Labels

            pure Clamp(n: Integer): Integer
              verify "row" { (5) == 5 }
              verify "a-b" forall (n) where n >= 0 && n <= 100 { (n) >= 0 }
              verify "a b" forall (n) where n >= 0 && n <= 100 { (n) <= 100 }
            {
              return n;
            }
            """);

        AssertCollision(diags, "forall_Clamp_a_b",
            ("a-b", "function `Clamp`", "a b", "function `Clamp`", 5, 3),
            ("a b", "function `Clamp`", "a-b", "function `Clamp`", 6, 3));
    }

    /// <summary>
    /// A verify row's entry drops punctuation, so <c>a-b</c> and <c>ab</c>
    /// are one entry, <c>F_ab</c>.
    /// </summary>
    [Fact]
    public void TwoVerifyLabelsThatNameOneEntry_AreReported()
    {
        var diags = Duplicates("""
            module Test.Labels

            pure F(n: Integer): Integer
              verify "a-b" { (1) == 1 }
              verify "ab" { (2) == 2 }
            {
              return n;
            }
            """);

        AssertCollision(diags, "F_ab",
            ("a-b", "function `F`", "ab", "function `F`", 4, 3),
            ("ab", "function `F`", "a-b", "function `F`", 5, 3));
    }

    /// <summary>
    /// A block of more than one row suffixes each row <c>_Case{n}</c>, so a
    /// second block labelled <c>x Case1</c> names the first block's first row.
    /// </summary>
    [Fact]
    public void ALabelThatNamesAnotherBlocksRow_IsReported()
    {
        var diags = Duplicates("""
            module Test.Labels

            pure F(n: Integer): Integer
              verify "x" {
                (1) == 1
                (2) == 2
              }
              verify "x Case1" { (3) == 3 }
            {
              return n;
            }
            """);

        AssertCollision(diags, "F_x_Case1",
            ("x", "function `F`", "x Case1", "function `F`", 4, 3),
            ("x Case1", "function `F`", "x", "function `F`", 8, 3));
    }

    [Fact]
    public void TwoAliasLabelsThatNameOneEntry_AreReported()
    {
        var diags = Duplicates("""
            module Test.Labels

            error SmallError {
              TooBig
            }

            type Small: Integer
              check "small" value < 10 rejects SmallError.TooBig
              verify "bounds!" {
                (3) == 3
              }
              verify "bounds" {
                (30) rejects SmallError.TooBig
              }
            """);

        AssertCollision(diags, "type_Small_bounds",
            ("bounds!", "type alias `Small`", "bounds", "type alias `Small`", 9, 3),
            ("bounds", "type alias `Small`", "bounds!", "type alias `Small`", 12, 3));
    }

    [Fact]
    public void TwoTransitionLabelsThatNameOneEntry_AreReported()
    {
        var diags = Duplicates("""
            module Test.Labels

            union DocStatus {
              Draft
              Done
            }

            shape Doc {
              Id: Uuid
              State: DocStatus

              transitions on State {
                Finish {
                  Draft => Done
                }

                verify "life-cycle" {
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

        AssertCollision(diags, "Doc_lifecycle",
            ("life-cycle", "the transitions of shape `Doc`", "lifecycle", "the transitions of shape `Doc`", 17, 5),
            ("lifecycle", "the transitions of shape `Doc`", "life-cycle", "the transitions of shape `Doc`", 21, 5));
    }

    [Fact]
    public void TwoReadModelLabelsThatNameOneEntry_AreReported()
    {
        // Re-expressed from a projection (#744, D5).
        var diags = Duplicates("""
            module Test.Labels

            union Ev {
              Added(Amount: Integer)
            }

            shape Counter {
              Total: Integer

              transitions {
                init { Total: 0 }

                handles Ev {
                  Added(evt): _ => with { Total: Total + evt.Amount }
                }

                verify "counts." {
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
            }
            """);

        AssertCollision(diags, "Counter_counts",
            ("counts.", "the transitions of shape `Counter`", "counts", "the transitions of shape `Counter`", 17, 5),
            ("counts", "the transitions of shape `Counter`", "counts.", "the transitions of shape `Counter`", 23, 5));
    }

    /// <summary>
    /// An entry name joins the owner and the label with <c>_</c>, so two
    /// declarations can name one entry too: function <c>A_b</c> with label
    /// <c>c</c> and function <c>A</c> with label <c>b c</c> are both
    /// <c>A_b_c</c>. The check spans the module for that reason.
    /// </summary>
    [Fact]
    public void LabelsOnTwoDeclarationsThatNameOneEntry_AreReported()
    {
        var diags = Duplicates("""
            module Test.Labels

            pure A_b(n: Integer): Integer
              verify "c" { (1) == 1 }
            {
              return n;
            }

            pure A(n: Integer): Integer
              verify "b c" { (1) == 1 }
            {
              return n;
            }
            """);

        AssertCollision(diags, "A_b_c",
            ("c", "function `A_b`", "b c", "function `A`", 4, 3),
            ("b c", "function `A`", "c", "function `A_b`", 10, 3));
    }

    /// <summary>
    /// A verify block and a forall block are named by different rules and
    /// prefixes, so <c>a-b</c> and <c>a b</c> across the two kinds name two
    /// entries (<c>F_ab</c>, <c>forall_F_a_b</c>) and are clean. Only an
    /// identical label is refused across the two kinds.
    /// </summary>
    [Fact]
    public void DifferentLabelsAcrossBlockKinds_ThatNameTwoEntries_AreClean()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test.Labels

            pure F(n: Integer): Integer
              verify "a-b" { (1) == 1 }
              verify "a b" forall (n) where n >= 0 && n <= 100 { (n) == n }
            {
              return n;
            }
            """)]);

        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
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
