using System.Diagnostics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

[CollectionDefinition("Coverage performance", DisableParallelization = true)]
public sealed class CoveragePerformanceIsolation { }

/// <summary>
/// The two value-pattern rules added together because they share one seam — the
/// subject's positively-resolved terminal type:
/// <list type="bullet">
///   <item><description>TRULIC2101 (#642) — a literal pattern of the wrong
///   scalar class. Hard error.</description></item>
///   <item><description>TRULIC2102 (#599) — a match nothing closes that no other
///   rule already reported. Band-2 overridable warning.</description></item>
/// </list>
/// <para>
/// The corpus supplies NO evidence for either (AGENTS.md): nothing in it is
/// written to exercise these rules, so a clean sweep says nothing. The over-fire cases
/// are therefore written out explicitly here, and the emit-and-execute twins
/// live in <c>Trulic.Compiler.Tests.E2E.ValueMatchExhaustivenessE2ETests</c>.
/// </para>
/// </summary>
[Collection("Coverage performance")]
public class ValueMatchExhaustivenessTests
{
    /// <summary>
    /// The MODULE-level entry point — the one <c>SemanticAnalyzer</c> uses.
    /// </summary>
    private static IReadOnlyList<Diagnostic> Analyze(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return TransitionAnalyzer.CheckMatchExhaustiveness(module, symbols);
    }

    private static List<Diagnostic> Of(string source, string code) =>
        Analyze(source).Where(d => d.Code == code).ToList();

    private static List<Diagnostic> TypeMismatches(string source) =>
        Of(source, DiagnosticCodes.LiteralPatternTypeMismatch);

    private static List<Diagnostic> Unclosed(string source) =>
        Of(source, DiagnosticCodes.NonExhaustiveValueMatch);

    /// <summary>
    /// The PIPELINE entry point, with the module set in hand. Both rules read
    /// the subject's terminal through <c>VariantDomains.DomainThroughAliases</c>
    /// on this path and through the single-table alias walk on the one above,
    /// and the two walks do not always agree — the shadowed-built-in case is
    /// exactly where they diverge, so it can only be asserted here.
    /// </summary>
    private static List<Diagnostic> PipelineOf(string source, string code) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Code == code).ToList();

    // -----------------------------------------------------------------------
    // TRULIC2102 (#599) — the issue repro and its axes
    // -----------------------------------------------------------------------

    [Fact]
    public void UnguardedLiteralMatch_NoCatchAll_ProducesTRULIC2102()
    {
        // #599's exact repro. The failure TRULIC2102 warns about is a run-time
        // one: `Name(3)` reaches the fallback the emitter synthesises and throws
        // InvalidOperationException("Non-exhaustive match"). The warning is
        // overridable, so that throw stays reachable by choice rather than by
        // silence.
        var diag = Assert.Single(Unclosed("""
            module Test.Value
            pure Name(n: Integer): String {
              return match n {
                1 => "one"
                2 => "two"
              };
            }
            """));

        Assert.Equal("TRULIC2102", diag.Code);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        // Names the subject and the domain, so the author can locate it.
        Assert.Contains("match on 'n'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("Integer", diag.Message, StringComparison.Ordinal);
        Assert.True(diag.Location.Line > 0 && diag.Location.Column > 0);
    }

    [Theory]
    // Every scalar domain the rule owns, so it is not pinned on Integer alone.
    [InlineData("Integer", "1", "2")]
    [InlineData("String", "\"a\"", "\"b\"")]
    [InlineData("Decimal", "1.0", "2.0")]
    public void UnclosedLiteralMatch_FiresForEveryOpenScalarDomain(
        string type, string first, string second)
    {
        Assert.Single(Unclosed($$"""
            module Test.Value
            pure Pick(v: {{type}}): Integer {
              return match v {
                {{first}} => 1
                {{second}} => 2
              };
            }
            """));
    }

    [Fact]
    public void BooleanSubject_MissingFalse_ProducesTRULIC2102()
    {
        // The rule is "nothing closes this match", not "the domain is open": a
        // CLOSED domain left half-covered throws exactly the same way.
        Assert.Single(Unclosed("""
            module Test.Value
            pure Pick(b: Boolean): Integer {
              return match b {
                true => 1
              };
            }
            """));
    }

    [Fact]
    public void AliasOverInteger_IsFollowedToItsTerminal()
    {
        // The subject's ALIAS name is not the domain — the terminal of its chain
        // is. Reading the alias name would leave every refined-alias subject
        // undiagnosed.
        Assert.Single(Unclosed("""
            module Test.Value
            type Score: Integer
            pure Pick(s: Score): Integer {
              return match s {
                1 => 1
                2 => 2
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // TRULIC2102 — the silence corpus. Legal programs it must stay quiet on.
    // -----------------------------------------------------------------------

    [Fact]
    public void UnguardedWildcard_ClosesTheMatch_Silently()
    {
        Assert.Empty(Unclosed("""
            module Test.Value
            pure Name(n: Integer): String {
              return match n {
                1 => "one"
                _ => "many"
              };
            }
            """));
    }

    [Fact]
    public void BooleanSubject_BothValues_ClosesTheMatch_Silently()
    {
        // No wildcard at all, and still total. A rule that required a `_` would
        // fire here — unsuppressably wrong advice on an exhaustive match.
        Assert.Empty(Unclosed("""
            module Test.Value
            pure Pick(b: Boolean): Integer {
              return match b {
                true => 1
                false => 2
              };
            }
            """));
    }

    [Fact]
    public void FullVariantCover_IsSilent()
    {
        // A union subject covered by its variants closes the match in Trulic.
        Assert.Empty(Unclosed("""
            module Test.Value
            union Status { Draft, Active }
            pure Pick(s: Status): Integer {
              return match s {
                Draft => 1
                Active => 2
              };
            }
            """));
    }

    [Fact]
    public void UncoveredUnionVariant_IsTRULIC2077sAlone()
    {
        // The residual must never double-report. TRULIC2077 owns the variant
        // half; asserted in BOTH directions so the residual cannot quietly take
        // it over, nor quietly stop deferring.
        const string source = """
            module Test.Value
            union Status { Draft, Active, Cancelled }
            pure Pick(s: Status): Integer {
              return match s {
                Draft => 1
                Active => 2
              };
            }
            """;
        Assert.Empty(Unclosed(source));
        Assert.NotEmpty(Of(source, DiagnosticCodes.NonExhaustiveVariantMatch));
    }

    [Fact]
    public void ComparisonPatterns_AreTRULIC2030sAlone()
    {
        const string source = """
            module Test.Value
            pure Pick(n: Integer): Integer {
              return match n {
                > 10 => 1
                < 0 => 2
              };
            }
            """;
        Assert.Empty(Unclosed(source));
        Assert.NotEmpty(Of(source, DiagnosticCodes.NonExhaustiveMatch));
    }

    [Theory]
    [InlineData("> 0 => 1\n    <= 0 => 2", false)]
    [InlineData("> 0 => 1\n    < 0 => 2", true)]
    [InlineData("<= 0 => 1\n    >= 2 => 2", true)]
    [InlineData("<= 0 => 1\n    >= 1 => 2", false)]
    [InlineData("<= 9223372036854775807 => 1", false)]
    public void IntegerIntervals_DeriveCoverageOverTheHostRange(string arms, bool warns)
    {
        var source = $$"""
            module Test.Interval
            pure Pick(n: Integer): Integer {
              return match n {
                {{arms}}
              };
            }
            """;
        Assert.Equal(warns, PipelineOf(source.ReplaceLineEndings("\n"), DiagnosticCodes.NonExhaustiveMatch).Count > 0);
    }

    [Theory]
    [InlineData("> 0.0 => 1\n    <= 0.0 => 2", false)]
    [InlineData("> 0.0 => 1\n    < 0.0 => 2", true)]
    public void DecimalIntervals_RespectOpenAndClosedEndpoints(string arms, bool warns)
    {
        var source = $$"""
            module Test.DecimalInterval
            pure Pick(n: Decimal): Integer {
              return match n {
                {{arms}}
              };
            }
            """;
        Assert.Equal(warns, PipelineOf(
            source.ReplaceLineEndings("\n"), DiagnosticCodes.NonExhaustiveMatch).Count > 0);
    }

    [Theory]
    [InlineData("> 0.0 => 1\n    >= 0.0 => 2\n    < 0.0 => 3\n    1.0 => 4\n    _ => 5", 2)]
    [InlineData(">= 0.0 => 1\n    > 0.0 => 2\n    < 0.0 => 3\n    1.0 => 4\n    _ => 5", 3)]
    [InlineData("< 0.5 => 1\n    > 0.5 => 2\n    0.5 => 3\n    _ => 4", 1)]
    [InlineData("> 0.5 => 1\n    < 0.5 => 2\n    0.5 => 3\n    _ => 4", 1)]
    public void DecimalCloser_UsesTheMatrixForEveryEndpointOrder(string arms, int unreachable)
    {
        var diagnostics = PipelineOf($$"""
            module Test.DecimalCloser
            pure Pick(n: Decimal): Integer {
              return match n {
                {{arms}}
              };
            }
            """.ReplaceLineEndings("\n"), DiagnosticCodes.UnreachableMatchArm);

        Assert.Equal(unreachable, diagnostics.Count);
    }

    [Theory]
    [InlineData(">= (-9223372036854775808) => 1")]
    [InlineData("<= 0x7FFFFFFFFFFFFFFF => 1")]
    public void IntegerBoundaryComparisons_ReadEveryIntegerLiteralSpelling(string arm)
    {
        Assert.Empty(PipelineOf($$"""
            module Test.IntegerBoundary
            pure Pick(n: Integer): Integer {
              return match n {
                {{arm}}
              };
            }
            """.ReplaceLineEndings("\n"), DiagnosticCodes.NonExhaustiveMatch));
    }

    [Theory]
    [InlineData("Leaf => 1\n    Node { Left: Leaf, Right: r } => 2\n    Node { Left: Node, Right: r } => 3", false)]
    [InlineData("Leaf => 1\n    Node { Left: Leaf, Right: r } => 2", true)]
    public void RecursiveUnion_ReentryKeepsItsConstructors(string arms, bool missing)
    {
        var diagnostics = PipelineOf($$"""
            module Test.RecursiveCoverage
            union Tree {
              Leaf
              Node(Left: Tree, Right: Tree)
            }
            pure Pick(t: Tree): Integer {
              return match t {
                {{arms}}
              };
            }
            """.ReplaceLineEndings("\n"), DiagnosticCodes.NonExhaustiveVariantMatch);

        Assert.Equal(missing, diagnostics.Count > 0);
    }

    [Theory]
    [InlineData(false, false, false, 2)]
    [InlineData(false, false, true, 2)]
    [InlineData(false, true, false, 2)]
    [InlineData(false, true, true, 2)]
    [InlineData(true, false, false, 2)]
    [InlineData(true, false, true, 2)]
    [InlineData(true, true, false, 2)]
    [InlineData(true, true, true, 2)]
    [InlineData(false, false, false, 4)]
    [InlineData(false, false, true, 4)]
    [InlineData(false, true, false, 4)]
    [InlineData(false, true, true, 4)]
    [InlineData(true, false, false, 4)]
    [InlineData(true, false, true, 4)]
    [InlineData(true, true, false, 4)]
    [InlineData(true, true, true, 4)]
    public void RecursiveCoverageGrid_UnfoldsToThePatternDepth(
        bool generic, bool payload, bool missing, int depth)
    {
        var parameter = generic ? "<T>" : "";
        var recursiveArgument = generic ? "<T>" : "";
        var subjectArgument = generic ? "<Boolean>" : "";
        var valueType = generic ? "T" : "Boolean";
        var leafDeclaration = payload ? $"(Value: {valueType})" : "";
        var leafArms = payload
            ? "    Leaf(true) => 1\n    Leaf(false) => 2\n"
            : "    Leaf => 1\n";
        var guardedLeaf = payload ? "Leaf(true)" : "Leaf";
        static string WrapLeft(string pattern, int count)
        {
            for (var level = 0; level < count; level++)
                pattern = $"Node {{ Left: {pattern}, Right: r{level} }}";
            return pattern;
        }
        var nestedArms = string.Join("", Enumerable.Range(1, depth - 1)
            .Select(level => $"    {WrapLeft("Leaf", level)} => {level + 2}\n"));
        var last = missing ? "" : $"    {WrapLeft("Node", depth - 1)} => {depth + 2}\n";
        var source = $$"""
            module Test.RecursiveDepth
            union Tree{{parameter}} {
              Leaf{{leafDeclaration}}
              Node(Left: Tree{{recursiveArgument}}, Right: Tree{{recursiveArgument}})
            }
            pure Pick(t: Tree{{subjectArgument}}, flag: Boolean): Integer {
              return match t {
                {{guardedLeaf}} when flag => 0
            {{leafArms}}{{nestedArms}}{{last}}  };
            }
            """;

        source = source.ReplaceLineEndings("\n");
        var diagnostics = PipelineOf(source, DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.Equal(missing, diagnostics.Count > 0);
        if (!missing)
            Assert.DoesNotContain(Analyze(source), diagnostic =>
                diagnostic.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
    }

    [Theory]
    [InlineData("<= 0.0 => 1\n    >= 0.0000000000000000000000000001 => 2")]
    [InlineData("<= 0.5 => 1\n    >= 0.5000000000000000000000000001 => 2")]
    public void DecimalAdjacentValues_LeaveNoDenseRealGap(string arms)
    {
        Assert.Empty(PipelineOf($$"""
            module Test.DecimalAdjacent
            pure Pick(n: Decimal): Integer {
              return match n {
                {{arms}}
              };
            }
            """.ReplaceLineEndings("\n"), DiagnosticCodes.NonExhaustiveMatch));
    }

    [Fact]
    public void NegativeZero_LeavesTheDecimalGapBeforeOneOpen()
    {
        var diagnostics = PipelineOf("""
            module Test.NegativeZeroProduct
            union U { P(X: Decimal, Y: Boolean) }
            pure Pick(u: U): Integer {
              return match u {
                P { X: <= (-0.0), Y: _ } => 1
                P { X: >= 1.0, Y: _ } => 2
              };
            }
            """, DiagnosticCodes.NonExhaustiveVariantMatch);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Contains("P", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NegativeZero_AndItsAdjacentSuccessor_CloseDecimal()
    {
        Assert.Empty(PipelineOf($$"""
            module Test.NegativeZeroAdjacent
            pure Pick(n: Decimal): Integer {
              return match n {
                <= (-0.0) => 1
                >= 0.0000000000000000000000000001 => 2
              };
            }
            """, DiagnosticCodes.NonExhaustiveMatch));
    }

    public enum AggregateCoverageKind { Shape, Entity }

    public enum AggregateCoverageRoute { Direct, Nested }

    [Theory]
    [InlineData(AggregateCoverageKind.Shape, AggregateCoverageRoute.Direct, false)]
    [InlineData(AggregateCoverageKind.Shape, AggregateCoverageRoute.Direct, true)]
    [InlineData(AggregateCoverageKind.Shape, AggregateCoverageRoute.Nested, false)]
    [InlineData(AggregateCoverageKind.Shape, AggregateCoverageRoute.Nested, true)]
    [InlineData(AggregateCoverageKind.Entity, AggregateCoverageRoute.Direct, false)]
    [InlineData(AggregateCoverageKind.Entity, AggregateCoverageRoute.Direct, true)]
    [InlineData(AggregateCoverageKind.Entity, AggregateCoverageRoute.Nested, false)]
    [InlineData(AggregateCoverageKind.Entity, AggregateCoverageRoute.Nested, true)]
    public void AggregateProducts_DeriveCoverageFromTheirFields(
        AggregateCoverageKind kind, AggregateCoverageRoute route, bool missing)
    {
        var declaration = kind == AggregateCoverageKind.Shape
            ? "shape Pt {\n  X: Integer\n  Y: Boolean\n}"
            : "entity Pt(Id) {\n  Id: Integer\n  X: Integer\n  Y: Boolean\n}";
        var parameter = route == AggregateCoverageRoute.Direct ? "p: Pt" : "p: Box";
        var head = route == AggregateCoverageRoute.Direct ? "Pt" : "Holds { Value: Pt";
        var tail = route == AggregateCoverageRoute.Direct ? "" : " }";
        var third = missing ? "> 0" : ">= 0";
        var other = route == AggregateCoverageRoute.Direct ? "" : "    Empty => 0\n";
        var guarded = route == AggregateCoverageRoute.Direct ? "    _ when flag => 9\n" : "";
        var source = $$"""
            module Test.AggregateCoverage
            {{declaration}}
            union Box { Holds(Value: Pt), Empty }
            pure Pick({{parameter}}, flag: Boolean): Integer {
              return match p {
                {{head}} { X: < 0, Y: _ }{{tail}} => 1
                {{head}} { X: >= 0, Y: true }{{tail}} => 2
                {{head}} { X: {{third}}, Y: false }{{tail}} => 3
            {{other}}{{guarded}}  };
            }
            """.ReplaceLineEndings("\n");

        var code = route == AggregateCoverageRoute.Direct
            ? DiagnosticCodes.GuardedArmCannotCloseMatch
            : DiagnosticCodes.NonExhaustiveVariantMatch;
        Assert.Equal(missing, PipelineOf(source, code).Count > 0);
        if (!missing)
            Assert.DoesNotContain(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
                diagnostic => diagnostic.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void UnguardedAggregateProductGaps_ReportTRULIC2102(
        bool entity, bool singleBooleanField)
    {
        var declaration = entity
            ? "entity Pt(Id) {\n  Id: Integer\n  X: Integer\n  Y: Boolean\n}"
            : "shape Pt {\n  X: Integer\n  Y: Boolean\n}";
        var arms = singleBooleanField
            ? "    Pt { X: _, Y: true } => 1"
            : "    Pt { X: < 0, Y: _ } => 1\n"
              + "    Pt { X: >= 0, Y: true } => 2\n"
              + "    Pt { X: > 0, Y: false } => 3";
        var source = $$"""
            module Test.AggregateResidual
            {{declaration}}
            pure Pick(p: Pt): Integer {
              return match p {
            {{arms}}
              };
            }
            """.ReplaceLineEndings("\n");

        Assert.Single(PipelineOf(source, DiagnosticCodes.NonExhaustiveValueMatch));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AliasSpelledAggregateHeads_CloseTheirProduct(bool entity)
    {
        var declaration = entity
            ? "entity Pt(Id) {\n  Id: Integer\n  X: Boolean\n}"
            : "shape Pt {\n  X: Boolean\n}";
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.AggregateAlias
            {{declaration}}
            type Point: Pt
            pure Pick(p: Point, flag: Boolean): Integer {
              return match p {
                Point { X: true } => 1
                Point { X: false } => 2
                _ when flag => 3
              };
            }
            """)]).Diagnostics;

        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Code is
            DiagnosticCodes.GuardedArmCannotCloseMatch or
            DiagnosticCodes.NonExhaustiveValueMatch or
            DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    [Fact]
    public void GenericAggregatePatternFieldsUseTheClosedSubjectInstantiation()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test.GenericAggregatePattern
            shape Box<T> { V: T }
            pure Wrong(box: Box<Integer>): Integer {
              return match box {
                Box { V: true } => 1
                _ => 0
              };
            }
            pure PickOption(box: Box<Option<Integer>>): Integer {
              return match box {
                Box { V: Some(_) } => 1
                Box { V: None } => 0
              };
            }
            """)]).Diagnostics;

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.UnknownVariantPattern);
    }

    [Theory]
    [InlineData("Box<Boolean> { V: false }", "Box<Boolean>")]
    [InlineData("BoolBox { V: 1 }", "BoolBox")]
    public void WrongAggregateInstantiationHeads_ReportTheDeclaredTypeMismatch(string head, string renderedHead)
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.WrongAggregateInstantiation
            shape Box<T> { V: T }
            type BoolBox: Box<Boolean>

            pure Pick(box: Box<Integer>): Integer {
              return match box {
                {{head}} => 1
                _ => 0
              };
            }
            """)]).Diagnostics;

        var mismatch = Assert.Single(diagnostics,
            diagnostic => diagnostic.Code == DiagnosticCodes.DeclaredTypeMismatch);
        Assert.Equal(7, mismatch.Location.Line);
        Assert.Equal(
            $"the arm head `{renderedHead}` is not the subject's type `Box<Integer>`, so it can never match",
            mismatch.Message);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.LiteralPatternTypeMismatch);
    }

    [Fact]
    public void AContainedNumericArmWithoutACloser_DoesNotCrashTheReasonBuilder()
    {
        var diagnostics = PipelineOf("""
            module Test.NumericReason
            pure Pick(n: Integer): Integer {
              return match n {
                >= 0 => 1
                > 10 => 2
              };
            }
            """, DiagnosticCodes.UnreachableMatchArm);

        Assert.Single(diagnostics);
    }

    [Fact]
    public void AnExactLiteralCollision_IsNotAlsoNumericRedundancy()
    {
        const string source = """
            module Test.NumericCollision
            pure Pick(n: Integer): Integer {
              return match n {
                4 => 1
                5 => 2
                6 => 3
                5 => 4
                _ => 0
              };
            }
            """;

        Assert.Single(PipelineOf(source, DiagnosticCodes.LiteralPatternHostCollision));
        Assert.Empty(PipelineOf(source, DiagnosticCodes.UnreachableMatchArm));
    }

    [Fact]
    public void GuardedNonTotalMatch_IsTRULIC2097sAlone()
    {
        const string source = """
            module Test.Value
            pure Pick(n: Integer, p: String): Integer {
              return match n {
                1 => 1
                _ when p == "y" => 2
              };
            }
            """;
        Assert.Empty(Unclosed(source));
        Assert.NotEmpty(Of(source, DiagnosticCodes.GuardedArmCannotCloseMatch));
    }

    [Fact]
    public void MatchInALambdaBody_IsReported()
    {
        // This match throws at run time for any value other than 1 or 2 (#610).
        // The binder types `x` from the receiver.
        Assert.Single(Unclosed("""
            module Test.Value
            pure Pick(ns: List<Integer>): Boolean {
              return ns.any(x => match x {
                1 => true
                2 => false
              });
            }
            """));
    }

    [Fact]
    public void MatchInALambdaBody_OverAString_IsReported()
    {
        // No guard-cover proof models a String subject, so this warning is the
        // only report the match gets; "c" throws at run time.
        Assert.Single(Unclosed("""
            module Test.Value
            pure Keep(ns: List<Integer>, s: String): List<Integer> {
              return ns.filter(x => match s {
                "a" => true
                "b" => false
              });
            }
            """));
    }

    [Fact]
    public void MatchInALambdaBody_ReadsTheLambdaParameter_NotTheOuterNameItShadows()
    {
        // The flat root scope types `s` as the outer union; the binder types
        // it as the receiver's Boolean element, which `true`/`false` close.
        Assert.Empty(Analyze("""
            module Test.Value
            union Color {
              Red
              Green
            }
            pure Keep(bs: List<Boolean>, s: Color): List<Boolean> {
              return bs.filter(s => match s {
                true => true
                false => false
              });
            }
            """));
    }

    [Fact]
    public void GuardedMatchInALambdaBody_OverABoolean_IsTRULIC2097()
    {
        // No guard-cover proof models a Boolean subject, so TRULIC2097 judges it.
        Assert.Single(Of("""
            module Test.Value
            pure Keep(xs: List<Integer>, b: Boolean, p: Boolean): List<Integer> {
              return xs.filter(x => match b {
                true => true
                _ when p => false
              });
            }
            """, DiagnosticCodes.GuardedArmCannotCloseMatch));
    }

    [Fact]
    public void GenericInstantiationSubject_Declines()
    {
        // probes/637-option-subject-match, measured: `Option<Boolean>` is closed
        // by `Some`/`None`, arms this rule cannot read. Calling it "specific
        // values of Option" was a wrong positive — the first revision did.
        Assert.Empty(Unclosed("""
            module Test.Value
            pure Describe(n: Option<Boolean>): Integer {
              return match n {
                Some(b) => 1
                None => 0
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // TRULIC2101 (#642) — the issue repro and its axes
    // -----------------------------------------------------------------------

    [Fact]
    public void BooleanLiteralOverIntegerSubject_ProducesTRULIC2101()
    {
        // #642's exact repro. The failure TRULIC2101 replaces is two CS0029
        // conversion errors over generated C# the author never wrote — one per
        // arm, which is why both are asserted here.
        var diags = TypeMismatches("""
            module Test.Value
            pure Pick(n: Integer): Integer {
              return match n {
                true => 1
                false => 2
                _ => 3
              };
            }
            """);

        // BOTH ill-typed arms, not just the first — all errors are reported.
        Assert.Equal(2, diags.Count);
        foreach (var d in diags)
        {
            Assert.Equal("TRULIC2101", d.Code);
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            // Names both types so the author can map the arm to the subject.
            Assert.Contains("Boolean literal", d.Message, StringComparison.Ordinal);
            Assert.Contains("Integer", d.Message, StringComparison.Ordinal);
            Assert.True(d.Location.Line > 0 && d.Location.Column > 0);
        }
        // Distinct arm locations, so the report points at the arms rather than
        // repeating the match's own position.
        Assert.Equal(2, diags.Select(d => d.Location.Line).Distinct().Count());
    }

    [Theory]
    // The class cross, in both directions, so the rule cannot be one-sided.
    [InlineData("Integer", "true")]
    [InlineData("Integer", "\"a\"")]
    [InlineData("Boolean", "1")]
    [InlineData("Boolean", "\"a\"")]
    [InlineData("String", "1")]
    [InlineData("String", "true")]
    [InlineData("Decimal", "true")]
    [InlineData("Decimal", "\"a\"")]
    public void MismatchedLiteralClass_Fires(string subjectType, string literal)
    {
        Assert.Single(TypeMismatches($$"""
            module Test.Value
            pure Pick(v: {{subjectType}}): Integer {
              return match v {
                {{literal}} => 1
                _ => 2
              };
            }
            """));
    }

    [Theory]
    // The SILENCE half of the same cross, generated from the same axes.
    [InlineData("Integer", "1")]
    [InlineData("Boolean", "true")]
    [InlineData("String", "\"a\"")]
    [InlineData("Decimal", "1.0")]
    // Integer widens to Decimal: `case 1:` over a decimal is legal C#.
    [InlineData("Decimal", "1")]
    public void MatchingLiteralClass_IsSilent(string subjectType, string literal)
    {
        Assert.Empty(TypeMismatches($$"""
            module Test.Value
            pure Pick(v: {{subjectType}}): Integer {
              return match v {
                {{literal}} => 1
                _ => 2
              };
            }
            """));
    }

    [Fact]
    public void NegativeLiteral_IsTypedThroughItsSign()
    {
        // The sign is part of the literal pattern. Dropping it would leave
        // every negative pattern untyped on both sides of this test.
        Assert.Empty(TypeMismatches("""
            module Test.Value
            pure Pick(n: Integer): Integer {
              return match n {
                -1 => 1
                _ => 2
              };
            }
            """));
        Assert.Single(TypeMismatches("""
            module Test.Value
            pure Pick(b: Boolean): Integer {
              return match b {
                -1 => 1
                _ => 2
              };
            }
            """));
    }

    [Fact]
    public void NegativeLiteralWithoutACatchAll_ProducesTRULIC2102()
    {
        var diagnostic = Assert.Single(Unclosed("""
            module Test.Value
            pure Pick(n: Integer): Integer {
              return match n {
                -1 => 1
              };
            }
            """));

        Assert.Equal(DiagnosticCodes.NonExhaustiveValueMatch, diagnostic.Code);
    }

    [Fact]
    public void AliasOverBoolean_TypesItsArmsFromTheTerminal()
    {
        Assert.Empty(TypeMismatches("""
            module Test.Value
            type Flag: Boolean
            pure Pick(f: Flag): Integer {
              return match f {
                true => 1
                false => 2
              };
            }
            """));
        Assert.Single(TypeMismatches("""
            module Test.Value
            type Flag: Boolean
            pure Pick(f: Flag): Integer {
              return match f {
                1 => 1
                _ => 2
              };
            }
            """));
    }

    [Fact]
    public void FieldSubject_ResolvesThroughItsShape()
    {
        Assert.Single(TypeMismatches("""
            module Test.Value
            shape Doc { N: Integer }
            pure Pick(d: Doc): Integer {
              return match d.N {
                true => 1
                _ => 2
              };
            }
            """));
    }

    [Theory]
    // An arm codegen DROPS has no emitted pattern to be ill-typed, so refusing
    // it would spend a non-overridable error on something the output does not
    // contain — both of these compile clean. The scope is the emission boundary
    // (`MatchArmSubsumption.LiveArms`), which drops more than the wildcard: the
    // second row is past the BOOLEAN closer, which the diagnostic boundary
    // (`ReachablePrefix`) does not reach.
    [InlineData("n: Integer", "n", "_ => 2\n    true => 1")]
    [InlineData("b: Boolean", "b", "true => 1\n    false => 2\n    \"a\" => 3")]
    public void DeadArm_IsNotTypeChecked(string param, string subject, string arms)
    {
        var source = $$"""
            module Test.Value
            pure Pick({{param}}): Integer {
              return match {{subject}} {
                {{arms}}
              };
            }
            """;

        Assert.Empty(TypeMismatches(source));

        // The arm is still reported DEAD — this removes one diagnostic, not
        // two. Asked of the PIPELINE, because the Boolean closer is one of the
        // things the rewriter's annotation supplies: TRULIC2049 reads it from
        // the tree, so the module-level entry point above cannot see the second
        // row's dead arm at all. TRULIC2101 does not depend on that annotation,
        // which is why its half of this test is asked at both altitudes.
        Assert.NotEmpty(PipelineOf(source, DiagnosticCodes.UnreachableMatchArm));
        Assert.Empty(PipelineOf(source, DiagnosticCodes.LiteralPatternTypeMismatch));
    }

    [Fact]
    public void LiveArmBeforeTheWildcard_IsStillTypeChecked()
    {
        // The silence above must not have been bought by disabling the rule:
        // the same two arms in the other order are live, and still refused.
        Assert.Single(TypeMismatches("""
            module Test.Value
            pure Pick(n: Integer): Integer {
              return match n {
                true => 1
                _ => 2
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Representability, not just class
    // -----------------------------------------------------------------------

    [Theory]
    // The classes agree on every row here — both numeric — and the subject's
    // host type still cannot hold the value. Each is a Roslyn error in the
    // emitted switch: CS0031/CS0266 for an `Integer`, CS0594 for a
    // `Decimal`.
    [InlineData("Integer", "9223372036854775808")]
    // With SEPARATORS, and out of range: the strip has to happen before the
    // parse or the value is unreadable and the check declines — a silence-only
    // fixture cannot tell those apart, so these rows are the ones that pin it.
    [InlineData("Integer", "9_223_372_036_854_775_808")]
    [InlineData("Integer", "0x1_0000_0000_0000_0000")]
    [InlineData("Integer", "-9223372036854775809")]
    [InlineData("Integer", "0xFFFFFFFFFFFFFFFF")]
    // Decimal's bound is representability, not a digit count:
    // 79228162514264337593543950335.9 is inside MaxValue's leading digits and
    // still unrepresentable, so a check that compared magnitudes would pass it.
    [InlineData("Decimal", "79228162514264337593543950336.0")]
    [InlineData("Decimal", "-79228162514264337593543950336.0")]
    [InlineData("Decimal", "79228162514264337593543950335.9")]
    [InlineData("Decimal", "792281625142643375935439503350000.0")]
    [InlineData("Decimal", "79228162514264337593543950336")]
    [InlineData("Decimal", "0.00000000000000000000000000001")]
    public void NumericLiteralOutsideTheSubjectsHostRange_Fires(string subjectType, string literal)
    {
        var diag = Assert.Single(TypeMismatches($$"""
            module Test.Value
            pure Pick(v: {{subjectType}}): Integer {
              return match v {
                {{literal}} => 1
                _ => 0
              };
            }
            """));

        // Names the value, the type and the range, so the author can act.
        Assert.Contains(subjectType, diag.Message, StringComparison.Ordinal);
        Assert.Contains("and holds", diag.Message, StringComparison.Ordinal);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
    }

    [Theory]
    // THE SILENCE HALF, at the boundaries — this is a non-overridable error, so
    // an off-by-one here refuses a legal program unsuppressably. Digit
    // separators are legal in both languages and must not read as out of range.
    [InlineData("Integer", "9223372036854775807")]
    [InlineData("Integer", "-9223372036854775808")]
    [InlineData("Integer", "-9223372036854775807")]
    [InlineData("Integer", "1_000")]
    [InlineData("Integer", "0xFF_FF")]
    [InlineData("Integer", "-0xFF")]
    [InlineData("Integer", "0x7FFF_FFFF_FFFF_FFFF")]
    // An integral literal well inside decimal's range, so the `Integer`
    // bounds must not be the ones consulted for a Fractional subject.
    [InlineData("Decimal", "9223372036854775808")]
    // Decimal's own boundary, and the small-scale value that rounds rather than
    // overflows — both compile.
    [InlineData("Decimal", "79228162514264337593543950335.0")]
    [InlineData("Decimal", "-79228162514264337593543950335.0")]
    [InlineData("Decimal", "1.5")]
    [InlineData("Decimal", "0xFF")]
    [InlineData("Decimal", "-0xFF")]
    public void NumericLiteralInsideTheSubjectsHostRange_IsSilent(string subjectType, string literal)
    {
        Assert.Empty(TypeMismatches($$"""
            module Test.Value
            pure Pick(v: {{subjectType}}): Integer {
              return match v {
                {{literal}} => 1
                _ => 0
              };
            }
            """));
    }

    [Fact]
    public void ADoubleNegativeLongMinimum_IsRefusedBeforeRangeAnalysis()
    {
        var (_, diagnostics) = TrulicParser.TryParse("""
            module Test.Value
            pure Pick(v: Integer): Integer {
              return match v {
                -(-9223372036854775808) => 1
                _ => 0
              };
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.UnexpectedToken, diagnostic.Code);
        Assert.Equal(new Trulic.Compiler.Ast.SourceLocation(4, 5), diagnostic.Location);
    }

    [Fact]
    public void WidthIsReadThroughTheAliasTerminal_NotTheAliasName()
    {
        // The range comes from what the terminal LOWERS to, so a refined alias
        // over Integer is bounded like an Integer — the same route the class
        // takes.
        Assert.Single(TypeMismatches("""
            module Test.Value
            type Small: Integer
            pure Pick(v: Small): Integer {
              return match v {
                9223372036854775808 => 1
                _ => 0
              };
            }
            """));
    }

    [Fact]
    public void AnOutOfRangeLiteralOnADeadArm_IsNotReported()
    {
        // The range check rides the same live-arm scope as the class check.
        // It must: an arm codegen drops has no emitted constant to be out of
        // range, so refusing it would spend a non-overridable error on a
        // pattern the output does not contain.
        Assert.Empty(TypeMismatches("""
            module Test.Value
            pure Pick(v: Integer): Integer {
              return match v {
                _ => 0
                9223372036854775808 => 1
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // What suppresses the residual
    // -----------------------------------------------------------------------

    [Theory]
    // The suppression is "any diagnostic for this match", not "any totality
    // diagnostic". Each of these is an OPEN domain with nothing closing it, so
    // TRULIC2102 would fire on its own; the collision code takes precedence.
    // TRULIC2087 owns value-equal String, Integer and Decimal literals.
    [InlineData("s: String", "s", "\"a\" => 1\n    \"a\" => 2", "TRULIC2087")]
    [InlineData("n: Integer", "n", "1 => 1\n    1 => 2", "TRULIC2087")]
    [InlineData("d: Decimal", "d", "1.0 => 1\n    1.0 => 2", "TRULIC2087")]
    public void AReachabilityOrCollisionCode_AlsoSuppressesTheResidual(
        string param, string subject, string arms, string expected)
    {
        var source = $$"""
            module Test.Value
            pure Pick({{param}}): Integer {
              return match {{subject}} {
                {{arms}}
              };
            }
            """;

        Assert.Empty(Unclosed(source));
        Assert.Contains(Analyze(source), d => d.Code == expected);
    }

    [Fact]
    public void TheSameArmSetWithoutTheCollision_DoesReportTheResidual()
    {
        // The control: remove the collision and the residual is exactly what
        // fires, so the suppression above is the reason for the silence and not
        // some other property of the fixture.
        var diag = Assert.Single(Unclosed("""
            module Test.Value
            pure Pick(s: String): Integer {
              return match s {
                "a" => 1
                "b" => 2
              };
            }
            """));
        Assert.Equal("TRULIC2102", diag.Code);
    }

    // -----------------------------------------------------------------------
    // Every position a literal can occupy in a pattern
    // -----------------------------------------------------------------------

    private const string PayloadUnion = "union U { V(N: Integer), W }";

    [Theory]
    // A literal is not only a top-level arm pattern. A destructuring arm carries
    // one per payload field, nests, and a comparison pattern carries one as its
    // operand — the emitter lowers all of them to constant patterns, so all of
    // them are the conversion error this rule replaces. Each row is CS0029 or
    // CS0031 in the emitted switch.
    [InlineData(PayloadUnion, "u: U", "V { N: true }")]
    [InlineData(PayloadUnion, "u: U", "V(true)")]
    [InlineData(PayloadUnion, "u: U", "V { N: \"a\" }")]
    [InlineData("union U { V(N: Integer), W }", "u: U", "V { N: 9223372036854775808 }")]
    [InlineData("shape Inner { M: Integer }\nunion U { V(N: Inner), W }", "u: U",
        "V { N: Inner { M: true } }")]
    [InlineData("shape S { M: Integer }", "s: S", "S { M: true }")]
    public void AnIllTypedLiteralAnywhereInThePattern_Fires(
        string declarations, string param, string pattern)
    {
        Assert.Single(TypeMismatches($$"""
            module Test.Value
            {{declarations}}
            pure Pick({{param}}): Integer {
              return match {{param.Split(':')[0].Trim()}} {
                {{pattern}} => 1
                _ => 0
              };
            }
            """));
    }

    [Fact]
    public void AComparisonOperand_IsTypedAgainstTheSubject()
    {
        // The operand of a relational pattern is compared against the SUBJECT,
        // not against a field, so it takes the subject's domain.
        Assert.Single(TypeMismatches("""
            module Test.Value
            pure Pick(n: Integer): Integer {
              return match n {
                >= true => 1
                _ => 0
              };
            }
            """));
    }

    [Theory]
    // THE SILENCE HALF, same positions with a literal that fits. A payload walk
    // that guessed field types rather than reading them would refuse these.
    [InlineData(PayloadUnion, "u: U", "V { N: 1 }")]
    [InlineData(PayloadUnion, "u: U", "V(1)")]
    [InlineData(PayloadUnion, "u: U", "V { N: 0xFF }")]
    [InlineData("union U { V(N: Integer), W }", "u: U", "V { N: 9223372036854775807 }")]
    [InlineData("shape Inner { M: Integer }\nunion U { V(N: Inner), W }", "u: U",
        "V { N: Inner { M: 1 } }")]
    [InlineData("shape S { M: Integer }", "s: S", "S { M: 1 }")]
    // A binding, not a literal — the walk must descend past it without
    // inventing a diagnostic.
    [InlineData(PayloadUnion, "u: U", "V { N: x }")]
    [InlineData(PayloadUnion, "u: U", "V(x)")]
    public void AWellTypedLiteralAnywhereInThePattern_IsSilent(
        string declarations, string param, string pattern)
    {
        Assert.Empty(TypeMismatches($$"""
            module Test.Value
            {{declarations}}
            pure Pick({{param}}): Integer {
              return match {{param.Split(':')[0].Trim()}} {
                {{pattern}} => 1
                _ => 0
              };
            }
            """));
    }

    /// <summary>
    /// ONE fixture in which a shape and a union variant share a name, so
    /// <c>(V, N)</c> keys two declarations with two different types. Every cell
    /// spells the same pattern head and the same field; the only thing that
    /// differs is the subject, and the verdict follows it.
    /// <para>
    /// This is what a precedence between the two indexes cannot express. Either
    /// fixed order gets one row of this table right and its mirror wrong:
    /// variant-first accepts row 1 and then refuses row 3 — a legal program,
    /// behind a non-overridable error — and aggregate-first does the mirror. The
    /// rule is not an order; it is that the matched value's identity says which
    /// index owns the position.
    /// </para>
    /// </summary>
    [Theory]
    // A union value: the head names one of ITS variants, so `N` is Integer.
    [InlineData("u: U", "1", false)]
    [InlineData("u: U", "\"s\"", true)]
    // An aggregate value: the head names the shape, so `N` is String.
    [InlineData("v: V", "\"s\"", false)]
    [InlineData("v: V", "1", true)]
    public void TheMatchedValuesIdentity_DecidesWhichIndexOwnsAPosition(
        string param, string literal, bool refused)
    {
        var mismatches = TypeMismatches($$"""
            module Test.Value
            shape V { N: String }
            union U { V(N: Integer), W }
            pure Pick({{param}}): Integer {
              return match {{param.Split(':')[0].Trim()}} {
                V { N: {{literal}} } => 1
                _ => 0
              };
            }
            """);

        Assert.Equal(refused, mismatches.Count > 0);
    }

    [Fact]
    public void APositionWhoseOwningIndexIsUnknown_Declines()
    {
        // The identity chooses the index, so with no identity the choice itself
        // is unavailable — and picking one anyway is the guess this rule exists
        // not to make. Both indexes could answer `(V, N)` here; the subject says
        // nothing about which.
        Assert.Empty(TypeMismatches("""
            module Test.Value
            shape V { N: String }
            union U { V(N: Integer), W }
            pure Pick(x: Unknown): Integer {
              return match x {
                V { N: 1 } => 1
                _ => 0
              };
            }
            """));
    }

    /// <summary>
    /// TWO UNIONS DECLARING THE SAME VARIANT NAME. The variant set alone cannot
    /// say which declaration <c>V</c> is — both contain it — so the identity has
    /// to carry the union's own NAME. With it, the owner-qualified index answers
    /// and the bare key that two declarations poison is never consulted.
    /// </summary>
    [Theory]
    [InlineData("\"s\"", false)]
    [InlineData("true", true)]
    [InlineData("1", true)]
    public void AVariantNameTwoUnionsShare_IsTypedByTheSubjectsUnion(
        string literal, bool refused)
    {
        var mismatches = TypeMismatches($$"""
            module Test.Value
            union A { V(N: Integer), X }
            union B { V(N: String), Y }
            pure Pick(b: B): Integer {
              return match b {
                V { N: {{literal}} } => 1
                _ => 0
              };
            }
            """);

        Assert.Equal(refused, mismatches.Count > 0);
    }

    [Theory]
    // A head naming a shape the subject is not.
    [InlineData("shape S { M: Integer }\nshape T { M: Boolean }", "s: S", "T { M: true }")]
    [InlineData("shape S { M: Integer }\nshape T { M: Boolean }", "s: S", "T { M: 1 }")]
    // A head naming a variant no union of the subject declares.
    [InlineData("union A { V(N: Integer), X }\nunion B { W(N: String), Y }", "b: B", "V { N: true }")]
    // An explicit qualifier naming a different union than the subject's.
    [InlineData("union A { V(N: Integer), X }\nunion B { V(N: String), Y }", "b: B", "A.V { N: true }")]
    public void APatternHeadThatDoesNotAgreeWithTheSubject_Declines(
        string declarations, string param, string pattern)
    {
        // The head is the failure here, not the literal — measured, C# reports
        // CS8121 / CS0426 about the PATTERN TYPE, and TRULIC2098 or #674 owns
        // that. Typing the field against the subject's same-named member would
        // put a wrong reason behind a non-overridable error: `T { M: true }`
        // over an `S` blames a Boolean that is correctly typed for `T`.
        Assert.Empty(TypeMismatches($$"""
            module Test.Value
            {{declarations}}
            pure Pick({{param}}): Integer {
              return match {{param.Split(':')[0].Trim()}} {
                {{pattern}} => 1
                _ => 0
              };
            }
            """));
    }

    [Fact]
    public void ANestedSite_NamesThePositionAndPointsAtTheLiteral()
    {
        // The message must describe the thing it typed. Saying the SUBJECT has
        // the payload's type is a false statement about the program, and this
        // error cannot be suppressed.
        var d = Assert.Single(TypeMismatches("""
            module Test.Value
            union U { V(N: Integer), W }
            pure Pick(u: U): Integer {
              return match u {
                V { N: true } => 1
                _ => 0
              };
            }
            """));

        Assert.Contains("'V.N' has type Integer", d.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("'u' has type", d.Message, StringComparison.Ordinal);
        // The literal, not the arm: column 12 is `true`, column 5 is `V`.
        Assert.Equal(5, d.Location.Line);
        Assert.Equal(12, d.Location.Column);
    }

    [Fact]
    public void ATopLevelSite_StillNamesTheSubject()
    {
        var d = Assert.Single(TypeMismatches("""
            module Test.Value
            pure Pick(n: Integer): Integer {
              return match n {
                true => 1
                _ => 0
              };
            }
            """));

        Assert.Contains("'n' has type Integer", d.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APositionalPatternOverAnAggregate_IsNotTypedByASameNamedVariant()
    {
        // Only a union value carries POSITIONAL payloads, so a positional
        // pattern over an aggregate has no position for this rule to read — and
        // reading the same-named variant's anyway would report a literal-type
        // mismatch as the reason a pattern fails, when the reason is the HEAD:
        // `V(...)` lowers to the union's backing record, which a shape value can
        // never be (measured: CS8121, with or without a well-typed literal).
        // A non-overridable error carrying the wrong reason is worse than
        // silence, and the head is not this rule's question.
        Assert.Empty(TypeMismatches("""
            module Test.Value
            shape V { N: String }
            union U { V(N: Integer), W }
            pure Pick(v: V): Integer {
              return match v {
                V("s") => 1
                _ => 0
              };
            }
            """));
    }

    [Fact]
    public void APayloadFieldWhoseTypeCannotBeRead_Declines()
    {
        // The position types come from the binder's indexes; a variant it cannot
        // answer for descends with no domain, and no domain declines. This is
        // the direction that matters — a guess here is a non-overridable error
        // on a field the analyzer never resolved.
        Assert.Empty(TypeMismatches("""
            module Test.Value
            pure Pick(u: Unknown): Integer {
              return match u {
                Nowhere { N: true } => 1
                _ => 0
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // A name is not an identity
    // -----------------------------------------------------------------------

    [Theory]
    // A declared domain name is not classified by its spelling.
    [InlineData("shape Money { X: Integer }", "Money", "1")]
    [InlineData("shape Money { X: Integer }", "Money", "\"a\"")]
    public void DeclaredDomainName_DeclinesAsANonScalar(string decl, string name, string literal)
    {
        Assert.Empty(TypeMismatches($$"""
            module Test.Value
            {{decl}}
            pure Pick(m: {{name}}): Integer {
              return match m {
                {{literal}} => 1
                _ => 0
              };
            }
            """));
    }

    [Theory]
    // The residual reads the same terminal, so it declined by the same route —
    // it was reporting "specific values of Money" over a SHAPE.
    [InlineData("1 => 1")]
    [InlineData("x => 1")]
    public void DeclaredMoneyShape_IsNotAScalarDomain(string arm)
    {
        Assert.Empty(Unclosed($$"""
            module Test.Value
            shape Money { X: Integer }
            pure Pick(m: Money): Integer {
              return match m {
                {{arm}}
              };
            }
            """));
    }

    [Theory]
    // A domain alias is classified by its declared terminal.
    [InlineData("type Money: String", "Money", "1")]
    public void DomainAlias_IsTypedByItsTerminal(string decl, string name, string literal)
    {
        Assert.Single(TypeMismatches($$"""
            module Test.Value
            {{decl}}
            pure Pick(m: {{name}}): Integer {
              return match m {
                {{literal}} => 1
                _ => 0
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // TRULIC2101 — the declines. Each is a documented gap, asserted so it stays
    // a decision.
    // -----------------------------------------------------------------------

    [Fact]
    public void UnionSubject_Declines()
    {
        // A union subject has no scalar terminal at all. The union half is
        // TRULIC2077/TRULIC2100's; this rule says nothing.
        Assert.Empty(TypeMismatches("""
            module Test.Value
            union Status { Draft, Active }
            pure Pick(s: Status): Integer {
              return match s {
                1 => 1
                _ => 2
              };
            }
            """));
    }

    [Theory]
    // A terminal that RESOLVES but is not a scalar — a generic instantiation, a
    // shape, an entity. Each reaches the policy table with a real name and is
    // declined there, by the `Unclassified` rows rather than by any guard the
    // analyzer keeps. Without those rows every literal over one of these would
    // be refused. No other fixture reaches the table with an Unclassified
    // terminal, so these rows are the only cover those policy rows have.
    [InlineData("o: Option<Integer>", "o")]
    [InlineData("d: Doc", "d")]
    public void NonScalarTerminal_DeclinesAtThePolicyTable(string param, string subject)
    {
        Assert.Empty(TypeMismatches($$"""
            module Test.Value
            shape Doc { N: Integer }
            pure Pick({{param}}): Integer {
              return match {{subject}} {
                1 => 1
                _ => 2
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // The hexadecimal literal kind
    // -----------------------------------------------------------------------

    [Theory]
    // `0xFF` parses in pattern position as LiteralKind.HexByte and lowers to the
    // C# literal `0xFF`, so it fits exactly where an Integer literal does. Each
    // of these is CS0029 in the emitted switch.
    [InlineData("Boolean")]
    [InlineData("String")]
    [InlineData("Bytes")]
    [InlineData("Date")]
    [InlineData("Duration")]
    public void HexLiteral_OverANonIntegralSubject_Fires(string subjectType)
    {
        Assert.Single(TypeMismatches($$"""
            module Test.Value
            pure Pick(v: {{subjectType}}): Integer {
              return match v {
                0xFF => 1
                _ => 2
              };
            }
            """));
    }

    [Theory]
    // The silence half, from the same axis: a hex literal IS an integral
    // constant pattern, and each of these compiles today.
    [InlineData("Integer")]
    [InlineData("Decimal")]
    public void HexLiteral_OverAnIntegralSubject_IsSilent(string subjectType)
    {
        Assert.Empty(TypeMismatches($$"""
            module Test.Value
            pure Pick(v: {{subjectType}}): Integer {
              return match v {
                0xFF => 1
                _ => 2
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // The Opaque domain is REACHED
    // -----------------------------------------------------------------------

    [Fact]
    public void OpaqueSubject_UnclosedMatch_IsOwnedByTheRule()
    {
        // The arm DESTRUCTURES the subject's own members, which is the route
        // that both reaches this rule and COMPILES. A literal arm is spellable
        // but TRULIC2101 refuses it first, which is what keeps it off this
        // rule's path; TRULIC2100 refuses a bare-identifier arm (#674), so a
        // warning about its run-time behaviour would describe a program that
        // never runs. The compilable route is
        // emitted, compiled and EXECUTED in
        // ValueMatchExhaustivenessE2ETests.OpaqueSubject_ReachesTheSynthesisedThrow;
        // this rule's claim is only as good as that measurement.
        var diag = Assert.Single(Unclosed("""
            module Test.Value
            pure Pick(d: Date): Integer {
              return match d {
                Date { Year: 1 } => 1
              };
            }
            """));
        Assert.Contains("values of Date", diag.Message, StringComparison.Ordinal);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
    }

    [Theory]
    // Every Opaque name, so the row is pinned across the family and not on
    // Date alone. This tier asserts only that TRULIC2102 FIRES. That each of
    // these programs also COMPILES and reaches the throw is asserted where it
    // can be — the same six names run through emit, compile and execute in
    // ValueMatchExhaustivenessE2ETests.OpaqueSubject_ReachesTheSynthesisedThrow.
    // Neither half is sufficient alone, and this is the half that cannot see
    // its own program failing to compile.
    [InlineData("Time", "Hour")]
    [InlineData("Instant", "Year")]
    [InlineData("LocalDateTime", "Year")]
    [InlineData("Duration", "Days")]
    [InlineData("Uuid", "Variant")]
    [InlineData("Bytes", "Length")]
    public void OpaqueSubject_UnclosedMatch_FiresForEveryOpaqueName(
        string subjectType, string member)
    {
        Assert.Single(Unclosed($$"""
            module Test.Value
            pure Pick(v: {{subjectType}}): Integer {
              return match v {
                {{subjectType}} { {{member}}: 1 } => 1
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // What makes the `_`-terminated fast path safe
    // -----------------------------------------------------------------------

    [Fact]
    public void LiteralTyping_StillFires_WhenAnUnguardedWildcardClosesTheMatch()
    {
        // Neither CheckMatchRules nor the residual forces domain resolution on
        // the wildcard path. That is only safe because TRULIC2101 resolves the
        // domain ITSELF, on both sides of that return — #642's own repro has a
        // wildcard. If the laziness ever swallowed the literal check, this goes
        // red.
        Assert.Equal(2, TypeMismatches("""
            module Test.Value
            pure Pick(n: Integer): Integer {
              return match n {
                true => 1
                false => 2
                _ => 3
              };
            }
            """).Count);
    }

    [Fact]
    public void UnguardedWildcard_WithNoLiteralArm_StillSuppressesTheResidual()
    {
        // The other side of the same refactor: a wildcard-closed match must
        // stay silent even though nothing resolves its domain any more.
        var source = """
            module Test.Value
            union Status { Draft, Active }
            pure Pick(s: Status): Integer {
              return match s {
                Draft => 1
                _ => 2
              };
            }
            """;
        Assert.Empty(Unclosed(source));
        Assert.Empty(Analyze(source));
    }

    public static TheoryData<string, string> CoveragePerformanceCases()
    {
        var fields = string.Join(", ", Enumerable.Range(1, 24).Select(i => $"F{i}: Boolean"));
        var trueFields = string.Join(", ", Enumerable.Range(1, 24)
            .Select(i => i == 1 ? "F1: true" : $"F{i}: f{i}"));
        var falseFields = string.Join(", ", Enumerable.Range(1, 24)
            .Select(i => i == 1 ? "F1: false" : $"F{i}: f{i}"));
        var literals800 = string.Join("\n", Enumerable.Range(0, 800).Select(i => $"    {i} => {i}"));
        var literals1600 = string.Join("\n", Enumerable.Range(0, 1600).Select(i => $"    {i} => {i}"));
        var ranges800 = string.Join("\n", Enumerable.Range(0, 800).Select(i => $"    >= {i} => {i}"));
        var deadLiterals = string.Join("\n", Enumerable.Range(0, 1500).Select(i => $"    {i} => {i}"));
        var perFieldArms = string.Join("\n", Enumerable.Range(1, 24).SelectMany(index =>
            new[] { "true", "false" }.Select(value =>
                "    Many { " + string.Join(", ", Enumerable.Range(1, 24)
                    .Select(field => field == index ? $"F{field}: {value}" : $"F{field}: f{field}"))
                + " } => 1")));
        var dag = string.Join("\n", Enumerable.Range(1, 18).Select(index =>
            $"union L{index} {{ Wrap(Left: L{index - 1}, Right: L{index - 1}) }}"));
        return new TheoryData<string, string>
        {
            { "recursive-product", """
                module Test.CoveragePerf
                union Tree {
                  Leaf(Value: Integer)
                  Node(Left: Tree, Right: Tree)
                }
                pure Pick(t: Tree): Integer {
                  return match t {
                    Leaf(v) => v
                    Node { Left: l, Right: r } => 0
                  };
                }
                """ },
            { "recursive-wildcard", """
                module Test.CoveragePerf
                union Tree {
                  Leaf(Value: Integer)
                  Node(Left: Tree, Right: Tree)
                }
                pure Pick(t: Tree): Integer {
                  return match t {
                    Leaf => 1
                    _ => 0
                  };
                }
                """ },
            { "boolean-product", $$"""
                module Test.CoveragePerf
                union Subject {
                  Many({{fields}})
                  Other
                }
                pure Pick(s: Subject): Integer {
                  return match s {
                    Many { {{trueFields}} } => 1
                    Many { {{falseFields}} } => 2
                    Other => 0
                  };
                }
                """ },
            { "boolean-each-field", $$"""
                module Test.CoveragePerf
                union Subject {
                  Many({{fields}})
                  Other
                }
                pure Pick(s: Subject): Integer {
                  return match s {
                {{perFieldArms}}
                    Other => 0
                  };
                }
                """ },
            { "dag-domain", $$"""
                module Test.CoveragePerf
                union L0 { End }
                {{dag}}
                pure Pick(s: L18): Integer {
                  return match s {
                    Wrap => 0
                  };
                }
                """ },
            { "literal-prefix-800", $$"""
                module Test.CoveragePerf
                pure Pick(n: Integer): Integer {
                  return match n {
                {{literals800}}
                    _ => -1
                  };
                }
                """ },
            { "literal-prefix-1600", $$"""
                module Test.CoveragePerf
                pure Pick(n: Integer): Integer {
                  return match n {
                {{literals1600}}
                    _ => -1
                  };
                }
                """ },
            { "range-prefix-800", $$"""
                module Test.CoveragePerf
                pure Pick(n: Integer): Integer {
                  return match n {
                {{ranges800}}
                    _ => -1
                  };
                }
                """ },
            { "closing-first", $$"""
                module Test.CoveragePerf
                pure Pick(n: Integer): Integer {
                  return match n {
                    <= 9223372036854775807 => -1
                {{deadLiterals}}
                  };
                }
                """ },
        };
    }

    public static TheoryData<string, string, int> CoverageOwnerPerformanceCases()
    {
        var cases = new TheoryData<string, string, int>();
        foreach (var row in CoveragePerformanceCases())
        {
            // A hang guard, not a measurement: at least five times what the
            // owner takes under the whole suite's parallel load.
            var ownerBudget = row[0] switch
            {
                "dag-domain" => 2,
                "literal-prefix-800" or "range-prefix-800" => 15,
                "literal-prefix-1600" or "closing-first" => 45,
                _ => 1,
            };
            cases.Add((string)row[0], (string)row[1], ownerBudget);
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(CoverageOwnerPerformanceCases))]
    public void DerivedCoverageOwner_StaysWithinTheAnalysisBudget(
        string name, string source, int seconds)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var watch = Stopwatch.StartNew();
        var analysis = ModuleAnalysis.Build(module, [module]);
        var diagnostics = TransitionAnalyzer.CheckMatchExhaustiveness(
            module, symbols, allModules: null, analysis);
        watch.Stop();

        Assert.DoesNotContain(diagnostics, diagnostic =>
            diagnostic.Code is DiagnosticCodes.NonExhaustiveVariantMatch
                or DiagnosticCodes.NonExhaustiveValueMatch
                or DiagnosticCodes.GuardedArmCannotCloseMatch);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(seconds),
            $"{name} owner took {watch.Elapsed.TotalMilliseconds:F0} ms; "
            + $"the budget is {seconds * 1000} ms");
    }

    [Fact]
    public void CoverageConsumers_ReuseTheirPerMatchResults()
    {
        var analyzed = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test.CoverageCache
            pure Pick(n: Integer): Integer {
              return match n {
                1 => 1
                2 => 2
                _ => 0
              };
            }
            """)]);
        var module = analyzed.Modules.Single();
        var function = module.Declarations.OfType<FunctionDecl>().Single();
        var match = Assert.IsType<MatchExpr>(
            Assert.IsType<ReturnStatement>(function.Body!.Statements.Single()).Value);

        var firstLive = MatchArmSubsumption.LiveArms(match);
        var moduleAnalysis = ModuleAnalysis.Build(module, analyzed.Modules);
        var firstTypedLive = MatchArmSubsumption.LiveArms(match, moduleAnalysis);
        var firstRedundant = MatchArmSubsumption.RedundantNumericArmIndices(match);
        var firstClosing = MatchArmSubsumption.ClosingArmIndexResult(match);
        for (var i = 0; i < 10; i++)
        {
            Assert.Same(firstLive, MatchArmSubsumption.LiveArms(match));
            Assert.Same(firstTypedLive, MatchArmSubsumption.LiveArms(match, moduleAnalysis));
            Assert.Same(firstRedundant, MatchArmSubsumption.RedundantNumericArmIndices(match));
            Assert.Same(firstClosing, MatchArmSubsumption.ClosingArmIndexResult(match));
            Assert.Equal(2, MatchArmSubsumption.ClosingArmIndex(match));
        }
    }

    /// <summary>
    /// The coverage work the whole pipeline does for each case: one
    /// computation per cached question per match, and the arm and matrix
    /// rows they visit. Without the per-match caches every consumer
    /// recomputes, and both counts grow with the consumers.
    /// </summary>
    public static TheoryData<string, string, int, long> CoverageWorkCases()
    {
        var expected = new Dictionary<string, (int Computations, long Rows)>(StringComparer.Ordinal)
        {
            ["recursive-product"] = (16, 32),
            ["recursive-wildcard"] = (16, 32),
            ["boolean-product"] = (16, 52),
            ["boolean-each-field"] = (16, 926),
            ["dag-domain"] = (16, 16),
            ["literal-prefix-800"] = (19, 15_219),
            ["literal-prefix-1600"] = (19, 30_419),
            ["range-prefix-800"] = (19, 15_219),
            ["closing-first"] = (19, 30_020),
        };
        var cases = new TheoryData<string, string, int, long>();
        foreach (var row in CoveragePerformanceCases())
        {
            var (computations, rows) = expected[(string)row[0]];
            cases.Add((string)row[0], (string)row[1], computations, rows);
        }
        return cases;
    }

    private const string LiteralPrefix1600 = "literal-prefix-1600";
    private const string ClosingFirst = "closing-first";

    // Separate classes let xUnit overlap these cases. Their flow-local budget
    // counts work; the wall-clock owner cases retain the isolated collection.
    private static readonly string[] CoverageWorkCasesWithAClassOfTheirOwn = [LiteralPrefix1600, ClosingFirst];

    public static IEnumerable<object[]> CoverageWorkCaseNamed(string name) =>
        CoverageWorkCases().Where(row => (string)row[0] == name);

    public static IEnumerable<object[]> OtherCoverageWorkCases() =>
        CoverageWorkCases().Where(row => !CoverageWorkCasesWithAClassOfTheirOwn.Contains((string)row[0]));

    public sealed class LiteralPrefix1600CoverageWork
    {
        [Theory]
        [MemberData(nameof(CoverageWorkCaseNamed), LiteralPrefix1600, MemberType = typeof(ValueMatchExhaustivenessTests))]
        public void DerivedCoverage_StaysWithinTheAnalysisBudget(string name, string source, int computations, long rows) =>
            AssertDerivedCoverageStaysWithinTheAnalysisBudget(name, source, computations, rows);
    }

    public sealed class ClosingFirstCoverageWork
    {
        [Theory]
        [MemberData(nameof(CoverageWorkCaseNamed), ClosingFirst, MemberType = typeof(ValueMatchExhaustivenessTests))]
        public void DerivedCoverage_StaysWithinTheAnalysisBudget(string name, string source, int computations, long rows) =>
            AssertDerivedCoverageStaysWithinTheAnalysisBudget(name, source, computations, rows);
    }

    public sealed class OtherCoverageWork
    {
        [Theory]
        [MemberData(nameof(OtherCoverageWorkCases), MemberType = typeof(ValueMatchExhaustivenessTests))]
        public void DerivedCoverage_StaysWithinTheAnalysisBudget(string name, string source, int computations, long rows) =>
            AssertDerivedCoverageStaysWithinTheAnalysisBudget(name, source, computations, rows);
    }

    private static void AssertDerivedCoverageStaysWithinTheAnalysisBudget(
        string name, string source, int computations, long rows)
    {
        var module = TrulicParser.Parse(source);
        var work = MatchArmSubsumption.CountWork();
        var analysis = SemanticAnalyzer.Analyze([module]);
        var emitted = CodeGenPipeline.EmitProject(
            analysis.Modules, ["CoveragePerf.trulic"], config: null).ToList();

        Assert.NotEmpty(emitted);
        Assert.DoesNotContain(analysis.Diagnostics, diagnostic =>
            diagnostic.Code is DiagnosticCodes.NonExhaustiveVariantMatch
                or DiagnosticCodes.NonExhaustiveValueMatch
                or DiagnosticCodes.GuardedArmCannotCloseMatch);
        Assert.True(work.Computations == computations && work.RowsVisited <= rows,
            $"{name}: {work.Computations} coverage computations and {work.RowsVisited} rows visited; "
            + $"the budget is {computations} computations and at most {rows} rows");
    }

    [Theory]
    [InlineData("Holds(true) => 1\n    Holds(false) => 2\n    Empty => 0", false)]
    [InlineData("Holds(true) => 1\n    Empty => 0", true)]
    public void GenericUnionPayload_UsesTheSubjectsTypeArguments(string arms, bool missing)
    {
        var diagnostics = PipelineOf($$"""
            module Test.GenericCoverage
            union Box<T> {
              Holds(Value: T)
              Empty
            }
            pure Pick(box: Box<Boolean>): Integer {
              return match box {
                {{arms}}
              };
            }
            """, DiagnosticCodes.NonExhaustiveVariantMatch);

        Assert.Equal(missing, diagnostics.Count == 1);
        if (missing) Assert.Contains("Holds", diagnostics[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BareNestedVariants_CoverTheirPayloadCarryingCases()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test.NestedPayloadCoverage
            union Inner {
              A(N: Integer)
              B
            }
            union Outer {
              Wrap(P: Inner)
              Other
            }
            pure Pick(value: Outer): Integer {
              return match value {
                Wrap { P: A } => 1
                Wrap { P: B } => 2
                Other => 0
              };
            }
            """)]).Diagnostics;

        Assert.DoesNotContain(diagnostics, diagnostic =>
            diagnostic.Code is DiagnosticCodes.NonExhaustiveVariantMatch
                or DiagnosticCodes.NonExhaustiveValueMatch
                or DiagnosticCodes.GuardedArmCannotCloseMatch);
    }
}
