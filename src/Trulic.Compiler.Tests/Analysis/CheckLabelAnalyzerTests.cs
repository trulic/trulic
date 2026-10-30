using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="CheckLabelAnalyzer"/> (#210): optional <c>check</c>
/// labels must be unique within their containing declaration
/// (<c>TRULIC2074</c>) and match the identifier-fragment format
/// (<c>TRULIC2075</c>). Omitting a label is never a diagnostic.
/// </summary>
public class CheckLabelAnalyzerTests
{
    private static List<Diagnostic> Analyze(string source) =>
        CheckLabelAnalyzer.Analyze(TrulicParser.Parse(source)).ToList();

    private static List<Diagnostic> Duplicates(string source) =>
        Analyze(source).Where(d => d.Code == DiagnosticCodes.DuplicateCheckLabel).ToList();

    private static List<Diagnostic> Malformed(string source) =>
        Analyze(source).Where(d => d.Code == DiagnosticCodes.InvalidCheckLabelFormat).ToList();

    // =========================================================================
    // Happy path — valid, unique labels (and omitted labels) never diagnose
    // =========================================================================

    [Fact]
    public void UniqueLabelsAcrossAllSurfaces_ProduceNoDiagnostics()
    {
        var diags = Analyze("""
            module Test.Labels

            type Age: Integer
              check "at-least-18" value >= 18 rejects InvalidAge

            shape Order {
              Items: List
              State: OrderState
              check "non-empty" Items.Length > 0 rejects EmptyOrder
              transitions on State {
                Submit(user: User) {
                  Draft => Submitted
                    check "active-user" user.IsActive rejects OrderError.Unauthorized
                }
              }
            }

            pure AddItem(order: String, item: String): String
              rejects OrderError
              check "within-cap" order.Length < 10 rejects OrderError.TooManyItems(order.Length + 1, 10)
            {
              return order;
            }
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void OmittedLabels_AreNeverADiagnostic()
    {
        var diags = Analyze("""
            module Test.Labels

            type Age: Integer
              check value >= 18 rejects InvalidAge
              check value <= 130 rejects InvalidAge
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void SnakeCaseAndLongestValidLabel_AreAccepted()
    {
        // 48 characters is the maximum allowed length.
        var maxLabel = new string('a', 48);
        var diags = Analyze($"""
            module Test.Labels

            type Age: Integer
              check "at_least_18" value >= 18 rejects InvalidAge
              check "{maxLabel}" value <= 130 rejects InvalidAge
            """);
        Assert.Empty(diags);
    }

    // =========================================================================
    // Uniqueness — TRULIC2074
    // =========================================================================

    [Fact]
    public void DuplicateLabel_OnTypeAlias_FlagsEveryOccurrence()
    {
        var diags = Duplicates("""
            module Test.Labels

            type Age: Integer
              check "bound" value >= 18 rejects TooYoung
              check "bound" value <= 130 rejects TooOld
            """);

        // Both colliding clauses are flagged so every location is named.
        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.All(diags, d => Assert.Contains("bound", d.Message));
        // Locations point at each `check` keyword, on distinct lines.
        Assert.Equal(new[] { 4, 5 }, diags.Select(d => d.Location.Line).OrderBy(l => l).ToArray());
        Assert.All(diags, d => Assert.Equal(3, d.Location.Column));
    }

    [Fact]
    public void DuplicateLabel_OnShapeInvariants_IsFlagged()
    {
        var diags = Duplicates("""
            module Test.Labels

            shape Order {
              Items: List
              check "guard" Items.Length > 0 rejects EmptyOrder
              check "guard" Items.Length < 99 rejects TooBig
            }
            """);
        Assert.Equal(2, diags.Count);
    }

    [Fact]
    public void DuplicateLabel_OnFunctionPreconditions_IsFlagged()
    {
        var diags = Duplicates("""
            module Test.Labels

            pure Compute(a: Integer, b: Integer): Integer
              rejects CalcError
              check "nonneg" a >= 0 rejects CalcError.InvalidInput
              check "nonneg" b >= 0 rejects CalcError.InvalidInput
            {
              return a + b;
            }
            """);
        Assert.Equal(2, diags.Count);
    }

    [Fact]
    public void DuplicateLabel_AcrossArrowsInSameTransitionsBlock_IsFlagged()
    {
        var diags = Duplicates("""
            module Test.Labels

            shape Doc {
              State: DocState
              transitions on State {
                Move(user: User) {
                  Draft => Submitted
                    check "auth" user.IsActive rejects DocError.Unauthorized
                  Submitted => Approved
                    check "auth" user.IsAdmin rejects DocError.Unauthorized
                }
              }
            }
            """);
        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Contains("transitions block", d.Message));
    }

    [Fact]
    public void SameLabel_OnInvariantAndTransitionArrow_AreIndependentScopes()
    {
        // A shape's invariant checks and its transitions block are distinct
        // label scopes, so re-using a label across them is allowed.
        var diags = Duplicates("""
            module Test.Labels

            shape Doc {
              State: DocState
              check "shared" State != DocState.Void rejects DocError.Invalid
              transitions on State {
                Move(user: User) {
                  Draft => Submitted
                    check "shared" user.IsActive rejects DocError.Unauthorized
                }
              }
            }
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void SameLabel_AcrossDifferentDeclarations_IsAllowed()
    {
        var diags = Duplicates("""
            module Test.Labels

            type Age: Integer
              check "bound" value >= 18 rejects TooYoung

            type Weight: Integer
              check "bound" value >= 0 rejects Negative
            """);
        Assert.Empty(diags);
    }

    // =========================================================================
    // Format — TRULIC2075
    // =========================================================================

    [Theory]
    [InlineData("1abc")]     // leading digit
    [InlineData("-abc")]     // leading hyphen
    [InlineData("_abc")]     // leading underscore
    [InlineData("has space")]
    [InlineData("has.dot")]
    [InlineData("bang!")]
    [InlineData("")]          // empty string label
    public void MalformedLabel_IsFlagged_WithTRULIC2075(string label)
    {
        var diags = Malformed($$"""
            module Test.Labels

            type Age: Integer
              check "{{label}}" value >= 18 rejects InvalidAge
            """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains(label, d.Message);
        Assert.Equal(4, d.Location.Line);
        Assert.Equal(3, d.Location.Column);
    }

    [Fact]
    public void LabelExceeding48Characters_IsFlagged()
    {
        var tooLong = new string('a', 49);
        var diags = Malformed($"""
            module Test.Labels

            type Age: Integer
              check "{tooLong}" value >= 18 rejects InvalidAge
            """);
        Assert.Single(diags);
    }

    // =========================================================================
    // All errors reported — independent problems each surface
    // =========================================================================

    [Fact]
    public void MultipleMalformedLabels_AreAllReported()
    {
        var diags = Malformed("""
            module Test.Labels

            type Age: Integer
              check "1bad" value >= 0 rejects E
              check "also bad" value <= 9 rejects E
            """);
        Assert.Equal(2, diags.Count);
    }

    [Fact]
    public void MalformedAndDuplicate_AreBothReportedIndependently()
    {
        // A malformed format error and a separate duplicate error both surface.
        var all = Analyze("""
            module Test.Labels

            type Age: Integer
              check "bad!" value >= 0 rejects E
              check "dup" value <= 9 rejects E
              check "dup" value <= 8 rejects E
            """);
        Assert.Single(all, d => d.Code == DiagnosticCodes.InvalidCheckLabelFormat);
        Assert.Equal(2, all.Count(d => d.Code == DiagnosticCodes.DuplicateCheckLabel));
    }
}
