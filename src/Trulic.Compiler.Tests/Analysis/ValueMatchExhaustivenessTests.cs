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

    [Fact]
    public void DeadArmPastTheWildcard_IsStillTypeChecked()
    {
        // TRULIC2049 reports the arm as dead — a warning — but codegen still
        // lowers its `case` label, so the type error is real. The two codes name
        // different defects in the same arm.
        Assert.Single(TypeMismatches("""
            module Test.Value
            pure Pick(n: Integer): Integer {
              return match n {
                _ => 2
                true => 1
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
}
