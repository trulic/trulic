using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #597: a <c>match</c> arm — or a <c>table</c> row pattern — that names a
/// variant of a union OTHER than the subject's can never match. Analysis used
/// to accept it, the verification tier typed the arm's bindings from the
/// foreign union and reported the obligation <c>Verified</c> for a branch no
/// execution can reach, and codegen then failed with a raw Roslyn CS8121 over
/// C# the author never wrote. TRULIC2098 turns all of that into one located
/// compile-time error naming the variant, its owning union, and the subject's.
/// </summary>
public class ForeignVariantPatternTests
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

    private static List<Diagnostic> Foreign(string source) =>
        Analyze(source).Where(d => d.Code == DiagnosticCodes.ForeignUnionVariantPattern).ToList();

    /// <summary>
    /// Runs the full semantic pipeline, so the analyzer sees the REWRITTEN AST
    /// (<c>Union.Variants.Variant</c> patterns). Both forms must diagnose
    /// identically — the rewriter deliberately leaves a foreign qualifier alone.
    /// </summary>
    private static List<Diagnostic> ForeignViaSemanticAnalyzer(string source)
    {
        var module = TrulicParser.Parse(source);
        var result = SemanticAnalyzer.Analyze([module]);
        return result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.ForeignUnionVariantPattern)
            .ToList();
    }

    // -----------------------------------------------------------------------
    // The issue repro
    // -----------------------------------------------------------------------

    private const string Repro = """
        module Test.Foreign
        union Other {
          Bumped(Amount: Integer)
          Nix
        }
        union Ev {
          Bumped(Amount: String)
          Reset
        }
        pure Handle(evt: Ev): Integer {
          return match evt {
            Other.Bumped(amount) => 1
            _ => 0
          };
        }
        """;

    [Fact]
    public void QualifiedForeignVariantArm_ProducesDiagnostic_NamingAllThreeSymbols()
    {
        var diag = Assert.Single(Foreign(Repro));

        Assert.Equal("TRULIC2098", diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        // The variant, the union it really belongs to, and the subject's union.
        Assert.Contains("'Bumped'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Other'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Ev'", diag.Message, StringComparison.Ordinal);
        // …plus the subject the author wrote, so the match is findable.
        Assert.Contains("'evt'", diag.Message, StringComparison.Ordinal);
        // Located at the offending pattern, not the match head.
        Assert.Equal(12, diag.Location.Line);
        Assert.Equal(5, diag.Location.Column);
    }

    [Fact]
    public void MatchArmMessage_IsPinnedWhole()
    {
        // The message is the analyzer's whole output surface: pin every
        // character, not a substring, so no part of it can mutate undetected.
        var diag = Assert.Single(Foreign(Repro));
        Assert.Equal(
            "Pattern 'Bumped' is a variant of 'Other', not of 'Ev' — the declared union of match "
            + "subject 'evt'. The arm can never match; qualify it with 'Ev' or remove it.",
            diag.Message);
    }

    [Fact]
    public void TableRowMessage_IsPinnedWhole_AndOffersTheOtherFix()
    {
        // `Nix` is absent from `Ev` entirely, so re-qualifying would not help —
        // the message says so, and the row vocabulary replaces the arm's.
        var diag = Assert.Single(Foreign("""
            module Test.Foreign
            union Other {
              Nix
              Bump
            }
            union Ev {
              Reset
              Bump
            }
            pure Handle(evt: Ev): Integer {
              return table (evt) {
                (Other.Nix) => 5
                (_) => 0
              };
            }
            """));
        Assert.Equal(
            "Pattern 'Nix' is a variant of 'Other', not of 'Ev' — the declared union of table "
            + "input 'evt'. The row can never match; name a variant of 'Ev' or remove it.",
            diag.Message);
    }

    [Fact]
    public void BareVariantOwnedByTwoUnions_NamesBothOwners()
    {
        var diag = Assert.Single(Foreign("""
            module Test.Foreign
            union Zed {
              Nix
            }
            union Other {
              Nix
            }
            union Ev {
              Reset
            }
            pure Handle(evt: Ev): Integer {
              return match evt {
                Nix => 1
                _ => 0
              };
            }
            """));
        // Both owners, ordinally sorted so the message is deterministic.
        Assert.Equal(
            "Pattern 'Nix' is a variant of 'Other' or 'Zed', not of 'Ev' — the declared union of "
            + "match subject 'evt'. The arm can never match; name a variant of 'Ev' or remove it.",
            diag.Message);
    }

    [Fact]
    public void BareInjectedInvalidState_FindsItsOwner_ViaTheEffectiveVariantSet()
    {
        // `InvalidState` is injected by the compiler into every
        // transition-rejection union (#415) — it is NOT in `ErrorDecl.Variants`.
        // The owner scan therefore has to go through the same effective-variant
        // resolution the qualified path uses; reading the raw declared variants
        // would find no owner and let this arm pass silently.
        var diag = Assert.Single(Foreign("""
            module Test.Foreign
            error Rej {
              Nope
            }
            union Ev {
              Reset
              Bump
            }
            shape Doc {
              Level: Integer
              State: Ev

              transitions on State {
                Go() {
                  Reset => Bump
                    check Level > 0
                      rejects Rej.Nope
                  Bump => Bump
                }
              }
            }
            pure Handle(evt: Ev): Integer {
              return match evt {
                InvalidState => 1
                _ => 0
              };
            }
            """));
        Assert.Equal(
            "Pattern 'InvalidState' is a variant of 'Rej', not of 'Ev' — the declared union of "
            + "match subject 'evt'. The arm can never match; name a variant of 'Ev' or remove it.",
            diag.Message);
    }

    [Fact]
    public void ExternFaultSubject_ResolvesAsAnErrorDomain()
    {
        // `ExternFault` is a BUILT-IN error type — resolvable only when the
        // lookup opts into error types. Its effective variant set is empty here
        // (no extern declares a fault), so a foreign variant is still reported.
        var diag = Assert.Single(Foreign("""
            module Test.Foreign
            union Other {
              Nix
            }
            pure Describe(e: ExternFault): Integer {
              return match e {
                Other.Nix => 1
                _ => 0
              };
            }
            """));
        Assert.Equal(
            "Pattern 'Nix' is a variant of 'Other', not of 'ExternFault' — the declared union of "
            + "match subject 'e'. The arm can never match; name a variant of 'ExternFault' or remove it.",
            diag.Message);
    }

    [Fact]
    public void TableRow_NarrowerThanTheInputList_IsWalkedWithoutThrowing()
    {
        // A row with fewer patterns than the table has inputs (an arity defect
        // other checks own). Column walking must stop at the narrower of the
        // two — reading past either end would throw inside analysis.
        Assert.Empty(Foreign("""
            module Test.Foreign
            union Other {
              Nix
              Bump
            }
            union Ev {
              Reset
              Bump
            }
            pure Handle(a: Other, b: Ev): Integer {
              return table (a, b) {
                (Other.Nix) => 5
                (_, _) => 0
              };
            }
            """));
    }

    [Fact]
    public void NullArguments_ThrowArgumentNullException()
    {
        var module = TrulicParser.Parse("module Test.Foreign");
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);

        Assert.Throws<ArgumentNullException>(
            () => ForeignVariantPatternAnalyzer.Analyze(null!, symbols, [module]));
        Assert.Throws<ArgumentNullException>(
            () => ForeignVariantPatternAnalyzer.Analyze(module, null!, [module]));
        Assert.Throws<ArgumentNullException>(
            () => ForeignVariantPatternAnalyzer.Analyze(module, symbols, null!));
    }

    [Fact]
    public void DataOnlyModule_LowersNoCodeRoot_AndYieldsNothing()
    {
        Assert.Empty(Foreign("""
            module Test.Foreign
            union Other {
              Nix
            }
            union Ev {
              Reset
            }
            """));
    }

    [Fact]
    public void QualifiedForeignVariantArm_SurfacedBySemanticAnalyzer_OverRewrittenAst()
    {
        var diag = Assert.Single(ForeignViaSemanticAnalyzer(Repro));
        Assert.Equal("TRULIC2098", diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal(12, diag.Location.Line);
    }

    // -----------------------------------------------------------------------
    // Every pattern form that can name a variant
    // -----------------------------------------------------------------------

    [Theory]
    // Bare variant of another union (the subject's union has no such variant).
    [InlineData("Nix", 1)]
    // Qualified, no payload.
    [InlineData("Other.Nix", 1)]
    // Positional destructuring.
    [InlineData("Other.Bumped(amount)", 1)]
    // Named-record destructuring (ADR-0013).
    [InlineData("Other.Bumped { Amount: amount }", 1)]
    public void EveryPatternForm_NamingAForeignVariant_IsDiagnosed(string pattern, int expected)
    {
        var diags = Foreign($$"""
            module Test.Foreign
            union Other {
              Bumped(Amount: Integer)
              Nix
            }
            union Ev {
              Bumped(Amount: String)
              Reset
            }
            pure Handle(evt: Ev): Integer {
              return match evt {
                {{pattern}} => 1
                _ => 0
              };
            }
            """);

        Assert.Equal(expected, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, d.Code));
    }

    [Fact]
    public void EveryOffendingArm_IsReported_NotJustTheFirst()
    {
        var diags = Foreign("""
            module Test.Foreign
            union Other {
              Bumped(Amount: Integer)
              Nix
            }
            union Ev {
              Bumped(Amount: String)
              Reset
            }
            pure Handle(evt: Ev): Integer {
              return match evt {
                Other.Bumped(amount) => 1
                Other.Nix => 2
                Ev.Reset => 3
                _ => 0
              };
            }
            """);

        Assert.Equal(2, diags.Count);
        Assert.Equal([12, 13], diags.Select(d => d.Location.Line).ToList());
        Assert.All(diags, d => Assert.True(d.Location.Column > 0, "column must be populated"));
    }

    /// <summary>
    /// A claim row is written in the enclosing function's scope, so a subject
    /// the <c>forall</c> never quantified still types — and a dead arm inside a
    /// <c>proof</c> is refused exactly as one in a body is. This rule reads the
    /// subject through <c>ExpressionRootEnumerator</c>'s scope like the
    /// narrowing rule does, so the claim scope is not one consumer's concern: a
    /// scope holding only the quantified names leaves this program clean at
    /// <c>compile check</c> with an arm no execution can reach, and the
    /// verification tier types its bindings from the foreign union.
    /// </summary>
    [Theory]
    [InlineData("Started", 1)]
    [InlineData("Idle", 0)]
    public void ADeadArmInAClaimRow_OverAnUnquantifiedParameter_IsDiagnosed(
        string arm, int expected)
    {
        Assert.Equal(expected, Foreign(ClaimOverAnUnquantifiedParameter("proof", arm)).Count);
    }

    /// <summary>
    /// The same program under the other claim tier is SILENT, and that is the
    /// tier speaking rather than a gap in this rule. A <c>conjecture</c> is
    /// sampled within each binding's domain (§6.10), so <c>ConjectureSampler</c>
    /// reports an unquantified parameter <c>unbound</c> and the claim scope does
    /// not type what the tier cannot bind — the subject then has no union and
    /// this rule declines, exactly as it declines on any untypeable subject.
    /// The proof row above is the control: the two differ only in the keyword.
    /// <c>ClaimScopeTierAgreementTests</c> (verification tests) derives both
    /// sides of that correspondence.
    /// </summary>
    [Theory]
    [InlineData("Started")]
    [InlineData("Idle")]
    public void ADeadArmInAConjectureRow_OverAnUnquantifiedParameter_IsNotReached(string arm)
    {
        Assert.Empty(Foreign(ClaimOverAnUnquantifiedParameter("conjecture", arm)));
    }

    private static string ClaimOverAnUnquantifiedParameter(string keyword, string arm) =>
        $$"""
            module Test.Foreign
            union Other {
              Started
            }
            union Signal {
              Idle
              Ready(Amount: Integer)
            }
            pure Rate(s: Signal, n: Integer): Integer
              {{keyword}} "rate is at or above zero" forall (n) {
                (Signal.Idle, n) >= match s {
                  {{arm}} => 0
                  _ => 0
                }
              }
            {
              return match s {
                Idle => 0
                Ready(v) => v
              };
            }
            """;

    // -----------------------------------------------------------------------
    // Positive cases — nothing that is legal today may start failing
    // -----------------------------------------------------------------------

    [Fact]
    public void CorrectlyQualifiedArm_OnItsOwnUnion_Passes()
    {
        Assert.Empty(Foreign("""
            module Test.Foreign
            union Other {
              Bumped(Amount: Integer)
              Nix
            }
            union Ev {
              Bumped(Amount: String)
              Reset
            }
            pure Handle(evt: Ev): Integer {
              return match evt {
                Ev.Bumped(amount) => 1
                Ev.Reset => 2
              };
            }
            """));
    }

    [Fact]
    public void BareVariantOfTheSubjectsOwnUnion_Passes()
    {
        Assert.Empty(Foreign("""
            module Test.Foreign
            union Other {
              Bumped(Amount: Integer)
              Nix
            }
            union Ev {
              Bumped(Amount: String)
              Reset
            }
            pure Handle(evt: Ev): Integer {
              return match evt {
                Bumped(amount) => 1
                Reset => 2
              };
            }
            """));
    }

    [Fact]
    public void UnrelatedShapeNameInAPattern_StaysSilent()
    {
        // A shape is not a union, so nothing positively establishes a foreign
        // OWNER — this stays exactly as it behaved before (#592's territory).
        Assert.Empty(Foreign("""
            module Test.Foreign
            shape Box {
              Width: Integer
            }
            union Ev {
              Bumped(Amount: String)
              Reset
            }
            pure Handle(evt: Ev): Integer {
              return match evt {
                Box.Width => 1
                _ => 0
              };
            }
            """));
    }

    [Fact]
    public void AliasNameInAPattern_StaysSilent()
    {
        Assert.Empty(Foreign("""
            module Test.Foreign
            type Positive: Integer
            union Ev {
              Bumped(Amount: String)
              Reset
            }
            pure Handle(evt: Ev): Integer {
              return match evt {
                Positive.Reset => 1
                _ => 0
              };
            }
            """));
    }

    [Fact]
    public void VariantThatExistsNowhere_IsNotForeign_ItIsUnknown()
    {
        // The two refusals PARTITION the space, so this one must not also
        // report TRULIC2098 — "'Ghost' is a variant of 'Other'" would be false.
        // The positive half (TRULIC2100 fires here) is
        // UnknownVariantPatternTests.QualifiedOwnerLacksTheVariant_*.
        const string source = """
            module Test.Foreign
            union Other {
              Nix
            }
            union Ev {
              Reset
            }
            pure Handle(evt: Ev): Integer {
              return match evt {
                Other.Ghost => 1
                _ => 0
              };
            }
            """;
        Assert.Empty(Foreign(source));
        Assert.Equal(
            [DiagnosticCodes.UnknownVariantPattern],
            Analyze(source).Select(d => d.Code).ToList());
    }

    [Fact]
    public void CallResultSubject_IsPinnedByTheDeclaredReturnType_AndFlagged()
    {
        // #603: the subject is a call, and a call's declared return type is now
        // read by the binder — so the subject IS pinned and the dead
        // `Other.Nix` arm is flagged. Still not INFERRED from the arm names:
        // the union comes from `Pick`'s declaration.
        var diag = Assert.Single(Foreign("""
            module Test.Foreign
            union Other {
              Nix
              Bump
            }
            union Ev {
              Reset
              Bump
            }
            pure Pick(n: Integer): Ev {
              return Ev.Reset;
            }
            pure Handle(n: Integer): Integer {
              return match Pick(n) {
                Other.Nix => 1
                _ => 0
              };
            }
            """));
        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diag.Code);
        Assert.Contains("'Nix'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Other'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Ev'", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnpinnableSubject_StaysSilent_NeverGuessesTheUnion()
    {
        // The residual: a callee nothing declares leaves the subject untyped, so
        // no declared type pins its union. Per the #598/#603 rule the analyzer
        // must NOT infer the subject's union from the arm names — it stays
        // silent instead.
        Assert.Empty(Foreign("""
            module Test.Foreign
            union Other {
              Nix
              Bump
            }
            union Ev {
              Reset
              Bump
            }
            pure Handle(n: Integer): Integer {
              return match Nowhere(n) {
                Other.Nix => 1
                _ => 0
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // ALIAS-typed subjects (#620). The rule declined these while an alias-typed
    // match subject did not lower at all; it does now, so the pattern rule
    // follows the value rule (TRULIC2099) and resolves the chain.
    // -----------------------------------------------------------------------

    [Fact]
    public void AliasTypedSubject_ResolvesToTheAliasedUnion_AndDiagnoses()
    {
        var diag = Assert.Single(Foreign("""
            module Test.Foreign
            union Other {
              Nix
            }
            union Ev {
              Reset
            }
            type EvA: Ev
            pure Handle(evt: EvA): Integer {
              return match evt {
                Other.Nix => 1
                _ => 0
              };
            }
            """));

        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diag.Code);
        // The message names the UNION the alias renames, not the alias: that is
        // the domain whose variants the arm had to come from.
        Assert.Equal(
            "Pattern 'Nix' is a variant of 'Other', not of 'Ev' — the declared union of match "
            + "subject 'evt'. The arm can never match; name a variant of 'Ev' or remove it.",
            diag.Message);
        Assert.Equal(11, diag.Location.Line);
        Assert.Equal(5, diag.Location.Column);
    }

    [Fact]
    public void AliasChainedSubject_WalksEveryHop()
    {
        var diag = Assert.Single(Foreign("""
            module Test.Foreign
            union Other {
              Nix
            }
            union Ev {
              Reset
            }
            type EvA: Ev
            type EvB: EvA
            pure Handle(evt: EvB): Integer {
              return match evt {
                Other.Nix => 1
                _ => 0
              };
            }
            """));

        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diag.Code);
        // The WHOLE message: a substring leaves the rest of it free to mutate,
        // and reaching 'Ev' through BOTH hops is exactly what this test claims.
        Assert.Equal(
            "Pattern 'Nix' is a variant of 'Other', not of 'Ev' — the declared union of match "
            + "subject 'evt'. The arm can never match; name a variant of 'Ev' or remove it.",
            diag.Message);
    }

    [Fact]
    public void AliasTypedSubject_WithItsOwnUnionsVariant_StaysSilent()
    {
        // The SILENCE twin of the two fires above: the alias renames the union,
        // so its own variants are exactly the legal patterns. Without this, a
        // rule that resolved the chain but compared against the wrong domain
        // would pass both fire tests and refuse every legal alias match.
        Assert.Empty(Analyze("""
            module Test.Foreign
            union Other {
              Nix
            }
            union Ev {
              Reset
              Bumped(Amount: Integer)
            }
            type EvA: Ev
            pure Handle(evt: EvA): Integer {
              return match evt {
                Reset => 1
                Ev.Bumped(a) => a
                _ => 0
              };
            }
            """));
    }

    [Fact]
    public void AliasOverAPrimitive_IsNotAUnion_AndStaysSilent()
    {
        // The chain ends in `Integer`, which is no variant domain, so the walk
        // resolves nothing and the predicate arms are judged by nobody here.
        Assert.Empty(Analyze("""
            module Test.Foreign
            union Other {
              Nix
            }
            type Level: Integer
            pure Handle(n: Level): Integer {
              return match n {
                >= 10 => 1
                _ => 0
              };
            }
            """));
    }

    [Fact]
    public void LetShadowedSubject_UsesTheInnerBinding_NotTheParameter()
    {
        // `evt` is rebound by a `let` of a DIFFERENT union type, so the arm is
        // correct and must not be flagged. Reading the root scope (the
        // parameter) instead of the binder's threaded scope would make this a
        // false positive on legal code.
        Assert.Empty(Foreign("""
            module Test.Foreign
            union Other {
              Nix
              Bump
            }
            union Ev {
              Reset
              Bump
            }
            pure Handle(evt: Ev): Integer {
              let evt = Other.Nix;
              return match evt {
                Other.Nix => 1
                _ => 0
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Match STATEMENT position (the arm bodies are statements, not expressions)
    // -----------------------------------------------------------------------

    [Fact]
    public void MatchStatement_ForeignVariantArm_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign("""
            module Test.Foreign
            union Other {
              Nix
              Bump
            }
            union Ev {
              Reset
              Bump
            }
            pure Handle(evt: Ev): Integer {
              match evt {
                Other.Nix => {
                  return 1;
                }
                _ => {
                  return 0;
                }
              };
            }
            """));

        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diag.Code);
        Assert.Equal(12, diag.Location.Line);
    }

    // -----------------------------------------------------------------------
    // Code roots beyond a function body
    // -----------------------------------------------------------------------

    [Fact]
    public void ForeignVariantArm_InAShapeCheck_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign("""
            module Test.Foreign
            union Other {
              Nix
              Bump
            }
            union Ev {
              Reset
              Bump
            }
            error Bad {
              Nope
            }
            shape Holder {
              State: Ev

              check match State {
                Other.Nix => true
                _ => false
              } rejects Bad.Nope
            }
            """));

        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diag.Code);
        Assert.Equal(17, diag.Location.Line);
    }

    [Fact]
    public void ForeignVariantArm_InAProjectionHandler_IsDiagnosed()
    {
        // A projection handler is a code root the per-function walk never
        // reaches; the handler binds `state`, typed by the projection.
        var diag = Assert.Single(Foreign("""
            module Test.Foreign
            union Other {
              Nix
              Bump
            }
            union Ev {
              Reset
              Bump
            }
            shape Counter {
              Latest: Ev
            }
            projection Counter handles Ev {
              init {
                Latest: Ev.Reset,
              }

              when Bump(e) {
                return state with {
                  Latest: match state.Latest {
                    Other.Nix => Ev.Reset
                    _ => Ev.Bump
                  },
                };
              }
            }
            """));

        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diag.Code);
        Assert.Equal(21, diag.Location.Line);
    }

    // -----------------------------------------------------------------------
    // Decision tables — the same defect in the neighbouring construct
    // -----------------------------------------------------------------------

    [Fact]
    public void TableRow_NamingAForeignVariant_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign("""
            module Test.Foreign
            union Other {
              Nix
              Bump
            }
            union Ev {
              Reset
              Bump
            }
            pure Handle(evt: Ev): Integer {
              return table (evt) {
                (Other.Nix) => 5
                (Ev.Bump) => 1
                (_) => 0
              };
            }
            """));

        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diag.Code);
        Assert.Contains("'Nix'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Other'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'Ev'", diag.Message, StringComparison.Ordinal);
        Assert.Equal(12, diag.Location.Line);
    }

    [Fact]
    public void TableRow_ChecksEachColumnAgainstItsOwnInput()
    {
        // Two union-typed inputs: the offending pattern is in column 2, whose
        // union is `Ev` — column 1's union (`Other`) must not launder it.
        var diag = Assert.Single(Foreign("""
            module Test.Foreign
            union Other {
              Nix
              Bump
            }
            union Ev {
              Reset
              Bump
            }
            pure Handle(a: Other, b: Ev): Integer {
              return table (a, b) {
                (Other.Nix, Other.Bump) => 5
                (_, _) => 0
              };
            }
            """));

        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diag.Code);
        Assert.Contains("'Ev'", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TableRow_CorrectlyQualifiedPerColumn_Passes()
    {
        Assert.Empty(Foreign("""
            module Test.Foreign
            union Other {
              Nix
              Bump
            }
            union Ev {
              Reset
              Bump
            }
            pure Handle(a: Other, b: Ev): Integer {
              return table (a, b) {
                (Other.Nix, Ev.Bump) => 5
                (Nix, Reset) => 4
                (_, _) => 0
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Error unions
    // -----------------------------------------------------------------------

    [Fact]
    public void ForeignErrorVariantArm_OnAnErrorSubject_IsDiagnosed()
    {
        var diag = Assert.Single(Foreign("""
            module Test.Foreign
            error OtherFault {
              Nope
            }
            error EvFault {
              Denied
            }
            pure Describe(e: EvFault): Integer {
              return match e {
                OtherFault.Nope => 1
                _ => 0
              };
            }
            """));

        Assert.Equal(DiagnosticCodes.ForeignUnionVariantPattern, diag.Code);
        Assert.Contains("'OtherFault'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("'EvFault'", diag.Message, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------
    // #1130: a value path rooted at a name bound at the match
    // -----------------------------------------------------------------------

    /// <summary>
    /// A path rooted at a <c>let</c> or a parameter, at any depth, is a value
    /// and TRULIC2131 refuses it. A path whose qualifier names a union stays a
    /// variant under a value of that name (Color Color), and is silent.
    /// </summary>
    [Fact]
    public void APathRootedAtABoundName_IsAValue_AndAUnionQualifierIsAVariant()
    {
        var module = TrulicParser.Parse("""
            module Test.Paths
            union Status {
              Draft
              Live
            }
            shape Inner {
              St: Status
            }
            shape Outer {
              In: Inner
            }
            pure FromLet(c: Status): Integer {
              let h = Inner { St: Status.Live };
              return match c {
                h.St => 1
                _ => 0
              };
            }
            pure FromParameter(c: Status, o: Outer): Integer {
              return match c {
                o.In.St => 1
                _ => 0
              };
            }
            pure ColorColor(Status: Option<Status>): Integer {
              return match Status {
                Some(Status.Draft) => 1
                _ => 0
              };
            }
            """);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error
                        && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}")
            .ToList();
        const string Tail = "whose type 'Status' has variants. A pattern over a value of type 'Status' is "
                            + "a variant of 'Status' or `_`; compare with a value in an `if` instead.";
        Assert.Equal(
            [
                $"TRULIC2131 15:5 Pattern 'h.St' is a value, not a variant of the match subject 'c', {Tail}",
                $"TRULIC2131 21:5 Pattern 'o.In.St' is a value, not a variant of the match subject 'c', {Tail}",
            ],
            errors);
    }
}
