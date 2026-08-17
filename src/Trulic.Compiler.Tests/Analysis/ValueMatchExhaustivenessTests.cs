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
/// The corpus supplies NO evidence for either (AGENTS.md): nothing in it is
/// written to exercise these rules, so a clean sweep says nothing. The over-fire cases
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
    // emitted switch: CS0031/CS0266 for the integral widths, CS0594 for
    // decimal's.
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
    // Decimal's bound is representability, not a digit count:
    // 79228162514264337593543950335.9 is inside MaxValue's leading digits and
    // still unrepresentable, so a check that compared magnitudes would pass it.
    [InlineData("Decimal", "79228162514264337593543950336.0")]
    [InlineData("Decimal", "-79228162514264337593543950336.0")]
    [InlineData("Decimal", "79228162514264337593543950335.9")]
    [InlineData("Decimal", "792281625142643375935439503350000.0")]
    [InlineData("Decimal", "79228162514264337593543950336")]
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
    [InlineData("Byte", "0")]
    [InlineData("Byte", "255")]
    [InlineData("Byte", "0xFF")]
    [InlineData("Int32", "2147483647")]
    [InlineData("Int32", "-2147483647")]
    [InlineData("Int32", "1_000")]
    [InlineData("Int32", "0xFF_FF")]
    [InlineData("Int64", "9223372036854775807")]
    [InlineData("Integer", "-9223372036854775807")]
    // An integral literal well inside decimal's range, so the integral widths'
    // bounds must not be the ones consulted for a Fractional subject.
    [InlineData("Decimal", "9223372036854775808")]
    // Decimal's own boundary, and the small-scale value that rounds rather than
    // overflows — both compile.
    [InlineData("Decimal", "79228162514264337593543950335.0")]
    [InlineData("Decimal", "-79228162514264337593543950335.0")]
    [InlineData("Decimal", "0.00000000000000000000000000001")]
    [InlineData("Decimal", "1.5")]
    [InlineData("Decimal", "0xFF")]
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
        // The range check rides the same live-arm scope as the class check.
        // It must: an arm codegen drops has no emitted constant to be out of
        // range, so refusing it would spend a non-overridable error on a
        // pattern the output does not contain.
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
    // What suppresses the residual
    // -----------------------------------------------------------------------

    [Theory]
    // The suppression is "any diagnostic for this match", not "any totality
    // diagnostic". Each of these is an OPEN domain with nothing closing it, so
    // TRULIC2102 would fire on its own; the collision code takes precedence.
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
    [InlineData("union U { V(N: Byte), W }", "u: U", "V { N: 256 }")]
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
    [InlineData("union U { V(N: Byte), W }", "u: U", "V { N: 255 }")]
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
    // A module may declare any built-in name, and the declaration shadows the
    // built-in everywhere else. Read by SPELLING, `shape Money` takes the
    // Real-sorted built-in's class and accepts numeric literal arms, and
    // `shape Date` is refused with advice about a domain it does not have. Both
    // rules decline instead, because the resolver says what the name denotes.
    // The emitted C# is still CS0029 — #661's shadowed-name gap, never this
    // rule's.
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
    // THE FOREIGN SCOPE, the only place the answer cannot be re-derived: `App`
    // imports the alias `M` alone, so its own table has never heard of `Money`
    // and cannot say whether that name is a declaration or the built-in. The
    // walk continues in `Lib`, where it is one or the other, and reports which.
    // Every other fixture resolves its terminal at home, so this is the only
    // one that exercises that branch.
    // The vehicle is `Decimal` rather than `Money`: this branch is about
    // PROVENANCE, so it needs a name whose built-in reading is classified —
    // `Money` has no ABI row and declines either way, which would make both
    // rows agree for the wrong reason.
    [InlineData("shape Decimal { X: Integer }", false)]
    [InlineData("", true)]
    public void ForeignScopeDecides_WhetherAShadowedNameIsTheBuiltIn(
        string libDeclaration, bool classified)
    {
        var lib = TrulicParser.Parse($$"""
            module Lib
            {{libDeclaration}}
            type M: Decimal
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

        // With the shape, `Decimal` is a DECLARATION in Lib and nothing can be
        // said about a String literal over it. Without it, the chain really does
        // end at the built-in and the arm is refused.
        Assert.Equal(classified ? 1 : 0, mismatches.Count);
    }

    [Theory]
    // THE OTHER SHADOWING SHAPE: an ALIAS over a built-in has a chain, walked to
    // a terminal that really is the built-in. Classifying THAT is correct, so
    // these must still fire — otherwise the decline above would be a blunt "any
    // shadowed name is skipped".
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
    // The subject vocabulary, name by name
    // -----------------------------------------------------------------------

    [Theory]
    // `Byte` is one letter from `Bytes` and a different class. `Money` is NOT
    // here: it has no CsType row, so it declines with the other unmapped names
    // (see BuiltInScalarClassTests). `Duration` gained a row in #675 and is
    // Opaque, which admits no literal at all. It belongs with the Opaque names
    // below, not with a class that admits one literal kind and refuses another.
    [InlineData("Byte", "true")]
    [InlineData("Byte", "\"a\"")]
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

    // Silence is only half a verdict, so this half never stands alone: a name
    // appears here ONLY if it also appears in
    // NewlyClassifiedBuiltIn_RefusesTheWrongLiteral, and
    // TheAdmitAndRefuseHalves_CoverTheSameNames derives that rather than
    // trusting this comment. Absence of a diagnostic reads the same for
    // `Compatible` and for `Undetermined`, so an unpaired row here passes
    // whether the name is classified or declined, and certifies neither.
    [Theory]
    [InlineData("Byte", "1")]
    [InlineData("Byte", "0xFF")]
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

    /// <summary>
    /// The two halves of the classified-name claim name the SAME subjects.
    /// Derived from the theories' own <c>InlineData</c> rather than compared by
    /// eye, because the refusing half is what makes the admitting half mean
    /// anything: on its own, <c>Assert.Empty</c> passes for a declined name as
    /// readily as for a classified one.
    /// </summary>
    [Fact]
    public void TheAdmitAndRefuseHalves_CoverTheSameNames()
    {
        static HashSet<string> Subjects(string method) =>
            typeof(ValueMatchExhaustivenessTests).GetMethod(method)!
                .GetCustomAttributes(typeof(InlineDataAttribute), false)
                .Cast<InlineDataAttribute>()
                .Select(a => (string)a.GetData(null!).First().First()!)
                .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(
            Subjects(nameof(NewlyClassifiedBuiltIn_RefusesTheWrongLiteral)),
            Subjects(nameof(NewlyClassifiedBuiltIn_AdmitsTheRightLiteral)));
    }

    [Theory]
    // The DECLINED built-ins, asserted as declines rather than left to chance.
    // None has a row in the emitter's scalar ABI. Each emits as an undeclared
    // C# name (#675), so nothing determines whether a literal could match. A
    // non-overridable error would be spent on invented semantics. `Duration`
    // left this list when #675 gave it a row.
    // `BuiltInScalarClassTests` keeps this list and the policy's together.
    [InlineData("Money")]
    [InlineData("Quantity")]
    [InlineData("Sku")]
    [InlineData("Email")]
    [InlineData("Weight")]
    [InlineData("Length")]
    [InlineData("Volume")]
    public void DeclinedBuiltIn_SaysNothing_OnEitherRule(string subjectType)
    {
        // Two programs, because the two rules decline for the same reason and
        // a single one would leave the other unexercised. The first carries
        // literals of the WRONG class for any numeric reading, so a classified
        // name reports TRULIC2101; the second carries right-class literals and
        // closes nothing, so a classified name reports TRULIC2102.
        static string WrongClass(string t) => $$"""
            module Test.Value
            pure Pick(v: {{t}}): Integer {
              return match v {
                true => 1
                "a" => 2
              };
            }
            """;
        static string Unclosed_(string t) => $$"""
            module Test.Value
            pure Pick(v: {{t}}): Integer {
              return match v {
                1 => 1
                2 => 2
              };
            }
            """;

        Assert.Empty(TypeMismatches(WrongClass(subjectType)));
        Assert.Empty(Unclosed(WrongClass(subjectType)));
        Assert.Empty(TypeMismatches(Unclosed_(subjectType)));
        Assert.Empty(Unclosed(Unclosed_(subjectType)));

        // The CONTROL, in the same test rather than a distant one: the same two
        // programs over a name the policy DOES classify must report both codes.
        // Without it the four assertions above would hold just as well if the
        // rules had stopped firing altogether, and a decline would be
        // indistinguishable from a dead analyzer.
        Assert.NotEmpty(TypeMismatches(WrongClass("Decimal")));
        Assert.Single(Unclosed(Unclosed_("Decimal")));
    }

    [Fact]
    public void ByteSubject_UnclosedLiteralMatch_ProducesTRULIC2102()
    {
        // The residual reads the same terminal, so an unclassified `Byte` would
        // leave the run-time throw unreported here too.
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
    // The Opaque domain is REACHED
    // -----------------------------------------------------------------------

    [Fact]
    public void OpaqueSubject_UnclosedMatch_IsOwnedByTheRule()
    {
        // The arm DESTRUCTURES the subject's own members, which is the route
        // that both reaches this rule and COMPILES. A literal arm is spellable
        // but TRULIC2101 refuses it first, which is what keeps it off this
        // rule's path; a bare-identifier arm reaches here too but emits an
        // undefined C# name (#674), so a warning about its run-time behaviour
        // would describe a program that never runs. The compilable route is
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
    [InlineData("DateTime", "Year")]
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
}
