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
    public void VariantThatExistsNowhere_StaysSilent_LeftTo592()
    {
        Assert.Empty(Foreign("""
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
            """));
    }

    [Fact]
    public void UnpinnableSubject_StaysSilent_NeverGuessesTheUnion()
    {
        // The subject is a call result, so no declared type pins its union.
        // Per the #598 rule the analyzer must NOT infer the subject's union
        // from the arm names — it stays silent instead.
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
}
