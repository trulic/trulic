using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #592: a <c>match</c> arm — or a <c>table</c> row pattern — naming a variant
/// NO union declares passed analysis silently and reached codegen,
/// which lowered the name verbatim. The author saw only a raw Roslyn error over
/// generated C# they never wrote: CS0103 for the bare spelling, CS0246 + CS0103
/// for the positional one, CS0117 when the pattern carried a union qualifier.
/// TRULIC2100 replaces all three with one located error naming the pattern and
/// the union it answers to.
/// <para>
/// TRULIC2100 and TRULIC2098 PARTITION the space of patterns the subject's
/// union does not declare: a name some visible union declares is foreign, a
/// name none declares is unknown. Every fire test here therefore also asserts
/// the WHOLE diagnostic code set, so a pattern reported by both — or by the
/// wrong one — fails.
/// </para>
/// </summary>
public class UnknownVariantPatternTests
{
    /// <summary>
    /// Runs the analyzer directly over the PARSED (un-rewritten) AST — the form
    /// a user's source has before <c>UfcsRewriter</c> qualifies patterns.
    /// </summary>
    private static List<Diagnostic> Analyze(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return ForeignVariantPatternAnalyzer.Analyze(module, symbols, [module]).ToList();
    }

    /// <summary>
    /// Runs the full semantic pipeline, so the analyzer sees the REWRITTEN AST.
    /// An unknown variant is never rewritten (the qualifier finds no variant to
    /// re-root), so both forms must diagnose identically.
    /// </summary>
    private static List<Diagnostic> ViaSemanticAnalyzer(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

    /// <summary>Asserts the analyzer's whole verdict: exactly one diagnostic,
    /// TRULIC2100, with the given message and location. Pinning the SET (not
    /// just "contains 2100") is what keeps the partition with TRULIC2098
    /// honest.</summary>
    private static void AssertSoleUnknown(
        string source, string message, int line, int column)
    {
        var diag = Assert.Single(Analyze(source));
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(message, diag.Message);
        Assert.Equal(line, diag.Location.Line);
        Assert.Equal(column, diag.Location.Column);
    }

    // -----------------------------------------------------------------------
    // The issue repro, in each spelling that leaked a different Roslyn error.
    // -----------------------------------------------------------------------

    private const string BareRepro = """
        module Q
        union Shape {
          Circle(Radius: Integer)
          Point
        }
        pure A(s: Shape): Integer {
          return match s {
            Bogus => 1
            _ => 0
          };
        }
        """;

    [Fact]
    public void BareUnknownVariant_IsRefused_WithTheWholeMessagePinned()
    {
        AssertSoleUnknown(
            BareRepro,
            "Pattern 'Bogus' is not a variant of 'Shape' — the declared union of match subject 's'. "
            + "The arm can never match; check the spelling or name a variant of 'Shape'.",
            line: 8,
            column: 5);
    }

    [Fact]
    public void PositionalUnknownVariant_IsRefused()
    {
        AssertSoleUnknown("""
            module Q
            union Shape {
              Circle(Radius: Integer)
              Point
            }
            pure A(s: Shape): Integer {
              return match s {
                Bogus(x) => x
                _ => 0
              };
            }
            """,
            "Pattern 'Bogus' is not a variant of 'Shape' — the declared union of match subject 's'. "
            + "The arm can never match; check the spelling or name a variant of 'Shape'.",
            line: 8,
            column: 5);
    }

    [Fact]
    public void NamedRecordUnknownVariant_IsRefused()
    {
        AssertSoleUnknown("""
            module Q
            union Shape {
              Circle(Radius: Integer)
              Point
            }
            pure A(s: Shape): Integer {
              return match s {
                Bogus { Radius: r } => r
                _ => 0
              };
            }
            """,
            "Pattern 'Bogus' is not a variant of 'Shape' — the declared union of match subject 's'. "
            + "The arm can never match; check the spelling or name a variant of 'Shape'.",
            line: 8,
            column: 5);
    }

    [Fact]
    public void TableRow_UsesTheRowVocabulary()
    {
        AssertSoleUnknown("""
            module Q
            union Shape {
              Circle(Radius: Integer)
              Point
            }
            pure A(s: Shape): Integer {
              return table (s) {
                (Bogus) => 1
                (_) => 0
              };
            }
            """,
            "Pattern 'Bogus' is not a variant of 'Shape' — the declared union of table input 's'. "
            + "The row can never match; check the spelling or name a variant of 'Shape'.",
            line: 8,
            column: 6);
    }

    // -----------------------------------------------------------------------
    // Qualified spellings: the claim is read off the QUALIFIER, so it holds
    // whichever union the subject has.
    // -----------------------------------------------------------------------

    [Fact]
    public void QualifiedWithTheSubjectsOwnUnion_NamesThatUnionAsTheSubjects()
    {
        AssertSoleUnknown("""
            module Q
            union Shape {
              Circle(Radius: Integer)
              Point
            }
            pure A(s: Shape): Integer {
              return match s {
                Shape.Bogus => 1
                _ => 0
              };
            }
            """,
            "Pattern 'Bogus' is not a variant of 'Shape' — the declared union of match subject 's'. "
            + "The arm can never match; check the spelling or name a variant of 'Shape'.",
            line: 8,
            column: 5);
    }

    [Fact]
    public void QualifiedOwnerLacksTheVariant_NamesTheQualifiersUnion_NotTheSubjects()
    {
        // `Other` is a real, visible union that simply has no `Bogus`. Claiming
        // "'Bogus' is a variant of 'Other'" (TRULIC2098's shape) would be
        // false, so this is TRULIC2100 and the message names the union the
        // PATTERN chose rather than the subject's.
        AssertSoleUnknown("""
            module Q
            union Other {
              Nix
            }
            union Shape {
              Circle(Radius: Integer)
              Point
            }
            pure A(s: Shape): Integer {
              return match s {
                Other.Bogus => 1
                _ => 0
              };
            }
            """,
            "Pattern 'Bogus' is not a variant of 'Other', the union the pattern names. "
            + "The arm can never match; check the spelling or name a variant of 'Other'.",
            line: 11,
            column: 5);
    }

    [Fact]
    public void ErrorUnionQualifier_LacksTheVariant_IsRefusedToo()
    {
        // The owner lookup routes through VariantDomains, so an error union's
        // EFFECTIVE variants (extern faults) are the
        // set consulted — a name outside it is unknown.
        AssertSoleUnknown("""
            module Q
            error Rej {
              Nope
            }
            union Shape {
              Point
            }
            pure A(s: Shape): Integer {
              return match s {
                Rej.Ghost => 1
                _ => 0
              };
            }
            """,
            "Pattern 'Ghost' is not a variant of 'Rej', the union the pattern names. "
            + "The arm can never match; check the spelling or name a variant of 'Rej'.",
            line: 10,
            column: 5);
    }

    // -----------------------------------------------------------------------
    // ALIAS-typed subjects (#620): the alias renames the union, so the refusal
    // reaches through it and names the union rather than the alias.
    // -----------------------------------------------------------------------

    [Fact]
    public void AliasTypedSubject_ResolvesThroughTheChain()
    {
        AssertSoleUnknown("""
            module Q
            union Shape {
              Circle(Radius: Integer)
              Point
            }
            type ShapeA: Shape
            pure A(s: ShapeA): Integer {
              return match s {
                Bogus => 1
                _ => 0
              };
            }
            """,
            "Pattern 'Bogus' is not a variant of 'Shape' — the declared union of match subject 's'. "
            + "The arm can never match; check the spelling or name a variant of 'Shape'.",
            line: 9,
            column: 5);
    }

    // -----------------------------------------------------------------------
    // Hosts beyond a plain function body — one walk, every code root.
    // -----------------------------------------------------------------------

    [Fact]
    public void MatchStatement_IsDiagnosed()
    {
        AssertSoleUnknown("""
            module Q
            union Shape {
              Circle(Radius: Integer)
              Point
            }
            pure A(s: Shape): Integer {
              match s {
                Bogus => {
                  return 1;
                }
                _ => {
                  return 0;
                }
              };
            }
            """,
            "Pattern 'Bogus' is not a variant of 'Shape' — the declared union of match subject 's'. "
            + "The arm can never match; check the spelling or name a variant of 'Shape'.",
            line: 8,
            column: 5);
    }

    [Fact]
    public void ShapeCheckClause_IsDiagnosed()
    {
        AssertSoleUnknown("""
            module Q
            union Shape {
              Circle(Radius: Integer)
              Point
            }
            error Rej {
              Bad
            }
            shape Box {
              S: Shape
              check match S {
                Bogus => false
                _ => true
              } rejects Rej.Bad because "bad"
            }
            """,
            "Pattern 'Bogus' is not a variant of 'Shape' — the declared union of match subject 'S'. "
            + "The arm can never match; check the spelling or name a variant of 'Shape'.",
            line: 12,
            column: 5);
    }

    [Fact]
    public void EveryUnknownArm_IsReported_NotJustTheFirst()
    {
        var diags = Analyze("""
            module Q
            union Shape {
              Circle(Radius: Integer)
              Point
            }
            pure A(s: Shape): Integer {
              return match s {
                Bogus => 1
                Ghost(x) => x
                _ => 0
              };
            }
            """);

        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticCodes.UnknownVariantPattern, d.Code));
        Assert.Equal([8, 9], diags.Select(d => d.Location.Line).ToList());
        Assert.Equal(["Bogus", "Ghost"],
            diags.Select(d => d.Message.Split('\'')[1]).ToList());
    }

    // -----------------------------------------------------------------------
    // SILENCE CORPUS. Every entry is paired with a control above that MUST
    // fire on the same construct, so a rule that simply never fires cannot
    // pass this file.
    // -----------------------------------------------------------------------

    [Fact]
    public void EveryDeclaredVariantSpelling_StaysSilent()
    {
        // The control: BareUnknownVariant_IsRefused fires on the same module
        // shape with one name changed.
        //
        // ALL SIX spellings, split across functions because one match cannot
        // hold two arms for the same variant — the second would be an
        // unreachable duplicate, so a single body can never carry the set the
        // name quantifies over.
        Assert.Empty(Analyze("""
            module Q
            union Shape {
              Circle(Radius: Integer)
              Point
            }
            pure BareAndQualifiedPositional(s: Shape): Integer {
              return match s {
                Point => 1
                Shape.Circle(r) => r
                _ => 0
              };
            }
            pure QualifiedNullaryAndBarePositional(s: Shape): Integer {
              return match s {
                Shape.Point => 1
                Circle(r) => r
                _ => 0
              };
            }
            pure NamedRecordBareAndQualified(s: Shape): Integer {
              return match s {
                Circle { Radius: r } => r
                _ => 0
              };
            }
            pure QualifiedNamedRecord(s: Shape): Integer {
              return match s {
                Shape.Circle { Radius: r } => r
                _ => 0
              };
            }
            """));
    }

    [Fact]
    public void ForeignButRealVariant_IsTRULIC2098sNotThisRules()
    {
        // The partition, asserted from this side: a name another visible union
        // DOES declare must produce 2098 alone.
        var diag = Assert.Single(Analyze("""
            module Q
            union Other {
              Nix
            }
            union Shape {
              Point
            }
            pure A(s: Shape): Integer {
              return match s {
                Nix => 1
                _ => 0
              };
            }
            """));
        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diag.Code);
    }

    [Fact]
    public void WildcardsLiteralsAndPredicates_NameNoVariant_AndStaySilent()
    {
        Assert.Empty(Analyze("""
            module Q
            pure A(n: Integer): Integer {
              return match n {
                0 => 1
                >= 10 => 2
                _ => 0
              };
            }
            """));
    }

    [Fact]
    public void OptionSubject_IsNoVariantDomain_AndStaysSilent()
    {
        // `Some` / `None` are not union variants and `Option` is not a variant
        // domain, so the subject never pins and nothing is claimed. A rule that
        // resolved the subject loosely would refuse every Option match.
        Assert.Empty(Analyze("""
            module Q
            pure A(o: Option<Integer>): Integer {
              return match o {
                Some(v) => v
                _ => 0
              };
            }
            """));
    }

    [Fact]
    public void UnpinnableSubject_StaysSilent_NeverGuessesTheUnion()
    {
        // No declaration types the callee, so no declared type pins the
        // subject's union. Per the #598 rule the analyzer must not infer it
        // from the arm names, which are the ONLY thing that could make a claim
        // here. Nor does it claim that the subject declares no variants (#674).
        Assert.Empty(Analyze("""
            module Q
            union Shape {
              Point
            }
            pure A(n: Integer): Integer {
              return match Nowhere(n) {
                Bogus => 1
                m => 2
                _ => 0
              };
            }
            """));
    }

    [Fact]
    public void OptionReturningCallSubject_TypesAsOption_AndABareNameIsRefused()
    {
        // The binder types the call by its declared `Option<Shape>` return.
        // Option is no variant domain, so the union is not guessed from the
        // `Shape` argument, and the bare name answers to nothing (#674). This
        // program passed analysis and failed in the host with CS0103.
        AssertSoleUnknown(
            """
            module Q
            union Shape {
              Point
            }
            pure Pick(n: Integer): Option<Shape> {
              return Some(Shape.Point);
            }
            pure A(n: Integer): Integer {
              return match Pick(n) {
                Bogus => 1
                _ => 0
              };
            }
            """,
            "Pattern 'Bogus' names nothing: no union declares 'Bogus', and match subject 'Pick(n)' has type " +
            "'Option<Shape>', which declares no variants. A PascalCase name in a pattern is a case, so the " +
            "arm can never match; check the spelling, or write a lowercase name such as `bogus` to bind the value.",
            10, 5);
    }

    [Theory]
    [InlineData(true, "Zero")]
    [InlineData(true, "E.Zero")]
    [InlineData(false, "Zero")]
    [InlineData(false, "E.Zero")]
    public void AOneOwnerItSubject_KeepsItsHandlingForm(bool zeroParameters, string pattern)
    {
        var source = $$"""
            module Q
            error E { Zero }
            pure F({{(zeroParameters ? "" : "n: Integer")}}): Integer
              rejects E
              verify "handles" {
                ({{(zeroParameters ? "" : "2")}}) == match {{(zeroParameters ? "it" : "it(2)")}} {
                  {{pattern}} => 0
                  v => v
                }
              }
            { return 2; }
            """;
        Assert.Empty(Analyze(source));
        Assert.Equal(DiagnosticCodes.DeadContractMember, Assert.Single(ViaSemanticAnalyzer(source)).Code);
    }

    /// <summary>
    /// A subject that may REJECT is not refused by this rule. A call to a
    /// function that rejects and a member call that rejects are the handling
    /// form (language reference §4.2): a bare name that names no kind of the
    /// error union binds the success value, so neither arm here is unknown. An
    /// alias construction can reject through the alias's checks and is not the
    /// handling form, so it declines, and a <c>Result</c> value declines for
    /// the same reason. <c>probes/798-match-handles-a-calendar-shift</c> and
    /// <c>probes/860-match-handles-a-rejecting-call</c> pin the form through
    /// the whole pipeline.
    /// </summary>
    [Theory]
    [InlineData("a function that rejects", "Predecessor(n)")]
    [InlineData("an alias construction whose check rejects", "Positive(n)")]
    [InlineData("a member call that rejects", "day.plus(span)")]
    [InlineData("a Result value, whose error union has variants", "r")]
    [InlineData("a function whose clause names one member", "Member(n)", "MathError.DivideByZero => 0")]
    [InlineData("a function whose clause names one member", "Member(n)", "DivideByZero => 0")]
    [InlineData("a function whose clause names two members of one error", "Members(n)", "MathError.Overflow => 0")]
    [InlineData("a function whose clause names two members of one error", "Members(n)", "Overflow => 0")]
    [InlineData("a function whose clause names an alias's rejection", "Wire(n)", "WireId.OutOfRange => 0")]
    [InlineData("a function whose clause names an alias's rejection", "Wire(n)", "OutOfRange => 0")]
    public void MayRejectSubject_Declines(
        string form, string subject, string? arms = null)
    {
        Assert.NotEmpty(form);
        Assert.Empty(Analyze($$"""
            module Q
            error MathError {
              DivideByZero
              Overflow
            }
            type Positive: Integer
              check value > 0 rejects MathError.DivideByZero
            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")
            pure Predecessor(n: Integer): Integer
              rejects MathError
              check n > 0 rejects MathError.DivideByZero
            {
              return n - 1;
            }
            pure Member(n: Integer): Integer
              rejects MathError.DivideByZero
              check n != 0 rejects MathError.DivideByZero
            {
              return n - 1;
            }
            pure Members(n: Integer): Integer
              rejects MathError.DivideByZero | MathError.Overflow
              check n != 0 rejects MathError.DivideByZero
              check n < 100 rejects MathError.Overflow
            {
              return n - 1;
            }
            pure Wire(i: Integer): WireId
              rejects WireId.OutOfRange
            {
              let wire: WireId = i;
              return wire;
            }
            pure A(n: Integer, day: Date, span: CalendarDuration, r: Result<Integer, MathError>): Integer {
              return match {{subject}} {
                {{arms ?? "DivideByZero => 0\n    NoSuchDayInMonth => 0"}}
                _ => 1
              };
            }
            """));
    }

    /// <summary>
    /// The twin of the rows above whose callee names a member or an alias's
    /// rejection: through the whole pipeline the match is the handling form
    /// too, so the kind arm is legal and nothing is refused. The as-written
    /// entry and the pipeline agree on these callees.
    /// </summary>
    [Theory]
    [InlineData("Member(n)", "MathError.DivideByZero => 0")]
    [InlineData("Member(n)", "DivideByZero => 0")]
    [InlineData("Members(n)", "MathError.Overflow => 0")]
    [InlineData("Members(n)", "Overflow => 0")]
    [InlineData("Wire(n)", "WireId.OutOfRange => 0")]
    [InlineData("Wire(n)", "OutOfRange => 0")]
    public void AOneOwnerHandlingForm_OfAMemberOrAliasChannel_IsCleanThroughThePipeline(string subject, string arm)
    {
        Assert.Empty(ViaSemanticAnalyzer($$"""
            module Q

            /// A failure.
            error MathError {
              DivideByZero
              Overflow
            }

            /// A wire number.
            type WireId: Integer
              check value >= 0 rejects OutOfRange("a wire id is not negative")

            /// Counts down, refusing zero.
            pure Member(n: Integer): Integer
              rejects MathError.DivideByZero
              check n != 0 rejects MathError.DivideByZero
              verify "counts down" {
                (2) == 1
                (0) rejects MathError.DivideByZero
              }
            {
              return n - 1;
            }

            /// Counts down, refusing zero and big numbers.
            pure Members(n: Integer): Integer
              rejects MathError.DivideByZero | MathError.Overflow
              check n != 0 rejects MathError.DivideByZero
              check n < 100 rejects MathError.Overflow
              verify "counts down" {
                (2) == 1
                (0) rejects MathError.DivideByZero
                (100) rejects MathError.Overflow
              }
            {
              return n - 1;
            }

            /// Lands a number at a wire number.
            pure Wire(i: Integer): WireId
              rejects WireId.OutOfRange
              verify "lands or rejects" {
                (7) == 7
                (-1) rejects WireId.OutOfRange
              }
            {
              let wire: WireId = i;
              return wire;
            }

            /// Handles the call.
            pure A(n: Integer): Integer
              verify "handles" {
                (2) == 1
              }
            {
              return match {{subject}} {
                {{arm}}
                _ => 1
              };
            }
            """));
    }

    [Fact]
    public void TotalFunctionCallSubject_IsJudged_TheDeclineIsForRejectingCallsOnly()
    {
        // The twin of the decline: the same spelling over a callee that declares
        // no rejection is refused, so the decline cannot hide behind every call.
        var diag = Assert.Single(Analyze("""
            module Q
            pure Predecessor(n: Integer): Integer {
              return n - 1;
            }
            pure A(n: Integer): Integer {
              return match Predecessor(n) {
                DivideByZero => 0
                _ => 1
              };
            }
            """));
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, diag.Code);
        Assert.StartsWith(
            "Pattern 'DivideByZero' names nothing: no union declares 'DivideByZero', and match subject "
            + "'Predecessor(n)' has type 'Integer', ",
            diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectingCalleeSubject_StaysSilent_OkErrorAreNotItsSuccessVariants()
    {
        // A match over a REJECTING call is the
        // sanctioned handling form — its value there is Result<T, E> and
        // `Ok`/`Error` arms are exactly how it is consumed. Pinning the
        // subject to the declared SUCCESS union would judge those arms against
        // the wrong domain and refuse every one of them as unknown variants. The
        // call's value is position-dependent, so the spelling declines and
        // this analyzer says nothing.
        Assert.Empty(Analyze("""
            module Q
            union Shape {
              Point
            }
            error ParseError {
              Bad(Code: Integer)
            }
            pure Pick(n: Integer): Shape
              rejects ParseError
              check n >= 0
                rejects ParseError.Bad(n)
            {
              return Shape.Point;
            }
            pure A(n: Integer): Integer {
              return match Pick(n) {
                Ok(v) => 1
                Error(e) => 0
              };
            }
            """));
    }

    [Fact]
    public void EmittingCalleeSubject_IsTheDeclaredUnion_SoAnUnknownPatternIsRefused()
    {
        // An emit-bearing callee returns DomainOutcome<T> at the host
        // boundary, but its call is hoisted at the call site and the subject
        // reads `.Result` (#694) — so the subject's value IS the declared
        // union, and a pattern it does not declare is refused exactly as it
        // is over a non-emitting callee (the twin below).
        var diag = Assert.Single(Analyze("""
            module Q
            union Ping {
              Pinged(N: Integer)
            }
            union Shape {
              Point
            }
            pure Pick(n: Integer): Shape {
              emit Ping.Pinged(n);
              return Shape.Point;
            }
            pure A(n: Integer): Integer {
              return match Pick(n) {
                Bogus => 1
                _ => 0
              };
            }
            """));
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, diag.Code);
        Assert.Contains("Bogus", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Shape'", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CallResultSubject_PinsByTheCalleesDeclaredReturn_AndRefusesAnUnknownPattern()
    {
        // The positive twin: a NON-generic callee's declared return type pins
        // the subject's union (#603) — the type is READ, never inferred from
        // the arm names — so a pattern no union declares is refused instead of
        // reaching codegen as a raw host error.
        var diag = Assert.Single(Analyze("""
            module Q
            union Shape {
              Point
            }
            pure Pick(n: Integer): Shape {
              return Shape.Point;
            }
            pure A(n: Integer): Integer {
              return match Pick(n) {
                Bogus => 1
                _ => 0
              };
            }
            """));
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, diag.Code);
        Assert.Contains("Bogus", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Shape'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("Pick(n)", diag.Message, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------
    // A FOREIGN MODULE PREFIX. `PatternUnionOwner` reads
    // `Gamma.Other.Ev.Missing` as owner `Ev` and drops `Gamma.Other`, so the
    // bare name resolves to whatever `Ev` THIS module sees — a different
    // declaration from the one the author spelled. Reporting on it would name a
    // union the source never referenced, under a non-overridable code.
    // -----------------------------------------------------------------------

    /// <summary>
    /// Runs the full pipeline over two modules, so imports are really wired and
    /// the consumer's symbol table sees exactly what its import clause admits.
    /// Filtered to this rule's two codes: a two-module fixture without verify
    /// rows also raises contract-obligation diagnostics, which are not what
    /// these cases are about.
    /// </summary>
    private static List<Diagnostic> AnalyzeTwoModules(string consumer, string other) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(consumer), TrulicParser.Parse(other)])
            .Diagnostics
            .Where(d => d.Code == DiagnosticCodes.UnknownVariantPattern
                     || d.Code == DiagnosticCodes.ForeignUnionVariantPattern)
            .ToList();

    private const string GammaOther = """
        module Gamma.Other
        union Ev {
          Missing
          Started
        }
        """;

    [Fact]
    public void UnimportedModulePrefix_StaysSilent_NeverNamesTheLocalUnion()
    {
        // The local `Ev` has no `Missing`, so the truncated owner would fire
        // TRULIC2100 naming `Ev` — a union this pattern does not mention.
        Assert.Empty(AnalyzeTwoModules("""
            module Beta.Main
            union Ev {
              Started
            }
            pure F(e: Ev): Integer {
              return match e {
                Gamma.Other.Ev.Missing => 1
                _ => 0
              };
            }
            """, GammaOther));
    }

    [Fact]
    public void UnimportedModulePrefix_StaysSilent_EvenWhenBothUnionsDeclareIt()
    {
        // The sibling spelling: truncation would resolve the local `Ev`, find
        // `Started`, and fall silent for the WRONG reason. Both arms must be
        // silent for the SAME reason — the prefix names nothing in scope — so
        // the two spellings cannot diverge.
        Assert.Empty(AnalyzeTwoModules("""
            module Beta.Main
            union Ev {
              Started
            }
            pure F(e: Ev): Integer {
              return match e {
                Gamma.Other.Ev.Started => 1
                _ => 0
              };
            }
            """, GammaOther));
    }

    [Fact]
    public void SelectivelyImportedModulePrefix_ThatDoesNotBringTheOwner_StillReachesIt()
    {
        // `Ev` is not in the import's type list, but a module qualifier
        // reaches every type its module declares (#694): `Gamma.Other.Ev` is
        // the imported union, not the LOCAL `Ev` the subject has, so the arm
        // names a variant of a different declaration and is TRULIC2098. The
        // prefix and the owner are still resolved as a pair, never re-rooted
        // onto the local union.
        var diag = Assert.Single(AnalyzeTwoModules("""
            module Beta.Main
            import Gamma.Other { Helper }
            union Ev {
              Started
              Stopped
            }
            pure F(e: Ev): Integer {
              return match e {
                Gamma.Other.Ev.Started => 1
                _ => 0
              };
            }
            """, """
            module Gamma.Other
            union Ev {
              Started
              Missing
            }
            pure Helper(n: Integer): Integer {
              return n;
            }
            """));
        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diag.Code);
        Assert.Contains("'Gamma.Other.Ev'", diag.Message);
    }

    [Fact]
    public void SelectivelyImportedModulePrefix_ThatDOESBringTheOwner_IsJudged()
    {
        // The control for the case above: same shape, but the type list brings
        // `Ev`, so the prefix and the owner agree and the rule engages.
        var diag = Assert.Single(AnalyzeTwoModules("""
            module Beta.Main
            import Gamma.Other { Ev }
            union Local {
              Only
            }
            pure F(e: Local): Integer {
              return match e {
                Gamma.Other.Ev.Nope => 1
                _ => 0
              };
            }
            """, """
            module Gamma.Other
            union Ev {
              Started
              Missing
            }
            """));
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, diag.Code);
        Assert.Contains("not a variant of 'Ev'", diag.Message, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------
    // An alias chain continues in the ALIAS DECLARATION's scope. An import
    // filter says what the consumer may SPELL; it has no
    // vote on how a type it can already name unfolds.
    // -----------------------------------------------------------------------

    private const string AliasLib = """
        module A.Lib
        union Other {
          Nix
        }
        union Status {
          Draft
          Active(Level: Integer)
        }
        type SA: Status
        """;

    [Fact]
    public void SelectivelyImportedAlias_WhoseBaseUnionIsHidden_StillResolves()
    {
        // `Status` is not imported, so resolving the chain in the CONSUMER's
        // scope finds nothing and the rule would decline — while the emitter
        // resolves it. Both must reach the same union.
        var diag = Assert.Single(AnalyzeTwoModules("""
            module Z.Consumer
            import A.Lib { SA }
            pure F(s: SA): Integer {
              return match s {
                Bogus => 0
                _ => 1
              };
            }
            """, AliasLib));
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, diag.Code);
        Assert.Contains("not a variant of 'Status'", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SelectivelyImportedAlias_HiddenBase_DeclaredVariant_StaysSilent()
    {
        // The silence twin: the legal arms over the same subject.
        Assert.Empty(AnalyzeTwoModules("""
            module Z.Consumer
            import A.Lib { SA }
            pure F(s: SA): Integer {
              return match s {
                Draft => 0
                Active(k) => k
                _ => 1
              };
            }
            """, AliasLib));
    }

    [Fact]
    public void SelectivelyImportedAlias_HiddenBase_ForeignVariant_IsStillForeign()
    {
        // The partition survives the wider scope: a variant of a DIFFERENT
        // union the consumer can see is foreign, not unknown.
        var diag = Assert.Single(AnalyzeTwoModules("""
            module Z.Consumer
            import A.Lib { SA, Other }
            pure F(s: SA): Integer {
              return match s {
                Nix => 0
                _ => 1
              };
            }
            """, AliasLib));
        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diag.Code);
    }

    [Fact]
    public void AnAliasTheConsumerCannotSpell_IsNotResolvedThroughAnyPath()
    {
        // THE OVER-CORRECTION GUARD. Following the chain in the declaring
        // module's scope must not become "resolve anything in any module".
        // Nothing is imported here, so `SA` names nothing the consumer can
        // reach and the rule has no subject at all — no diagnostic, and in the
        // full pipeline the program is refused as TRULIC2001 before codegen.
        Assert.Empty(AnalyzeTwoModules("""
            module Z.Consumer
            pure F(s: SA): Integer {
              return match s {
                Bogus => 0
                _ => 1
              };
            }
            """, AliasLib));
    }

    [Fact]
    public void ImplicitImportAliasPrefix_IsJudged()
    {
        // A plain `import Probe.Lib` binds `Lib` as an implicit alias
        // (SymbolTable.ImportFrom: `Alias ?? ModulePath.Split('.').Last()`).
        // The registry listed only module paths and EXPLICIT aliases, so this
        // spelling was rejected by both halves.
        var diag = Assert.Single(AnalyzeTwoModules("""
            module Z.Consumer
            import Probe.Lib
            union Local {
              Only
            }
            pure F(e: Local): Integer {
              return match e {
                Lib.Ev.Nope => 1
                _ => 0
              };
            }
            """, """
            module Probe.Lib
            union Ev {
              Started
            }
            """));
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, diag.Code);
        Assert.Equal(
            "Pattern 'Nope' is not a variant of 'Ev', the union the pattern names. "
            + "The arm can never match; check the spelling or name a variant of 'Ev'.",
            diag.Message);
    }

    [Fact]
    public void ImportedModulePathPrefix_IsStillJudged()
    {
        // The CONTROL that makes the two silences above mean something: with the
        // module imported, the prefix names something in scope, so the rule
        // engages and the unknown variant is refused. Without this, a fix that
        // declined every prefixed pattern would pass both tests above.
        var diag = Assert.Single(AnalyzeTwoModules("""
            module Beta.Main
            import Gamma.Other
            union Local {
              Only
            }
            pure F(e: Local): Integer {
              return match e {
                Gamma.Other.Ev.Nope => 1
                _ => 0
              };
            }
            """, GammaOther));
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, diag.Code);
        Assert.Equal(
            "Pattern 'Nope' is not a variant of 'Ev', the union the pattern names. "
            + "The arm can never match; check the spelling or name a variant of 'Ev'.",
            diag.Message);
    }

    [Fact]
    public void ImportAliasPrefix_IsStillJudged()
    {
        // The alias spelling of the same control.
        var diag = Assert.Single(AnalyzeTwoModules("""
            module Beta.Main
            import Gamma.Other as G
            union Local {
              Only
            }
            pure F(e: Local): Integer {
              return match e {
                G.Ev.Nope => 1
                _ => 0
              };
            }
            """, GammaOther));
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, diag.Code);
    }

    [Fact]
    public void OwnModuleNamePrefix_IsStillJudged()
    {
        // A module may qualify with its OWN name; that prefix is in scope.
        var diag = Assert.Single(Analyze("""
            module Beta.Main
            union Ev {
              Started
            }
            pure F(e: Ev): Integer {
              return match e {
                Beta.Main.Ev.Nope => 1
                _ => 0
              };
            }
            """));
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, diag.Code);
    }

    [Fact]
    public void QualifierThatIsNotAUnion_IsRefused()
    {
        AssertSoleUnknown("""
            module Q
            shape Box {
              Width: Integer
            }
            union Shape {
              Point
            }
            type ShapeA: Shape
            pure A(s: Shape): Integer {
              return match s {
                Box.Ghost => 1
                ShapeA.Point => 2
                _ => 0
              };
            }
            """,
            "Pattern 'Box.Ghost' is not a variant of 'Shape': qualifier 'Box' names a type with no variants. "
            + "The arm can never match; name a variant of 'Shape'.",
            line: 11,
            column: 5);
    }

    // -----------------------------------------------------------------------
    // SURFACE COVERAGE. These rules replace a raw Roslyn error over emitted
    // C#, so the walk asks ExpressionRootEnumerator ("what text will be
    // lowered") rather than CodeRootEnumerator ("what must be proved") — the
    // distinction AGENTS.md records as load-bearing, and the one the value rule
    // (TRULIC2099) already honours via CheckVerifyRowInputs / CheckExampleBlocks.
    //
    // The widening is OBSERVABLE, not bookkeeping: a `verify … forall` row's `forall`
    // binding carries a declared type, so a pattern there types positively and
    // both refusals reach it. Verify inputs and example values are reached too,
    // and since #646 landed (a variant VALUE subject types as its union) the
    // refusal fires on those surfaces as well — asserted below.
    // -----------------------------------------------------------------------

    private static string ProofModule(string armSet) => $$"""
        module Q
        union Other {
          Nix
        }
        union Status {
          Draft
          Active
        }
        pure Weigh(s: Status): Integer
          verify "arm" forall (s: Status) {
            (s) == {{armSet}}
          }
        {
          return match s {
            Draft => 0
            _ => 1
          };
        }
        """;

    [Fact]
    public void ProofRowPattern_IsWalked_AndUnknownVariantIsRefused()
    {
        var diag = Assert.Single(Analyze(ProofModule("match s { Bogus => 1, _ => 0, }")));
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, diag.Code);
        Assert.Equal(
            "Pattern 'Bogus' is not a variant of 'Status' — the declared union of match subject 's'. "
            + "The arm can never match; check the spelling or name a variant of 'Status'.",
            diag.Message);
    }

    [Fact]
    public void ProofRowPattern_ForeignVariant_IsTRULIC2098()
    {
        // The partition holds in the widened surface too.
        var diag = Assert.Single(Analyze(ProofModule("match s { Nix => 1, _ => 0, }")));
        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diag.Code);
    }

    [Fact]
    public void ProofRowPattern_DeclaredVariant_StaysSilent()
    {
        // The silence twin of both fires above: widening the walk must not make
        // a correct forall row diagnose.
        Assert.Empty(Analyze(ProofModule("match s { Draft => 0, _ => 1, }")));
    }

    [Fact]
    public void VerifyInputAndExampleValue_TypeAVariantValueSubject_AndRefuseAnUnknownVariant()
    {
        // A verify input and an example value are CLOSED expressions with an
        // empty scope, so the only way to name a union value in them is a
        // variant literal — which now TYPES as its union (#646:
        // ExpressionTypes resolves `Status.Draft` to `Status`), so the rule
        // reaches these surfaces with a typed subject and refuses.
        var verifyDiag = Assert.Single(Analyze("""
            module Q
            union Status {
              Draft
              Active
            }
            pure F(n: Integer): Integer
              verify "smoke" {
                (match Status.Draft { Bogus => 1, _ => 0, }) == 0
              }
            {
              return n;
            }
            """));
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, verifyDiag.Code);
        Assert.Contains("'Bogus'", verifyDiag.Message, StringComparison.Ordinal);
        Assert.Contains("'Status'", verifyDiag.Message, StringComparison.Ordinal);

        // A ROOTLESS declaration — a shape with examples and no functions —
        // which CodeRootEnumerator skipped entirely; ExpressionRootEnumerator
        // reaches it, and the subject now types there too.
        var exampleDiag = Assert.Single(Analyze("""
            module Q
            union Status {
              Draft
              Active
            }
            shape Doc {
              N: Integer

              example Start {
                N: match Status.Draft { Bogus => 1, _ => 0, }
              }
            }
            """));
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, exampleDiag.Code);
        Assert.Contains("'Bogus'", exampleDiag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void VariantValueSubject_TypesInAWalkedFunctionBody_AndRefusesAnUnknownVariant()
    {
        // Retired gap pin (#646): a match whose subject is a variant VALUE
        // (`match Status.Draft { … }`) now types its subject as the union, so
        // the unknown-variant refusal fires here exactly as it does over a
        // parameter-typed subject.
        var diag = Assert.Single(Analyze("""
            module Q
            union Status {
              Draft
              Active
            }
            pure F(n: Integer): Integer {
              return match Status.Draft {
                Bogus => 1
                _ => 0
              };
            }
            """));
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, diag.Code);
        Assert.Equal(
            "Pattern 'Bogus' is not a variant of 'Status' — the declared union of match subject "
            + "'Status.Draft'. The arm can never match; check the spelling or name a variant of 'Status'.",
            diag.Message);
    }

    [Fact]
    public void VariantValueSubject_WithOnlyDeclaredVariants_StaysSilent()
    {
        // The silence twin of the retired gap pins: typing the variant-value
        // subject must not make a CORRECT match over it diagnose.
        Assert.Empty(Analyze("""
            module Q
            union Status {
              Draft
              Active
            }
            pure F(n: Integer): Integer {
              return match Status.Draft {
                Draft => 1
                _ => 0
              };
            }
            """));
    }

    [Fact]
    public void PayloadBindingNames_AreNotPatterns_AndStaySilent()
    {
        // `r` and `q` are BINDERS inside a variant pattern, not variant names.
        // Walking sub-patterns as if they were would refuse every
        // destructuring arm in the language.
        Assert.Empty(Analyze("""
            module Q
            union Shape {
              Circle(Radius: Integer, Quality: Integer)
              Point
            }
            pure A(s: Shape): Integer {
              return match s {
                Circle(r, q) => r + q
                _ => 0
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // The rewritten AST sees the same verdict.
    // -----------------------------------------------------------------------

    /// <summary>The repro with a verify row, so the contract-obligation codes
    /// (TRULIC3001/3005) stay out of the full-pipeline classification.</summary>
    private const string BareReproVerified = """
        module Q
        union Shape {
          Circle(Radius: Integer)
          Point
        }
        pure A(s: Shape): Integer
          verify "smoke" {
            (Shape.Point) == 0
          }
        {
          return match s {
            Bogus => 1
            _ => 0
          };
        }
        """;

    [Fact]
    public void SemanticAnalyzerPath_ReportsTheSameSingleCode()
    {
        Assert.Equal(
            [DiagnosticCodes.UnknownVariantPattern],
            ViaSemanticAnalyzer(BareReproVerified).Select(d => d.Code).Distinct().ToList());
    }

    [Fact]
    public void SemanticAnalyzerPath_StaysSilentOnTheLegalTwin()
    {
        Assert.Empty(ViaSemanticAnalyzer("""
            module Q
            union Shape {
              Circle(Radius: Integer)
              Point
            }
            pure A(s: Shape): Integer
              verify "smoke" {
                (Shape.Point) == 0
              }
            {
              return match s {
                Point => 1
                _ => 0
              };
            }
            """));
    }
}
