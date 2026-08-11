using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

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
/// The corpus supplies NO evidence for either (AGENTS.md): it holds only code
/// written before the rules, so a clean sweep says nothing. The over-fire cases
/// are therefore written out explicitly here, and the emit-and-execute twins
/// live in <c>Trulic.Compiler.Tests.E2E.ValueMatchExhaustivenessE2ETests</c>.
/// </para>
/// </summary>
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
        // #599's exact repro. Measured before the fix: `compile check` reported
        // nothing and `Name(3)` threw
        // InvalidOperationException("Non-exhaustive match").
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

    [Fact]
    public void GuardedNonTotalMatch_IsTRULIC2097sAlone()
    {
        const string source = """
            module Test.Value
            pure Pick(n: Integer, p: Boolean): Integer {
              return match n {
                1 => 1
                _ when p => 2
              };
            }
            """;
        Assert.Empty(Unclosed(source));
        Assert.NotEmpty(Of(source, DiagnosticCodes.GuardedArmCannotCloseMatch));
    }

    [Fact]
    public void UntypeableSubject_IsSkipped_NotGuessed()
    {
        // The documented residual gap: a subject the binder cannot positively
        // type. A LAMBDA PARAMETER has no declared type to read, so the rule
        // DECLINES rather than assuming an open domain — this match still
        // throws at run time, undiagnosed, exactly as TRULIC2097's own residual
        // gap does. Asserted so the gap is a decision, not an accident.
        Assert.Empty(Unclosed("""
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
        // #642's exact repro. Measured before the fix: `compile check` passed
        // and `compile verify` reported two CS0029 conversion errors over
        // generated C# the author never wrote.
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
        // `-1` parses as a unary over a literal. Not folding the sign would
        // leave every negative pattern untyped — silent on the fire side and,
        // worse, unable to certify the silence side.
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
    // #673 review (Codex P1). An arm codegen DROPS has no emitted pattern to be
    // ill-typed, so refusing it spends a non-overridable error on something that
    // does not exist in the output — measured, both of these compile clean while
    // the first revision reported TRULIC2101 on them. The scope is the emission
    // boundary (`MatchArmSubsumption.LiveArms`), which drops more than the
    // wildcard: the second row is past the BOOLEAN closer, and reading the
    // diagnostic boundary (`ReachablePrefix`) would have left it over-firing.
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
        // row's dead arm at all. TRULIC2101 no longer depends on that, which is
        // why its half of this test is asked at both altitudes.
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
    // Width, not just class (#673 review, Codex P1)
    // -----------------------------------------------------------------------

    [Theory]
    // Integral-over-Integral is unconditionally Compatible — the CLASSES agree —
    // and that was harmless while the integral subjects were Integer/Int64/Int32.
    // Classifying `Byte` made width live: every row here is CS0031 or CS0266 in
    // the emitted switch (measured), and every one passed analysis before.
    [InlineData("Byte", "256")]
    [InlineData("Byte", "-1")]
    [InlineData("Byte", "1000000")]
    // With SEPARATORS, and out of range: the strip has to happen before the
    // parse or the value is unreadable and the check declines — a silence-only
    // fixture cannot tell those apart, so this row is the one that pins it.
    [InlineData("Byte", "1_000_000")]
    [InlineData("Byte", "0x1_00")]
    [InlineData("Byte", "0x100")]
    [InlineData("Byte", "-0x1")]
    [InlineData("Int32", "2147483648")]
    [InlineData("Int32", "-2147483649")]
    [InlineData("Int32", "0xFFFFFFFF")]
    [InlineData("Int64", "9223372036854775808")]
    [InlineData("Integer", "9223372036854775808")]
    [InlineData("Integer", "-9223372036854775809")]
    [InlineData("Integer", "0xFFFFFFFFFFFFFFFF")]
    public void IntegralLiteralOutsideTheSubjectsWidth_Fires(string subjectType, string literal)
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
        Assert.Contains("whose values run", diag.Message, StringComparison.Ordinal);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
    }

    [Theory]
    // THE SILENCE HALF, at the boundaries — this is a non-overridable error, so
    // an off-by-one here refuses a legal program unsuppressably. Digit
    // separators are legal in both languages and must not read as out of range.
    [InlineData("Byte", "0")]
    [InlineData("Byte", "255")]
    [InlineData("Byte", "0xFF")]
    [InlineData("Int32", "2147483647")]
    [InlineData("Int32", "-2147483647")]
    [InlineData("Int32", "1_000")]
    [InlineData("Int32", "0xFF_FF")]
    [InlineData("Int64", "9223372036854775807")]
    [InlineData("Integer", "-9223372036854775807")]
    // A Fractional subject has no width to overflow: 2^63 as a decimal constant
    // pattern compiles, so the check must not reach it.
    [InlineData("Decimal", "9223372036854775808")]
    [InlineData("Money", "9223372036854775808")]
    public void IntegralLiteralInsideTheSubjectsWidth_IsSilent(string subjectType, string literal)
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
    public void WidthIsReadThroughTheAliasTerminal_NotTheAliasName()
    {
        // The range comes from what the terminal LOWERS to, so a refined alias
        // over Byte is bounded like a Byte — the same route the class takes.
        Assert.Single(TypeMismatches("""
            module Test.Value
            type Small: Byte
            pure Pick(v: Small): Integer {
              return match v {
                256 => 1
                _ => 0
              };
            }
            """));
    }

    [Fact]
    public void AnOutOfRangeLiteralOnADeadArm_IsNotReported()
    {
        // The range check rides the same live-arm scope as the class check —
        // it must, or it reintroduces the over-fire round 3 removed.
        Assert.Empty(TypeMismatches("""
            module Test.Value
            pure Pick(v: Byte): Integer {
              return match v {
                _ => 0
                256 => 1
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // What suppresses the residual (#673 review, Codex P3)
    // -----------------------------------------------------------------------

    [Theory]
    // The suppression is "any diagnostic for this match", not "any totality
    // diagnostic" — three surfaces described it as the four totality codes.
    // Each of these is an OPEN domain with nothing closing it, so TRULIC2102
    // would fire on its own; the reachability/collision code takes precedence.
    // TRULIC2087's own domain is String and Decimal literals, so those are the
    // two collision rows there are; an INTEGER collision is not refused and the
    // residual does fire, which the control below asserts rather than leaving
    // to inference.
    [InlineData("s: String", "s", "\"a\" => 1\n    \"a\" => 2", "TRULIC2087")]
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
    public void AnIntegerCollision_IsOutsideTRULIC2087_SoTheResidualStillFires()
    {
        // Measured, and worth pinning because it is the boundary of the
        // suppression: TRULIC2087 admits String and Decimal literals only, so
        // `match n { 1  1 }` over an Integer produces no collision diagnostic
        // and the residual is what reports the open domain.
        var diag = Assert.Single(Unclosed("""
            module Test.Value
            pure Pick(n: Integer): Integer {
              return match n {
                1 => 1
                1 => 2
              };
            }
            """));
        Assert.Equal("TRULIC2102", diag.Code);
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
    // A name is not an identity (#673 review, Codex P1)
    // -----------------------------------------------------------------------

    [Theory]
    // A module may declare any built-in name, and the declaration shadows the
    // built-in everywhere else. Classifying the terminal by its SPELLING gave a
    // shape the built-in's scalar class: `shape Money` was read as the
    // Real-sorted built-in and its numeric literal arms accepted, `shape Date`
    // was refused with advice about a domain it does not have. Both rules now
    // decline, because the resolver — not the spelling — says what the name
    // denotes. (The emitted C# is still CS0029: that is #661's shadowed-name
    // gap, which this rule never owned.)
    [InlineData("shape Money { X: Integer }", "Money", "1")]
    [InlineData("shape Money { X: Integer }", "Money", "\"a\"")]
    [InlineData("shape Date { X: Integer }", "Date", "1")]
    [InlineData("shape String { X: Integer }", "String", "1")]
    [InlineData("shape Byte { X: Integer }", "Byte", "true")]
    [InlineData("shape Boolean { X: Integer }", "Boolean", "1")]
    public void UserDeclarationShadowingABuiltIn_Declines(string decl, string name, string literal)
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
    public void UserDeclarationShadowingABuiltIn_IsNotAScalarDomain(string arm)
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
    // THE FOREIGN SCOPE, which is the only place the answer cannot be
    // re-derived: `App` imports the alias `M` alone, so its own table has never
    // heard of `Money` and cannot say whether that name is a declaration or the
    // built-in. The walk continues in `Lib`, where it is one or the other, and
    // reports which. Committed because mutating that branch to always answer
    // "built-in" scored ZERO red until this test existed — every other fixture
    // resolves the terminal at home.
    [InlineData("shape Money { X: Integer }", false)]
    [InlineData("", true)]
    public void ForeignScopeDecides_WhetherAShadowedNameIsTheBuiltIn(
        string libDeclaration, bool classified)
    {
        var lib = TrulicParser.Parse($$"""
            module Lib
            {{libDeclaration}}
            type M: Money
            """);
        var app = TrulicParser.Parse("""
            module App
            import Lib { M }
            pure Pick(m: M): Integer {
              return match m {
                "a" => 1
                _ => 0
              };
            }
            """);

        var mismatches = SemanticAnalyzer.Analyze([lib, app]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch)
            .ToList();

        // With the shape, `Money` is a DECLARATION in Lib and nothing can be
        // said about a String literal over it. Without it, the chain really does
        // end at the built-in and the arm is refused.
        Assert.Equal(classified ? 1 : 0, mismatches.Count);
    }

    [Theory]
    // THE OTHER SHADOWING SHAPE, and the half the old note measured: an ALIAS
    // over a built-in has a chain, and it is walked to a terminal that really is
    // the built-in. Classifying THAT is correct, so these must still fire —
    // otherwise the decline above was a blunt "any shadowed name is skipped".
    [InlineData("type Money: String", "Money", "1")]
    [InlineData("type Boolean: Integer", "Boolean", "\"a\"")]
    [InlineData("type Date: Integer", "Date", "true")]
    public void AliasOverABuiltIn_IsStillTypedByItsTerminal(string decl, string name, string literal)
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

    [Theory]
    // A module may declare a type whose NAME is a built-in's (#661) — nothing
    // refuses it. Both walks follow `type Boolean: Integer` to its real terminal
    // and answer against Integer, so the arms are typed by what the subject IS,
    // not by what the alias is spelled. Measured on BOTH entry points because
    // they use different walks (`DomainThroughAliases` versus the single-table
    // alias walk) and only their agreement makes this safe.
    [InlineData(true)]
    [InlineData(false)]
    public void ShadowedBuiltInName_IsTypedByItsTerminal_NotItsSpelling(bool pipeline)
    {
        // An Integer literal over a subject whose alias is SPELLED `Boolean`:
        // silent, because the terminal is Integer. Reading the spelling would
        // make this a false, non-overridable error.
        const string legal = """
            module Test.Value
            type Boolean: Integer
            pure Pick(b: Boolean): Integer {
              return match b {
                1 => 1
                _ => 0
              };
            }
            """;
        Assert.Empty(pipeline
            ? PipelineOf(legal, DiagnosticCodes.LiteralPatternTypeMismatch)
            : TypeMismatches(legal));

        // And the totality rule names the terminal it actually reasoned over.
        // A message naming `Boolean` here would be advice about a domain the
        // subject does not have.
        const string unclosed = """
            module Test.Value
            type Boolean: Integer
            pure Pick(b: Boolean): Integer {
              return match b {
                1 => 1
                2 => 0
              };
            }
            """;
        var diag = Assert.Single(pipeline
            ? PipelineOf(unclosed, DiagnosticCodes.NonExhaustiveValueMatch)
            : Unclosed(unclosed));
        Assert.Contains("values of Integer", diag.Message, StringComparison.Ordinal);
    }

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
    // be refused (mutation-checked: dropping them scored zero red until this
    // test existed, because no other fixture reaches the table Unclassified).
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
    // The hexadecimal literal kind (#673 review, Codex P1)
    // -----------------------------------------------------------------------

    [Theory]
    // `0xFF` parses in pattern position as LiteralKind.HexByte and the emitter
    // lowers it to the C# literal `0xFF`. Classifying it Unclassified made the
    // rule decline on exactly the arms it exists for: each of these reached
    // Roslyn as CS0029 over generated C# (measured at 8c910b1).
    [InlineData("Boolean")]
    [InlineData("String")]
    [InlineData("Bytes")]
    [InlineData("Date")]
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
    [InlineData("Int32")]
    [InlineData("Int64")]
    [InlineData("Byte")]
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
    // The subject vocabulary, name by name (#673 review, Codex P1)
    // -----------------------------------------------------------------------

    [Theory]
    // The built-ins the first revision left falling through `_ => Unclassified`
    // and that now carry a row. `Byte` is one letter from `Bytes` and a
    // different class; `Money` is Real-sorted; `Duration` has a lowering with
    // no literal spelling, so it joins the Opaque family.
    [InlineData("Byte", "true")]
    [InlineData("Byte", "\"a\"")]
    [InlineData("Money", "\"a\"")]
    [InlineData("Money", "true")]
    [InlineData("Duration", "1")]
    [InlineData("Duration", "\"a\"")]
    public void NewlyClassifiedBuiltIn_RefusesTheWrongLiteral(string subjectType, string literal)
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
    [InlineData("Byte", "1")]
    [InlineData("Byte", "0xFF")]
    [InlineData("Money", "1.50")]
    // An integral literal widens into a Real domain, exactly as for Decimal.
    [InlineData("Money", "1")]
    public void NewlyClassifiedBuiltIn_AdmitsTheRightLiteral(string subjectType, string literal)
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

    [Theory]
    // The DECLINED built-ins, asserted as declines rather than left to chance.
    // None of them has a row in the emitter's scalar ABI — each emits as an
    // undeclared C# name (measured: CS0246) — so nothing determines whether a
    // literal could ever match, and a non-overridable error would be spent on
    // invented semantics. `BuiltInScalarClassTests` is what keeps this list
    // and the policy's from drifting apart.
    [InlineData("Quantity")]
    [InlineData("Sku")]
    [InlineData("Email")]
    [InlineData("Weight")]
    [InlineData("Length")]
    [InlineData("Volume")]
    public void DeclinedBuiltIn_SaysNothing_OnEitherRule(string subjectType)
    {
        var source = $$"""
            module Test.Value
            pure Pick(v: {{subjectType}}): Integer {
              return match v {
                true => 1
                "a" => 2
              };
            }
            """;
        Assert.Empty(TypeMismatches(source));
        Assert.Empty(Unclosed(source));
    }

    [Fact]
    public void ByteSubject_UnclosedLiteralMatch_ProducesTRULIC2102()
    {
        // The other half of the same fall-through: with `Byte` unclassified,
        // the residual declined too, and the run-time throw went unreported.
        var diag = Assert.Single(Unclosed("""
            module Test.Value
            pure Pick(v: Byte): Integer {
              return match v {
                1 => 1
                2 => 2
              };
            }
            """));
        Assert.Contains("values of Byte", diag.Message, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------
    // The Opaque domain is REACHED (#673 review — the M9 disclosure, corrected)
    // -----------------------------------------------------------------------

    [Fact]
    public void OpaqueSubject_UnclosedMatch_IsOwnedByTheRule()
    {
        // The M9 mutation ("an Opaque subject is no longer closable by
        // wildcard") was disclosed as unpinnable on the grounds that such a
        // match can carry only a wildcard or a comparison pattern. Both halves
        // are false: a literal arm is spellable (TRULIC2101 refuses it, which
        // is what keeps it off THIS rule's path) and a bare-identifier arm is
        // spellable and lands here. The emitted switch for this exact source
        // ends `_ => throw new InvalidOperationException("Non-exhaustive
        // match")`, so the warning describes a real throw.
        var diag = Assert.Single(Unclosed("""
            module Test.Value
            pure Pick(d: Date): Integer {
              return match d {
                x => 1
              };
            }
            """));
        Assert.Contains("values of Date", diag.Message, StringComparison.Ordinal);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
    }

    [Theory]
    // Every Opaque name, so the row is pinned across the family and not on
    // Date alone.
    [InlineData("Time")]
    [InlineData("DateTime")]
    [InlineData("Duration")]
    [InlineData("Uuid")]
    [InlineData("Bytes")]
    public void OpaqueSubject_UnclosedMatch_FiresForEveryOpaqueName(string subjectType)
    {
        Assert.Single(Unclosed($$"""
            module Test.Value
            pure Pick(v: {{subjectType}}): Integer {
              return match v {
                x => 1
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // What makes the `_`-terminated fast path safe (#673 review, Copilot)
    // -----------------------------------------------------------------------

    [Fact]
    public void LiteralTyping_StillFires_WhenAnUnguardedWildcardClosesTheMatch()
    {
        // CheckMatchRules no longer forces domain resolution on the wildcard
        // path, and the residual asks the totality owner before forcing. Both
        // are only safe because TRULIC2101 resolves the domain ITSELF, on both
        // sides of that return — #642's own repro has a wildcard. If the
        // laziness ever swallowed the literal check, this goes red.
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
}
