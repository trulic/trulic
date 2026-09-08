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
/// <c>MatchArmSubsumption.CoveredVariants</c>.
/// </para>
/// <para>
/// Coverage is read across the arm SET, not one arm at a time: arms that
/// between them close one payload field cover the variant none of them covers
/// alone. The closure forms are the ones the owner already credits for a
/// SUBJECT, so the two positions give one answer.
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
            + "Add an unguarded wildcard (_) arm.",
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
            + "Add an unguarded wildcard (_) arm.",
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
    [InlineData("braced binding", "    Rect { Width: w, Height: h } => w * h\n    Circle { R: r } => r")]
    [InlineData("braced discard", "    Rect { Width: _, Height: _ } => 1\n    Circle { R: _ } => 9")]
    [InlineData("positional binding", "    Rect { Width: w, Height: h } => w * h\n    Circle(r) => r")]
    [InlineData("positional discard", "    Rect { Width: w, Height: h } => w * h\n    Circle(_) => 9")]
    [InlineData("mixed braced and positional", "    Rect { Width: _, Height: h } => h\n    Circle(r) => r")]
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

    // -----------------------------------------------------------------------
    // Field-level closure: the arm SET closes a payload field (#696)
    // -----------------------------------------------------------------------

    private static List<Diagnostic> Of(string source, string code) =>
        Analyze(source).Where(d => d.Code == code).ToList();

    private const string FieldUnions = """
        module Test.FieldClosure

        union Inner {
          X
          Y
        }

        union Flag {
          On(V: Boolean)
          Off
        }

        union Holds {
          Has(P: Option<Integer>)
          Empty
        }

        union Wraps {
          A(P: Inner)
          B
        }

        union Ranged {
          Span(W: Integer)
          Nothing
        }

        union Pair {
          Both(L: Boolean, R: Boolean)
          Neither
        }

        type Yes: Boolean

        union Renamed {
          On(V: Yes)
          Elsewhere
        }

        union Tagged {
          Marked(V: Boolean, N: Integer)
          Plain
        }


        """;

    private static List<Diagnostic> Field(string subjectType, string arms) =>
        Of(FieldUnions + $"pure F(s: {subjectType}): Integer {{\n  return match s {{\n" + arms + "\n  };\n}\n",
            DiagnosticCodes.NonExhaustiveVariantMatch);

    /// <summary>
    /// The false positive the shape-only rule opened: two arms that between
    /// them match every <c>Boolean</c> payload cover the variant, and no input
    /// reaches the emitted fallback. The subject position already credits an
    /// unguarded <c>true</c>/<c>false</c> pair; the field position now gives
    /// the same answer.
    /// </summary>
    [Fact]
    public void ABooleanPayloadClosedByTheArmSet_CoversTheVariant()
    {
        Assert.Empty(Field("Flag", """
                On { V: true } => 1
                On { V: false } => 2
                Off => 0
            """));
    }

    /// <summary>One value short is still uncovered — the near miss that keeps
    /// the closure form from buying silence by switching the rule off.</summary>
    [Fact]
    public void ABooleanPayloadMissingOneValue_LeavesTheVariantUncovered()
    {
        var diagnostic = Assert.Single(Field("Flag", """
                On { V: true } => 1
                Off => 0
            """));
        Assert.Equal("Match on 'Flag' does not cover variant 'On'", diagnostic.Message);
    }

    /// <summary>The same closure form over an <c>Option</c> payload: a total
    /// <c>Some</c> beside a <c>None</c>, which is what
    /// <c>ClosedByUnguardedArms</c> already credits for a subject.</summary>
    [Fact]
    public void AnOptionPayloadClosedByTheArmSet_CoversTheVariant()
    {
        Assert.Empty(Field("Holds", """
                Has { P: Some(v) } => v
                Has { P: None } => 7
                Empty => 9
            """));
    }

    /// <summary>A <c>Some</c> carrying a literal leaves the rest of the payload
    /// open, so the pair does not close — the same rule the subject position
    /// applies to <c>Some(0)</c>.</summary>
    [Fact]
    public void AnOptionPayloadWithALiteralSome_LeavesTheVariantUncovered()
    {
        var diagnostic = Assert.Single(Field("Holds", """
                Has { P: Some(0) } => 1
                Has { P: None } => 7
                Empty => 9
            """));
        Assert.Equal("Match on 'Holds' does not cover variant 'Has'", diagnostic.Message);
    }

    /// <summary>
    /// The four closure forms the owner declines, each for its own reason and
    /// each measured by <c>MatchCoverageAgreementGridTests</c>: a nested
    /// union's variant set (the emitter lowers it to a constant pattern Roslyn
    /// refuses, or to a binder that rebinds the variant name); a relational
    /// pair (deciding it needs an interval solver); two constrained fields (the
    /// CROSS of their domains, which the owner computes no product for); and any
    /// field declared through an ALIAS, because a sub-pattern does not unwrap
    /// one and the emitted constant pattern is refused.
    /// </summary>
    [Theory]
    [InlineData("Wraps", "A", "    A { P: Inner.X } => 1\n    A { P: Inner.Y } => 2\n    B => 0")]
    [InlineData("Ranged", "Span", "    Span { W: > 0 } => 1\n    Span { W: <= 0 } => 2\n    Nothing => 0")]
    [InlineData("Pair", "Both", "    Both { L: true, R: true } => 1\n    Both { L: true, R: false } => 2\n    Both { L: false, R: true } => 3\n    Both { L: false, R: false } => 4\n    Neither => 0")]
    [InlineData("Renamed", "On", "    On { V: true } => 1\n    On { V: false } => 2\n    Elsewhere => 0")]
    public void AnUncreditedClosureForm_LeavesTheVariantUncovered(
        string subjectType, string variant, string arms)
    {
        var diagnostic = Assert.Single(Field(subjectType, arms));
        Assert.Equal($"Match on '{subjectType}' does not cover variant '{variant}'", diagnostic.Message);
    }

    /// <summary>
    /// The closure credit survives a SECOND payload field, as long as every arm
    /// binds it. Without this the multi-field path is unmeasured: switching
    /// field-level closure off for every variant of arity two and above leaves
    /// the rest of this class green.
    /// </summary>
    [Fact]
    public void AClosedFieldBesideABoundOne_CoversTheVariant()
    {
        Assert.Empty(Field("Tagged", """
                Marked { V: true, N: n } => n
                Marked { V: false, N: n } => 0
                Plain => 9
            """));
    }

    /// <summary>
    /// The same arms with the second field CONSTRAINED cover nothing: two
    /// constrained fields need the cross of their domains.
    /// </summary>
    [Fact]
    public void AClosedFieldBesideAConstrainedOne_CoversNothing()
    {
        var diagnostic = Assert.Single(Field("Tagged", """
                Marked { V: true, N: 1 } => 1
                Marked { V: false, N: 1 } => 0
                Plain => 9
            """));
        Assert.Equal("Match on 'Tagged' does not cover variant 'Marked'", diagnostic.Message);
    }

    /// <summary>
    /// A payload field named <c>Boolean</c> that the module RENAMES is refused
    /// by TRULIC2101 before coverage is asked, so reading the declared name
    /// alone cannot credit a shadowed built-in on a program that emits.
    /// </summary>
    [Fact]
    public void AShadowedBooleanPayload_IsRefusedBeforeCoverageIsAsked()
    {
        var source = """
            module Test.Shadowed

            type Boolean: Integer

            union Flag {
              On(V: Boolean)
              Off
            }

            pure F(f: Flag): Integer {
              return match f {
                On { V: true } => 1
                On { V: false } => 2
                Off => 0
              };
            }
            """;

        Assert.NotEmpty(Of(source, DiagnosticCodes.LiteralPatternTypeMismatch));
    }

    /// <summary>
    /// TRULIC2097 reads the same closure forms. It is an ERROR, so a
    /// disagreement between the two rules refuses a program the coverage rule
    /// calls total: the guarded arm here is closed by the Boolean pair beside it.
    /// </summary>
    [Fact]
    public void TheTotalityErrorReadsTheSameFieldClosure()
    {
        var source = FieldUnions + """
            pure F(s: Flag, p: Boolean): Integer {
              return match s {
                On { V: true } => 1
                On { V: false } => 2
                Off => 0
                On { V: true } when p => 3
              };
            }
            """;

        Assert.Empty(Of(source, DiagnosticCodes.GuardedArmCannotCloseMatch));
        Assert.Empty(Of(source, DiagnosticCodes.NonExhaustiveVariantMatch));
    }

    // -----------------------------------------------------------------------
    // The closure reads the BOUND subject's payloads, not a guessed union
    // -----------------------------------------------------------------------

    private const string PayloadLib = """
        module Probe.Lib

        union Status {
          On(V: Boolean)
          Off
        }

        type SA: Status
        """;

    /// <summary>
    /// The consumer holds ONE unrelated union whose arm names are a superset of
    /// this match's, and the real subject reaches its table only as a
    /// <c>TypeAliasDecl</c>. The arm-name resolver therefore answers with the
    /// unrelated union, whose <c>On</c> carries an <c>Integer</c>, and reading
    /// the closure from that payload refuses a legal match under the
    /// non-overridable TRULIC2097. The binder names the real union, so it wins.
    /// </summary>
    [Fact]
    public void ABoundSubject_ReadsItsOwnPayloads_NotAGuessedUnions()
    {
        var diagnostics = Pipeline(PayloadLib, """
            module Probe.App

            import Probe.Lib { SA }

            union Other {
              On(V: Integer)
              Off
            }

            pure Make(k: Integer): SA {
              return SA.Off;
            }

            pure Read(k: Integer, p: Boolean): Integer {
              let s = Make(k);
              return match s {
                On { V: true } => 1
                On { V: false } => 2
                Off => 0
                _ when p => 9
              };
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    /// <summary>
    /// The other direction, so the fix above cannot buy silence by declining:
    /// drop the <c>false</c> arm and the same match is refused, because the
    /// unguarded arms no longer close the subject the binder named.
    /// </summary>
    [Fact]
    public void ABoundSubject_StillRefusesAnUnclosedGuardedMatch()
    {
        var diagnostics = Pipeline(PayloadLib, """
            module Probe.App

            import Probe.Lib { SA }

            union Other {
              On(V: Integer)
              Off
            }

            pure Make(k: Integer): SA {
              return SA.Off;
            }

            pure Read(k: Integer, p: Boolean): Integer {
              let s = Make(k);
              return match s {
                On { V: true } => 1
                Off => 0
                _ when p => 9
              };
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
    }

    /// <summary>
    /// The two rules named two different unions for one match: the totality
    /// check asked the binder and saw the match closed, while the variant loop
    /// asked the arm-name resolver and reported a variant of <c>Other</c> — a
    /// union this match never mentions — on a band-2 code no configuration can
    /// demote.
    /// </summary>
    [Fact]
    public void AnAliasSubjectBesideADecoyUnion_NamesNoForeignVariant()
    {
        var diagnostics = Pipeline(PayloadLib, """
            module Probe.App

            import Probe.Lib { SA }

            union Other {
              On(V: Integer)
              Off
              Extra
            }

            pure Make(k: Integer): SA {
              return SA.Off;
            }

            pure Read(k: Integer, p: Boolean): Integer {
              let s = Make(k);
              return match s {
                On(v) => 1
                Off => 0
                _ when p => 9
              };
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
    }

    /// <summary>
    /// TWO visible unions are supersets of the arm names, so the arm-name
    /// resolver declines and the variant loop was skipped whole — this PR's own
    /// defect class one indirection away, since the partial arm passed
    /// <c>compile check</c> and <c>V(2)</c> reached the synthesised throw. The
    /// binder names the union, so the loop runs.
    /// </summary>
    [Fact]
    public void ANullGuessSubject_StillReportsThePartialArm()
    {
        var diagnostics = Pipeline("""
            module Probe.Two

            union Status {
              V(N: Integer)
              W
            }

            type SA: Status
            """, """
            module Probe.App

            import Probe.Two { SA }

            union First {
              V(N: Integer)
              W
            }

            union Second {
              V(N: Integer)
              W
            }

            pure Make(k: Integer): SA {
              return SA.W;
            }

            pure Read(k: Integer): Integer {
              let s = Make(k);
              return match s {
                V { N: 1 } => 1
                W => 0
              };
            }
            """);

        var variant = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.Contains("'Status'", variant.Message, StringComparison.Ordinal);
        Assert.Contains("'V'", variant.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The consumer declares its OWN union of the name the binder answered
    /// with, and hides the library's behind a selective import. The payload
    /// CLOSURE must come from the module that DECLARED the union the binder
    /// named, or a closed Boolean payload reads as an <c>Integer</c> and the
    /// match is refused under TRULIC2097.
    /// <para>
    /// The whole diagnostic set is asserted, not three absences: this program is
    /// REFUSED, because literal typing reads <c>On.V</c> in the consuming scope
    /// and finds the consumer's <c>Integer</c>. That refusal is not this rule's
    /// and is not corrected here — the emitter renders a variant pattern by the
    /// union's simple name, so accepting these arms would emit C# that does not
    /// build (#644, #691). <c>probes/990-same-named-union-literal-refusal</c>
    /// records it, and §4.7.6's "does not fix" row states the mechanism.
    /// </para>
    /// </summary>
    [Fact]
    public void ASameNamedConsumerUnion_DoesNotSupplyTheBoundPayloads()
    {
        var diagnostics = Pipeline(PayloadLib, """
            module Probe.App

            import Probe.Lib { SA }

            union Status {
              On(V: Integer)
              Off
            }

            pure Make(k: Integer): SA {
              return SA.Off;
            }

            pure Read(k: Integer, p: Boolean): Integer {
              let s = Make(k);
              return match s {
                On { V: true } => 1
                On { V: false } => 2
                Off => 0
                _ when p => 9
              };
            }
            """);

        Assert.Equal(
            new[]
            {
                DiagnosticCodes.LiteralPatternTypeMismatch,
                DiagnosticCodes.LiteralPatternTypeMismatch,
                DiagnosticCodes.MissingHappyPathVerification,
                DiagnosticCodes.MissingHappyPathVerification,
            },
            diagnostics.Select(d => d.Code).OrderBy(c => c, StringComparer.Ordinal));
    }

    private const string WeekdayLib = """
        module Probe.Lib

        type Weekday: DayOfWeek

        pure Mk(): Weekday {
          return DayOfWeek.Monday;
        }
        """;

    private const string SevenArms = """
            Monday => 1
            Tuesday => 2
            Wednesday => 3
            Thursday => 4
            Friday => 5
            Saturday => 6
            Sunday => 7
        """;

    /// <summary>
    /// A BUILT-IN union has no module to look its declaration up in, and the
    /// consumer may declare a union of the same name. Resolving the binder's
    /// name in the consumer's table then hands over that one, and a total
    /// Monday-to-Sunday match draws TRULIC2077 for variants it has nothing to
    /// do with.
    /// </summary>
    [Fact]
    public void ABuiltInUnionSubject_KeepsItsOwnVariants()
    {
        var diagnostics = Pipeline(WeekdayLib, """
            module Probe.App

            import Probe.Lib { Mk, Weekday }

            union DayOfWeek {
              Alpha
              Beta
            }

            pure Read(): Integer {
              let d = Mk();
              return match d {
            """ + SevenArms + """
              };
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    /// <summary>
    /// The other direction, so the row above cannot pass by declining: drop
    /// <c>Sunday</c> and the built-in's own variant is reported missing.
    /// </summary>
    [Fact]
    public void ABuiltInUnionSubject_StillReportsItsOwnUncoveredVariant()
    {
        var diagnostics = Pipeline(WeekdayLib, """
            module Probe.App

            import Probe.Lib { Mk, Weekday }

            union DayOfWeek {
              Alpha
              Beta
            }

            pure Read(): Integer {
              let d = Mk();
              return match d {
                Monday => 1
                Tuesday => 2
                Wednesday => 3
                Thursday => 4
                Friday => 5
                Saturday => 6
              };
            }
            """);

        var variant = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.Contains("'Sunday'", variant.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A union the consumer DECLARES with a built-in's name is that consumer's
    /// type, not the built-in: a name is unique only within its module, and
    /// intercepting on the name alone answers a locally declared
    /// <c>Locale</c> with the built-in's variants — so a partial match over it
    /// reads as total and reaches the synthesised fallback at run time.
    /// </summary>
    [Fact]
    public void ALocalUnionNamedLikeABuiltIn_ReportsItsOwnUncoveredVariant()
    {
        var diagnostics = Analyze("""
            module Probe.Local

            union Locale {
              Invariant
              Turkic
              Lithuanian
              Custom
            }

            pure Read(l: Locale): Integer {
              return match l {
                Invariant => 0
                Turkic => 1
                Lithuanian => 2
              };
            }
            """);

        var variant = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.Contains("'Custom'", variant.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The mirror direction: a TOTAL match over a locally declared union that
    /// shares a built-in's name draws nothing. Reading the built-in's variant
    /// list reports the ones the local declaration does not have, on a
    /// non-overridable code.
    /// </summary>
    [Fact]
    public void ALocalUnionNamedLikeABuiltIn_IsClosedByItsOwnVariants()
    {
        var diagnostics = Analyze("""
            module Probe.Local

            union Locale {
              Invariant
              Turkic
            }

            pure Read(l: Locale): Integer {
              return match l {
                Invariant => 0
                Turkic => 1
              };
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    /// <summary>
    /// The same, reached through a <c>let</c> so the binder rather than the
    /// parameter's declared type answers, and over the second built-in union
    /// name.
    /// </summary>
    [Fact]
    public void ALocalUnionNamedLikeABuiltIn_IsClosedThroughALet()
    {
        var diagnostics = Analyze("""
            module Probe.Local

            union DayOfWeek {
              Alpha
              Beta
            }

            pure Mk(): DayOfWeek {
              return DayOfWeek.Alpha;
            }

            pure Read(): Integer {
              let d = Mk();
              return match d {
                Alpha => 0
                Beta => 1
              };
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
    }

    /// <summary>
    /// The PIPELINE entry point, with a module set — the only path on which the
    /// binder types a <c>let</c> from a call's declared return type, which is
    /// what these rows are about.
    /// </summary>
    private static IReadOnlyList<Diagnostic> Pipeline(string library, string consumer) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(library), TrulicParser.Parse(consumer)])
            .Diagnostics;

    // -----------------------------------------------------------------------
    // The subject axis: a union reached through an alias (#696)
    // -----------------------------------------------------------------------

    private const string AliasedUnion = """
        module Test.AliasSubject

        union Status {
          Draft
          Active(Level: Integer)
        }

        type StatusAlias: Status


        """;

    /// <summary>
    /// The subject's union was dropped whole when an alias renamed it, so the
    /// variant loop never ran and the fixed defect stayed live one indirection
    /// away: this module passed <c>compile check</c> and threw at run time.
    /// </summary>
    [Fact]
    public void AnAliasedSubject_ReportsAnUncoveredVariant()
    {
        var diagnostic = Assert.Single(Of(AliasedUnion + """
            pure F(s: StatusAlias): Integer {
              return match s {
                Draft => 0
              };
            }
            """, DiagnosticCodes.NonExhaustiveVariantMatch));

        Assert.Equal("Match on 'Status' does not cover variant 'Active'", diagnostic.Message);
        Assert.Equal("Add an arm for 'Active', or an unguarded wildcard (_) arm.", diagnostic.Help);
    }

    /// <summary>The partial pattern this pull request fixes, one alias away.</summary>
    [Fact]
    public void AnAliasedSubject_ReportsAPartiallyCoveredVariant()
    {
        var diagnostic = Assert.Single(Of(AliasedUnion + """
            pure F(s: StatusAlias): Integer {
              return match s {
                Draft => 0
                Active(1) => 1
              };
            }
            """, DiagnosticCodes.NonExhaustiveVariantMatch));

        Assert.Equal("Match on 'Status' does not cover variant 'Active'", diagnostic.Message);
    }

    /// <summary>The silence twin: a total arm set over the alias draws nothing,
    /// so the new resolution did not buy the diagnostic with a false positive.</summary>
    [Fact]
    public void AnAliasedSubject_WithATotalArmSet_DrawsNothing()
    {
        Assert.Empty(Of(AliasedUnion + """
            pure F(s: StatusAlias): Integer {
              return match s {
                Draft => 0
                Active(n) => n
              };
            }
            """, DiagnosticCodes.NonExhaustiveVariantMatch));
    }
}
