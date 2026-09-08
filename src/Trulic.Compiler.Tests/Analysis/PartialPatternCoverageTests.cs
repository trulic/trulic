using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// TRULIC2077 over the pattern-shape axis. A variant is covered by an arm that
/// matches EVERY value of it; an arm that constrains a payload field covers a
/// subset, so the union still has an uncovered variant.
/// <para>
/// The rule read the variant NAME an arm concerns and credited the whole
/// variant for it, which is a different question from what the arm covers. The
/// two questions have separate owners: <c>ResolveMatchSubject</c> reads the
/// name to find the subject's union, and coverage reads
/// <c>MatchArmSubsumption.FullyCoveredVariant</c>.
/// </para>
/// <para>
/// The emit-and-execute twin is
/// <c>Trulic.Compiler.Tests.E2E.MatchCoverageAgreementGridTests</c>, which
/// crosses this axis with what the emitted <c>switch</c> does at run time.
/// </para>
/// </summary>
public class PartialPatternCoverageTests
{
    private const string Union = """
        module Test.PartialCoverage

        union Shape {
          Rect(Width: Integer, Height: Integer)
          Circle(R: Integer)
        }


        """;

    private static IReadOnlyList<Diagnostic> Analyze(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return TransitionAnalyzer.CheckMatchExhaustiveness(module, symbols);
    }

    private static List<Diagnostic> Uncovered(string arms) =>
        Analyze(Union + "pure Area(s: Shape): Integer {\n  return match s {\n" + arms + "\n  };\n}\n")
            .Where(d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch)
            .ToList();

    /// <summary>
    /// The audit's repro (#979). Every field carries a literal, so the arm
    /// matches one <c>Rect</c> and the arm set covers no other.
    /// </summary>
    [Fact]
    public void BracedPatternWithLiteralFields_LeavesTheVariantUncovered()
    {
        var diagnostic = Assert.Single(Uncovered("""
                Rect { Width: 1, Height: 1 } => 1
                Circle(r) => r
            """));

        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal(
            "Match on 'Shape' does not cover variant 'Rect'",
            diagnostic.Message);
        Assert.Equal(
            "Arm 1 matches only some 'Rect' values because it constrains a field. "
            + "Add an arm that binds every field, or an unguarded wildcard (_) arm.",
            diagnostic.Help);
        // The `match` keyword, line 9 of the assembled module: the diagnostic
        // points at the match, not at the union or the function.
        Assert.Equal(9, diagnostic.Location.Line);
    }

    /// <summary>
    /// One literal field is enough: the arm still declines every
    /// <c>Rect</c> whose <c>Width</c> is not 1.
    /// </summary>
    [Fact]
    public void BracedPatternWithOneLiteralField_LeavesTheVariantUncovered()
    {
        var diagnostic = Assert.Single(Uncovered("""
                Rect { Width: 1, Height: h } => h
                Circle(r) => r
            """));

        Assert.Equal("Match on 'Shape' does not cover variant 'Rect'", diagnostic.Message);
    }

    /// <summary>
    /// The positional form of the same defect. A one-field variant may be
    /// destructured positionally (ADR-0013 requires the named record at arity
    /// two and above), so this is the route a literal payload takes there.
    /// </summary>
    [Fact]
    public void PositionalPatternWithALiteralPayload_LeavesTheVariantUncovered()
    {
        var diagnostic = Assert.Single(Uncovered("""
                Rect { Width: w, Height: h } => w * h
                Circle(3) => 9
            """));

        Assert.Equal("Match on 'Shape' does not cover variant 'Circle'", diagnostic.Message);
        Assert.Equal(
            "Arm 2 matches only some 'Circle' values because it constrains a field. "
            + "Add an arm that binds every field, or an unguarded wildcard (_) arm.",
            diagnostic.Help);
    }

    /// <summary>
    /// Both variants partial: two diagnostics, one per variant, and the count
    /// is asserted so a rule that reports the first and stops is red.
    /// </summary>
    [Fact]
    public void EveryPartiallyCoveredVariant_IsReported()
    {
        var diagnostics = Uncovered("""
                Rect { Width: 1, Height: 1 } => 1
                Circle(3) => 9
            """);

        Assert.Equal(2, diagnostics.Count);
        Assert.Equal(
            ["Match on 'Shape' does not cover variant 'Circle'",
             "Match on 'Shape' does not cover variant 'Rect'"],
            diagnostics.Select(d => d.Message).OrderBy(m => m, StringComparer.Ordinal));
    }

    /// <summary>
    /// The variant a partial arm names, and no arm covers, reads as a plain
    /// miss: the help must name the missing arm rather than an arm that
    /// constrains a field, because there is none.
    /// </summary>
    [Fact]
    public void AVariantNoArmNames_KeepsTheMissingArmRemedy()
    {
        var diagnostic = Assert.Single(Uncovered("""
                Rect { Width: w, Height: h } => w * h
            """));

        Assert.Equal("Match on 'Shape' does not cover variant 'Circle'", diagnostic.Message);
        Assert.Equal(
            "Add an arm for 'Circle', or an unguarded wildcard (_) arm.",
            diagnostic.Help);
    }

    /// <summary>
    /// The silence corpus: every arm shape that DOES cover its variant. A
    /// diagnostic here is a false positive on legal code, which the rule's
    /// band-2 non-overridable severity makes unsuppressable.
    /// </summary>
    [Theory]
    [InlineData("bare", "    Rect => 1\n    Circle => 2")]
    [InlineData("qualified", "    Shape.Rect => 1\n    Shape.Circle => 2")]
    [InlineData("braced binding", "    Rect { Width: w, Height: h } => w * h\n    Circle(r) => r")]
    [InlineData("braced discard", "    Rect { Width: _, Height: _ } => 1\n    Circle(r) => r")]
    [InlineData("positional binding", "    Rect { Width: w, Height: h } => w * h\n    Circle(r) => r")]
    [InlineData("positional discard", "    Rect { Width: w, Height: h } => w * h\n    Circle(_) => 9")]
    [InlineData("braced arity one", "    Rect { Width: w, Height: h } => w * h\n    Circle { R: r } => r")]
    [InlineData("wildcard", "    _ => 0")]
    [InlineData("partial then total", "    Rect { Width: 1, Height: 1 } => 1\n    Rect { Width: w, Height: h } => w * h\n    Circle(r) => r")]
    [InlineData("partial then wildcard", "    Rect { Width: 1, Height: 1 } => 1\n    _ => 0")]
    public void ATotalArmSet_DrawsNothing(string shape, string arms)
    {
        Assert.True(Uncovered(arms).Count == 0, shape);
    }

    /// <summary>
    /// A guard is an arbitrary runtime predicate, so a guarded arm covers
    /// nothing whatever its pattern shape — the rule the totality owner already
    /// applies, asserted here on the coverage rule as well.
    /// </summary>
    [Fact]
    public void AGuardedTotalArm_CoversNothing()
    {
        var diagnostic = Assert.Single(Uncovered("""
                Rect { Width: w, Height: h } when w > 0 => w * h
                Circle(r) => r
            """));

        Assert.Equal("Match on 'Shape' does not cover variant 'Rect'", diagnostic.Message);
        Assert.Equal(
            "Add an arm for 'Rect', or an unguarded wildcard (_) arm.",
            diagnostic.Help);
    }

    /// <summary>
    /// A guarded arm beside an unguarded total one for the same variant is
    /// covered by the unguarded arm, so the guard costs nothing.
    /// </summary>
    [Fact]
    public void AGuardedArmBesideAnUnguardedTotalOne_DrawsNothing()
    {
        Assert.Empty(Uncovered("""
                Rect { Width: w, Height: h } when w > 0 => w * h
                Rect { Width: w, Height: h } => 0
                Circle(r) => r
            """));
    }
}
