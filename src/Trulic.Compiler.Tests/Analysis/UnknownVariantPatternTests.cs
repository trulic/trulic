using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #592: a <c>match</c> arm — or a <c>table</c> row pattern — naming a variant
/// NO union declares passed <c>compile check</c> silently and reached codegen,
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
        // EFFECTIVE variants (extern faults, the injected InvalidState) are the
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
        Assert.Empty(Analyze("""
            module Q
            union Shape {
              Circle(Radius: Integer)
              Point
            }
            pure A(s: Shape): Integer {
              return match s {
                Point => 1
                Shape.Circle(r) => r
                Circle { Radius: r } => r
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
        // The subject is a call result, so no declared type pins its union.
        // Per the #598 rule the analyzer must not infer it from the arm names —
        // which is the ONLY thing that could make a claim here.
        Assert.Empty(Analyze("""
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
    }

    [Fact]
    public void QualifierThatIsNotAUnion_StaysSilent()
    {
        // A shape / alias / module qualifier attributes no owner, so there is
        // no union to say the variant is missing from. The alias-QUALIFIED
        // spelling in particular denotes nothing at all in the emitted C#
        // (#629), which is a different defect from a misspelt variant.
        Assert.Empty(Analyze("""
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
