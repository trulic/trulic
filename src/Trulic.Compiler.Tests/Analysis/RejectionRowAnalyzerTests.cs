using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The member a <c>rejects</c> expectation names is resolved at check time,
/// against the error channel the subject declares. Two answers ride on that
/// resolution: an owner no visible type declares is refused here rather than by
/// Roslyn (#743), and a payload field is validated against the member the
/// CHANNEL carries, so a second visible error type sharing the member's name
/// changes no answer.
/// </summary>
public class RejectionRowAnalyzerTests
{
    private static List<Diagnostic> Analyze(string source) =>
        RejectionRowAnalyzer.Analyze(TrulicParser.Parse(source), []).ToList();

    private const string TwoErrors = """
        error MyErr { Boom(X: Integer) }
        error Other { Boom(Y: String) }
        """;

    private static string Module(string row, string errors = TwoErrors) => $$"""
        module Probe.Rows
        {{errors}}
        pure F(n: Integer): Integer
          rejects MyErr
          verify "rows" {
            (0) == 0
            {{row}}
          }
        {
          if (n == 1) { reject MyErr.Boom { X: 1 }; }
          return n;
        }
        """;

    /// <summary>
    /// A bare member is a member of the DECLARED channel, so a second visible
    /// error type declaring the same name never makes the spelling ambiguous.
    /// The field then validates against the member the channel carries.
    /// </summary>
    [Fact]
    public void ABareMember_ResolvesInTheDeclaredChannel_SoAForeignFieldIsReported()
    {
        var diagnostic = Assert.Single(Analyze(Module("""(1) rejects Boom { Y: "a" }""")));

        Assert.Equal(DiagnosticCodes.InvalidVariantConstructionField, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "Variant 'MyErr.Boom' has no field 'Y'. Declared fields: X.",
            diagnostic.Message);
        Assert.Equal(8, diagnostic.Location.Line);
    }

    [Fact]
    public void ABareMemberTheChannelDeclares_WithItsOwnField_IsClean()
    {
        Assert.Empty(Analyze(Module("(1) rejects Boom { X: 99 }")));
    }

    [Fact]
    public void AnOwnerNoVisibleTypeDeclares_IsReported()
    {
        var diagnostic = Assert.Single(Analyze(Module("(1) rejects Nonexistent.Whatever")));

        Assert.Equal(DiagnosticCodes.UndefinedType, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "Verify row rejects 'Nonexistent.Whatever', but 'Nonexistent' is not a "
            + "declared error type; function 'F' rejects 'MyErr'.",
            diagnostic.Message);
        Assert.Equal(8, diagnostic.Location.Line);
    }

    [Fact]
    public void AMemberTheChannelDoesNotDeclare_IsReported()
    {
        var diagnostic = Assert.Single(Analyze(Module("(1) rejects Missing")));

        Assert.Equal(DiagnosticCodes.ClosedRejectionSetViolation, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "Rejection 'Missing' is not a variant of 'MyErr' in function 'F'.",
            diagnostic.Message);
        Assert.Equal(8, diagnostic.Location.Line);
    }

    /// <summary>
    /// A row resolves against every channel of its function's clause, as its
    /// check does (language reference §4.2): a bare member of a later channel
    /// is that channel's, and a bare name none carries names the clause and
    /// lists every member it carries (D-R18).
    /// </summary>
    [Theory]
    [InlineData("(5) rejects Spare", null)]
    [InlineData("(5) rejects Missing", "'E | F' carries: E.Zero, F.Spare.")]
    public void ARowUnderSeveralChannels_ResolvesInEveryChannel(string row, string? help)
    {
        var diagnostics = Analyze($$"""
            module Test.Rows

            error E {
              Zero
            }

            error F {
              Spare
            }

            pure G(a: Integer): Integer
              rejects E | F
              verify "g" {
                (1) == 1
                {{row}}
              }
            { return a; }
            """);
        if (help is null)
        {
            Assert.Empty(diagnostics);
            return;
        }
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.ClosedRejectionSetViolation, diagnostic.Code);
        Assert.Equal("Rejection 'Missing' is not a variant of 'E | F' in function 'G'.", diagnostic.Message);
        Assert.Equal(help, diagnostic.Help);
    }

    /// <summary>
    /// A member of a DIFFERENT error type is a row that can never hold, not a
    /// malformed program: the manifest fails it and names the declared channel.
    /// Reporting it here as well would refuse a legal, if false, claim.
    /// </summary>
    [Fact]
    public void AMemberOfAnotherVisibleErrorType_IsNotReportedHere()
    {
        Assert.Empty(Analyze(Module("""(1) rejects Other.Boom { Y: "a" }""")));
    }

    /// <summary>
    /// A braced expectation compares the fields it writes, so an omitted field
    /// is not a missing construction field (§6.1.3, §7.5).
    /// </summary>
    [Fact]
    public void APartialBracedPayload_IsClean()
    {
        Assert.Empty(Analyze(Module(
            "(1) rejects Boom { X: 1 }",
            "error MyErr { Boom(X: Integer, Y: Integer) }")));
    }

    /// <summary>
    /// A rejection head is withheld from <see cref="VariantConstructionAnalyzer"/>
    /// over every block kind that can hold a rejection row, so this rule
    /// answers each of them. Since #922 that is the <c>verify</c> block without
    /// <c>forall</c> alone: a <c>rejects</c> row inside <c>forall</c> is a parse
    /// error (<c>VerifyForallRemovedKeywordTests</c>).
    /// </summary>
    [Fact]
    public void ASurplusField_IsReported_InAVerifyBlock()
    {
        var diagnostic = Assert.Single(Analyze("""
            module Probe.Blocks
            error MyErr { Boom(X: Integer) }
            pure F(n: Integer): Integer
              rejects MyErr
              verify "happy" {
                (0) == 0
                (1) rejects Boom
              }
              verify "v" {
                (1) rejects Boom { Nope: 1 }
              }
            {
              if (n == 1) { reject MyErr.Boom { X: 1 }; }
              return n;
            }
            """));

        Assert.Equal(DiagnosticCodes.InvalidVariantConstructionField, diagnostic.Code);
        Assert.Equal(
            "Variant 'MyErr.Boom' has no field 'Nope'. Declared fields: X.",
            diagnostic.Message);
    }

    /// <summary>
    /// A subject that rejects nothing can only succeed, so a row stating a
    /// rejection states something no execution can produce.
    /// </summary>
    [Fact]
    public void ARowOnASubjectThatRejectsNothing_IsReported()
    {
        var diagnostic = Assert.Single(Analyze("""
            module Probe.NoChannel
            error MyErr { Boom(X: Integer) }
            pure Plain(n: Integer): Integer
              verify "v" {
                (5) == 5
                (6) rejects MyErr.Boom { X: 1 }
              }
            {
              return n;
            }
            """));

        Assert.Equal(DiagnosticCodes.UndeclaredRejection, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "Verify row rejects 'MyErr.Boom', but function 'Plain' declares no `rejects` clause, "
            + "so it can only succeed.",
            diagnostic.Message);
    }

    /// <summary>A value the field's declared type cannot hold is the slot rule's,
    /// and it answers from <see cref="Trulic.Compiler.Analysis.Binding.ConversionLattice"/>'s table.</summary>
    [Theory]
    [InlineData("""(1) rejects Boom { X: "nine" }""")]
    [InlineData("""(1) rejects Boom("nine")""")]
    public void APayloadValueTheFieldCannotHold_IsReported(string row)
    {
        var diagnostic = Assert.Single(Analyze(Module(row, "error MyErr { Boom(X: Integer) }")));

        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "a `String` cannot fill the `Integer` slot required here by field 'X' of "
            + "'MyErr.Boom': " + TypeProse.Remedy("String", "Integer") + ".",
            diagnostic.Message);
    }

    /// <summary>An expectation states one value per field, so a field written
    /// twice states a contradiction no rejection can meet. The rule for a
    /// field written twice in any list is <c>FieldNameAnalyzer</c>'s (#1353),
    /// so this rule says nothing more, and the analysis reports it once.</summary>
    [Fact]
    public void AFieldWrittenTwice_IsTheFieldNameRules()
    {
        var source = Module("(1) rejects Boom { X: 1, X: 2 }");
        Assert.Empty(Analyze(source));

        var diagnostic = Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Code == DiagnosticCodes.DuplicateFieldName);
        Assert.StartsWith("This expectation names 'X' twice", diagnostic.Message, StringComparison.Ordinal);
    }

    /// <summary>An empty braced payload names no field, so it compares the
    /// member alone — the partial rule at its limit.</summary>
    [Fact]
    public void AnEmptyBracedPayload_IsClean()
    {
        Assert.Empty(Analyze(Module("(1) rejects Boom { }")));
    }

    /// <summary>
    /// A positional row with no arguments points at the ROW. The variant's
    /// declaration is correct code, and may be in another file.
    /// </summary>
    [Fact]
    public void AnEmptyPositionalPayload_ReportsAtTheRow()
    {
        var diagnostic = Assert.Single(Analyze(Module(
            "(1) rejects Boom()", "error MyErr { Boom(X: Integer, Y: Integer) }")));

        Assert.Equal(DiagnosticCodes.PositionalVariantConstruction, diagnostic.Code);
        Assert.Equal(7, diagnostic.Location.Line);
    }

    /// <summary>One code, one wording: the positional rules read the
    /// construction analyzer's own messages. The wording has to fit BOTH
    /// positions, and one of them builds no value — a row states which fields
    /// must match — so it says WRITTEN rather than CONSTRUCTED. The message
    /// names the case and its fields in prose and quotes no head, so a row
    /// head written bare or under its owner draws the same words (D45).</summary>
    [Theory]
    [InlineData("Boom(1, 2)")]
    [InlineData("MyErr.Boom(1, 2)")]
    public void ThePositionalMessages_AreTheConstructionAnalyzersOwn(string head)
    {
        var expectation = Assert.Single(Analyze(Module(
            $"(1) rejects {head}", "error MyErr { Boom(X: Integer, Y: Integer) }")));
        var construction = Assert.Single(
            VariantConstructionAnalyzer.Analyze(TrulicParser.Parse("""
                module Probe.Ctor
                error MyErr { Boom(X: Integer, Y: Integer) }
                pure F(n: Integer): Integer
                  rejects MyErr
                  check n > 0 rejects Boom(1, 2)
                  verify "v" {
                    (1) == 1
                    (0) rejects Boom { X: 1 }
                  }
                {
                  return n;
                }
                """)).ToList());

        Assert.Equal(construction.Code, expectation.Code);
        Assert.Equal(construction.Message, expectation.Message);
        Assert.Contains("write 'MyErr.Boom' by name, with its fields X, Y", expectation.Message);
    }

    [Fact]
    public void APositionalPayloadOfTheWrongArity_IsReported()
    {
        var diagnostic = Assert.Single(Analyze(Module(
            "(1) rejects Boom(1, 2)",
            "error MyErr { Boom(X: Integer) }")));

        Assert.Equal(DiagnosticCodes.PositionalVariantArity, diagnostic.Code);
        Assert.Equal(
            "Variant 'MyErr.Boom' has 1 payload field (X: Integer) but is applied to 2 arguments.",
            diagnostic.Message);
    }

    /// <summary>
    /// A transitions block that rejects no domain error refuses only with its
    /// own <c>NotAllowed</c>, and a row asserting it needs no error union
    /// (#743, #744).
    /// </summary>
    [Fact]
    public void ATransitionRowOverABlockWithoutChecks_AssertsNotAllowed()
    {
        Assert.Empty(RejectionRowAnalyzer.Analyze(TrulicParser.Parse("""
            module Probe.Synth

            union St {
              A
              B
            }

            shape S {
              Status: St

              example AtA { Status: St.A }
              example AtB { Status: St.B }

              transitions on Status {
                Go {
                  A => B
                }

                verify "t" {
                  Go(S.AtA) is { Status: St.B }
                  Go(S.AtB) rejects NotAllowed
                }
              }
            }
            """), []));
    }

    [Fact]
    public void ATransitionRowNamingNoVisibleType_IsReported()
    {
        var diagnostic = Assert.Single(RejectionRowAnalyzer.Analyze(TrulicParser.Parse("""
            module Probe.SynthBad

            union St {
              A
              B
            }

            shape S {
              Status: St

              example AtA { Status: St.A }
              example AtB { Status: St.B }

              transitions on Status {
                Go {
                  A => B
                }

                verify "t" {
                  Go(S.AtA) is { Status: St.B }
                  Go(S.AtB) rejects Nonexistent.Whatever
                }
              }
            }
            """), []));

        // The block rejects nothing of the author's (#744): its only refusal is
        // its own NotAllowed, so a row naming another member is undeclared.
        Assert.Equal(DiagnosticCodes.UndeclaredRejection, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "Verify row rejects 'Nonexistent.Whatever', but 'S' transitions declares no "
            + "`check … rejects` clause, so it refuses only with `NotAllowed`.",
            diagnostic.Message);
    }

    /// <summary>
    /// The block kinds the rows above cover are not a list kept by hand here:
    /// they are the assertion-bearing block collections <see cref="FunctionDecl"/>
    /// declares, read off the AST. <see cref="ForallBlock"/> is one of them, and
    /// the parser keeps a rejection row out of it. A third kind added to the
    /// language fails this rather than slipping past the rows — and past
    /// <c>VariantConstructionAnalyzer.AssertionsOf</c>, the one enumeration the
    /// construction rule and this rule share, which must grow with it.
    /// </summary>
    [Fact]
    public void TheGridsBlockKinds_AreTheOnesTheAstDeclares()
    {
        var blockKinds = typeof(FunctionDecl).GetProperties()
            .Select(p => p.PropertyType)
            .Where(t => t.IsGenericType
                && t.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
            .Select(t => t.GetGenericArguments()[0])
            .Where(t => t.GetProperty("Assertions")?.PropertyType
                == typeof(IReadOnlyList<VerifyAssertion>))
            .ToList();

        Assert.Equal(
            [typeof(VerifyBlock), typeof(ForallBlock)],
            blockKinds);
    }

    /// <summary>
    /// The slot message is the CONSTRUCTION rule's, asserted against that
    /// rule's own output rather than against a copy of its wording. The two
    /// differ only in the site each names — a payload field of an error member,
    /// a field of a shape — which is what each position IS. Everything the
    /// value and the slot decide, the class names and the remedy, is one
    /// string.
    /// </summary>
    [Fact]
    public void TheSlotMessage_IsTheConstructionRulesOwn()
    {
        var row = Assert.Single(Analyze(Module(
            """(1) rejects Boom { X: "nine" }""",
            "error MyErr { Boom(X: Integer) }")));

        var ctorModule = TrulicParser.Parse("""
            module Probe.Ctor
            shape S { Count: Integer }
            pure Build(n: Integer): S
              verify "v" {
                (0) is { Count: 0 }
                (1) is { Count: 1 }
              }
            {
              return S { Count: "nine" };
            }
            """);
        var symbols = new SymbolTable(ctorModule.Name);
        symbols.Register(ctorModule);
        var construction = Assert.Single(
            NumericNarrowingAnalyzer.Analyze(ctorModule, symbols),
            d => d.Code == DiagnosticCodes.ScalarSlotTypeMismatch);

        Assert.Equal(construction.Code, row.Code);
        // "…cannot fill the `Integer` slot required here by" — the value class
        // and the slot, decided by the owner's table.
        Assert.Equal(Before(construction.Message, " by "), Before(row.Message, " by "));
        // "…: a `String` is not an `Integer`, and this language defines…" — the
        // remedy, from the same table.
        Assert.Equal(After(construction.Message, ": "), After(row.Message, ": "));
        // What differs is the SITE, and only the site.
        Assert.Equal("field 'Count' of 'S'", Between(construction.Message, " by ", ": "));
        Assert.Equal("field 'X' of 'MyErr.Boom'", Between(row.Message, " by ", ": "));
    }

    private static string Before(string text, string marker) =>
        text[..text.IndexOf(marker, StringComparison.Ordinal)];

    private static string After(string text, string marker) =>
        text[(text.IndexOf(marker, StringComparison.Ordinal) + marker.Length)..];

    private static string Between(string text, string open, string close) =>
        Before(After(text, open), close);

    /// <summary>
    /// A member applied twice states two payloads for one member. Refused where
    /// it is written: a decline would report <c>Unverified</c> on a spelling
    /// whose author plainly meant a member, and would say nothing about the
    /// payload it states twice.
    /// </summary>
    [Fact]
    public void AMemberAppliedTwice_IsReported()
    {
        var diagnostic = Assert.Single(Analyze(Module("(1) rejects Boom(1)(2)")));

        Assert.Equal(DiagnosticCodes.InvalidVariantConstructionField, diagnostic.Code);
        Assert.Equal(
            "A `rejects` expectation applies an error member to one argument list, "
            + "written positionally or by name. Boom(1)(2) is neither.",
            diagnostic.Message);
        Assert.Equal(8, diagnostic.Location.Line);
    }

    /// <summary>
    /// A subject with NO channel and a malformed application draws the spelling
    /// rule, not the no-channel rule: the row states a payload nothing can read
    /// whether or not the subject can reject at all, and reporting both would
    /// point at one defect twice. Pinned because the two rules meet here and
    /// nothing else says which wins.
    /// </summary>
    [Fact]
    public void AMalformedApplication_OutranksTheNoChannelRule()
    {
        var diagnostic = Assert.Single(Analyze("""
            module Probe.NoChannelRows
            error MyErr { Boom(X: Integer) }
            pure F(n: Integer): Integer
              verify "rows" {
                (0) == 0
                (1) rejects Boom(1)(2)
              }
            {
              return n;
            }
            """));

        Assert.Equal(DiagnosticCodes.InvalidVariantConstructionField, diagnostic.Code);
        Assert.Contains("is neither", diagnostic.Message);
    }

    /// <summary>
    /// Whether a slot name IS the built-in it spells is ONE answer, and both
    /// surfaces read it: an alias a selective import EXCLUDES shadows nothing,
    /// so the row and the construction at the identical slot are refused
    /// TOGETHER. Asserted as a count and two locations, because dropping either
    /// surface leaves the other still reporting <c>TRULIC2115</c>.
    /// </summary>
    [Fact]
    public void AnExcludedAlias_HidesTheBuiltInFromNeitherSurface()
    {
        var lib = TrulicParser.Parse("""
            module Probe.HidingLib
            type Integer: String
            shape Other { N: String }
            """);
        var consumer = TrulicParser.Parse("""
            module Probe.HidingConsumer
            import Probe.HidingLib { Other }
            shape S { Count: Integer }
            error E { Bad(X: Integer) }
            pure Build(n: Integer): S
              verify "ctor" {
                (0) is { Count: 0 }
                (1) is { Count: 1 }
              }
            {
              return S { Count: "nine" };
            }
            pure F(n: Integer): Integer
              rejects E
              verify "row" {
                (0) == 0
                (9) == 9
                (1) rejects Bad { X: "nine" }
              }
            {
              if (n == 1) { reject E.Bad { X: 1 }; }
              return n;
            }
            """);

        var mismatches = SemanticAnalyzer.Analyze([lib, consumer]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.ScalarSlotTypeMismatch)
            .OrderBy(d => d.Location.Line)
            .ToList();

        Assert.Equal(2, mismatches.Count);
        // The CONSTRUCTION, from the owner's own walk.
        Assert.Equal(11, mismatches[0].Location.Line);
        Assert.Contains("field 'Count' of 'S'", mismatches[0].Message);
        // The ROW, from the rule that reads the same answer.
        Assert.Equal(18, mismatches[1].Location.Line);
        Assert.Contains("field 'X' of 'E.Bad'", mismatches[1].Message);
    }

    /// <summary>
    /// An arithmetic constant declines at this rule in BOTH operand orders,
    /// because the owner declines a composed value: its class is a widening
    /// question the operands answer together, and reading one of them makes
    /// acceptance depend on the order the author wrote.
    /// </summary>
    [Theory]
    [InlineData("1 + 1.5")]
    [InlineData("1.5 + 1")]
    public void AnArithmeticConstant_DeclinesInEitherOrder(string value)
    {
        Assert.Empty(Analyze(Module($"(1) rejects Boom {{ X: {value} }}")));
    }
}
