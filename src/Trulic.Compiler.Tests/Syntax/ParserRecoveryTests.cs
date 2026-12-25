using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Parsing;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// Tests for the recursive-descent parser's error recovery, multi-error
/// reporting, diagnostic enrichment (labels, help, expected/found), and the
/// keyword suggestion catalog (#263).
/// </summary>
public class ParserRecoveryTests
{
    private static List<Diagnostic> ParseErrors(string source)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);
        Assert.Null(module);
        return diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
    }

    /// <summary>
    /// Asserts that some reported error's help text contains the fragment.
    /// Branch-free on purpose: joining help texts avoids compound lambda
    /// predicates whose short-circuit branches never execute in passing runs.
    /// </summary>
    private static void AssertHelpContains(IEnumerable<Diagnostic> errors, string fragment)
    {
        // string.Join treats null elements as empty strings, so no ?? needed.
        var allHelp = string.Join("\n---\n", errors.Select(e => e.Help));
        Assert.Contains(fragment, allHelp, StringComparison.Ordinal);
    }

    private static void AssertNoHelpContains(IEnumerable<Diagnostic> errors, string fragment)
    {
        var allHelp = string.Join("\n---\n", errors.Select(e => e.Help));
        Assert.DoesNotContain(fragment, allHelp, StringComparison.Ordinal);
    }

    // =========================================================================
    // Multi-error reporting (acceptance criterion: 3 independent errors → 3
    // diagnostics, not one followed by parser collapse)
    // =========================================================================

    [Fact]
    public void ThreeIndependentDeclarationErrors_ProduceThreeDiagnostics()
    {
        var errors = ParseErrors("""
            module Test.Multi

            shape Order {
              Id String
            }

            pure Add(a: Integer, b: Integer): Integer
            {
              let s = a + b return s
            }

            union Status {
            }
            """);

        Assert.Equal(3, errors.Count);

        // Each error points at its own cause, in source order.
        Assert.Contains("`Id`", errors[0].Message);
        Assert.Equal(4, errors[0].Location.Line);

        Assert.Contains("`;`", errors[1].Message);
        Assert.Equal(9, errors[1].Location.Line);

        Assert.Contains("Status", errors[2].Message);
        Assert.Equal(13, errors[2].Location.Line);
    }

    [Fact]
    public void TwoBrokenFieldsInOneShape_ProduceTwoDiagnostics()
    {
        var errors = ParseErrors("""
            module Test.Multi

            shape Order {
              Id String
              Total Decimal
            }
            """);

        Assert.Equal(2, errors.Count);
        Assert.Contains("`Id`", errors[0].Message);
        Assert.Contains("`Total`", errors[1].Message);
    }

    [Fact]
    public void TwoBrokenStatementsInOneFunction_ProduceTwoDiagnostics()
    {
        var errors = ParseErrors("""
            module Test.Multi

            pure Calc(x: Integer): Integer
            {
              let y = x + 1 let z = y * 2
              let w = z + 1 return w
            }
            """);

        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.Contains("`;`", e.Message));
        Assert.Equal(5, errors[0].Location.Line);
        Assert.Equal(6, errors[1].Location.Line);
    }

    [Fact]
    public void BrokenDeclaration_DoesNotHideValidOnesAfterIt()
    {
        // The shape is broken; the function and union after it must still be
        // parsed (they produce no diagnostics of their own).
        var errors = ParseErrors("""
            module Test.Multi

            shape Order {
              Id String
            }

            pure Add(a: Integer, b: Integer): Integer
            {
              return a + b;
            }

            union Status { Draft, Submitted }
            """);

        Assert.Single(errors);
        Assert.Equal(4, errors[0].Location.Line);
    }

    [Fact]
    public void CascadingErrors_AreSuppressed_NotReportedPerToken()
    {
        // A run of garbage must not produce one diagnostic per token.
        var (_, diagnostics) = TrulicParser.TryParse("""
            module Test.Cascade

            shape Order {
              !!! ??? %%%
            }
            """);

        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.InRange(errors.Count, 1, 3);
    }

    // A statement's own error must not make its inner `}` end the function, nor its unclosed `{` swallow the next one.
    [Theory]
    [InlineData("""
        module Test.R
        pure G(on: Boolean, k: Integer): Integer
        {
          let v = match k {
            1 => if (on) { 1 } else { 2 }
            _ => 3
          }
          let w = v return w
        }
        """,
        "5:10 `if` is a statement, so a conditional value is written `condition ? whenTrue : whenFalse`",
        "8:12 expected a line break or `;` after the `let` binding, found `return`")]
    [InlineData("""
        module Test.R
        shape Line { Qty: Integer }
        pure G(): Line
        {
          let l = Line { Qty: * 2 }
          let w = l return w
        }
        """,
        "5:23 expected an expression, found `*`",
        "6:12 expected a line break or `;` after the `let` binding, found `return`")]
    [InlineData("""
        module Test.R
        shape Line { Qty: Integer }
        pure F(): Integer
        {
          let l = Line { Qty: * 2
          return 1
        }

        pure G(): Integer
        {
          let a = 1 return a
        }
        """,
        "5:23 expected an expression, found `*`",
        "7:3 expected `}` to close the block, found `pure`",
        "11:12 expected a line break or `;` after the `let` binding, found `return`")]
    [InlineData("""
        module Test.R
        shape Line { Qty: Integer }
        pure F(on: Boolean): Integer
        {
          if (on) {
            let l = Line { Qty: * 2
            return 1
          }
          return 2
        }
        pure G(): Integer
        {
          let a = 1 return a
        }
        """,
        "6:25 expected an expression, found `*`",
        "10:3 expected `}` to close the block, found `pure`",
        "13:12 expected a line break or `;` after the `let` binding, found `return`")]
    [InlineData("""
        module Test.R
        pure F(): Integer
        {
          return 1

        pure G(): Integer
        {
          let a = 1 return a
        }
        """,
        "4:12 expected `}` to close the block, found `pure`",
        "8:12 expected a line break or `;` after the `let` binding, found `return`")]
    [InlineData("""
        module Test.R
        pure F(): Integer
        {
          let a = * 2

        private pure G(): Integer
        {
          let b = 1 return b
        }
        """,
        "4:11 expected an expression, found `*`",
        "4:15 expected `}` to close the block, found `private`",
        "8:12 expected a line break or `;` after the `let` binding, found `return`")]
    [InlineData("""
        module Test.R
        pure F(n: Integer): Integer
        {
          let shape = n + 1
          let b = shape * 2
          return b
        }
        """,
        "4:7 expected an identifier after `let` to name the binding, found `shape`",
        "5:11 expected an expression, found `shape`")]
    [InlineData("""
        module Test.R
        pure F(x: Integer): Integer
        {
          return x.
            private
          let a = * 2
        }
        """,
        "5:5 expected a member name after `.`, found `private`",
        "6:11 expected an expression, found `*`")]
    public void AStatementErrorInsideABrace_ResumesAtTheNextStatementOfItsBlock(string source, params string[] expected)
    {
        var errors = ParseErrors(source);

        Assert.Equal(expected, errors.Select(e => $"{e.Location.Line}:{e.Location.Column} {e.Message}"));
    }

    // =========================================================================
    // Diagnostic codes and locations
    // =========================================================================

    [Fact]
    public void DeclarationLevelError_UsesExpectedDeclarationCode()
    {
        var errors = ParseErrors("""
            module Test.Codes

            notakeyword Order {
              Id: String
            }
            """);

        Assert.Contains(errors, e => e.Code == DiagnosticCodes.ExpectedDeclaration);
    }

    [Fact]
    public void TokenLevelError_UsesUnexpectedTokenCode()
    {
        var errors = ParseErrors("""
            module Test.Codes

            shape Order {
              Id String
            }
            """);

        Assert.All(errors, e => Assert.Equal(DiagnosticCodes.UnexpectedToken, e.Code));
    }

    [Fact]
    public void AllErrors_HavePopulatedLocations()
    {
        var errors = ParseErrors("""
            module Test.Loc

            shape Order {
              Id String
            }

            union Status {
            }
            """);

        Assert.Equal(2, errors.Count);
        Assert.All(errors, e =>
        {
            Assert.True(e.Location.Line > 0, $"line missing on: {e.Message}");
            Assert.True(e.Location.Column > 0, $"column missing on: {e.Message}");
        });
    }

    // =========================================================================
    // Diagnostic enrichment: label, help, expected/found
    // =========================================================================

    [Fact]
    public void MissingStatementSeparator_CarriesLineBreakOrSemicolonHelp()
    {
        var errors = ParseErrors("""
            module Test.Help

            pure Add(a: Integer, b: Integer): Integer
            {
              let s = a + b return s
            }
            """);

        var error = Assert.Single(errors);
        Assert.Equal("put the next statement on its own line, or separate statements on one line with `;`", error.Help);
        Assert.Contains("`;`", error.Label);
    }

    [Fact]
    public void MissingColonInField_MessageNamesTheField()
    {
        var errors = ParseErrors("""
            module Test.Help

            shape Order {
              Id String
            }
            """);

        var error = Assert.Single(errors);
        Assert.Contains("`Id`", error.Message);
        Assert.NotNull(error.Help);
    }

    [Fact]
    public void IfWithoutParens_CarriesParenthesesHelp()
    {
        var errors = ParseErrors("""
            module Test.Help

            pure Max(a: Integer, b: Integer): Integer
            {
              if a > b {
                return a;
              } else {
                return b;
              }
            }
            """);

        AssertHelpContains(errors, "if (condition)");
    }

    [Fact]
    public void UnexpectedToken_CarriesStructuredExpectedAndFound()
    {
        var errors = ParseErrors("""
            module Test.Structured

            shape Order {
              Id String
            }
            """);

        var error = Assert.Single(errors);
        Assert.NotEmpty(error.Expected);
        Assert.Equal("String", error.Found);
    }

    [Fact]
    public void CheckInsideFunctionBody_GetsTargetedHelp()
    {
        var errors = ParseErrors("""
            module Test.Help

            error E { Bad(Reason: String) }

            pure Fn(a: Integer): Integer
              rejects E
            {
              check a > 0 rejects E.Bad("negative");
              return a;
            }
            """);

        AssertHelpContains(errors, "check");
    }

    [Fact]
    public void PureFunctionWithoutBody_HelpMentionsExtern()
    {
        var errors = ParseErrors("""
            module Test.Help

            pure Process(input: String): String
            """);

        var error = Assert.Single(errors);
        Assert.Contains("extern", error.Help, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyUnion_HelpShowsVariantSyntax()
    {
        var errors = ParseErrors("""
            module Test.Help

            union Status {
            }
            """);

        var error = Assert.Single(errors);
        Assert.Contains("Status", error.Message);
        Assert.NotNull(error.Help);
    }

    // =========================================================================
    // Keyword suggestions (Damerau-Levenshtein catalog)
    // =========================================================================

    [Fact]
    public void MisspelledShapeKeyword_SuggestsShape()
    {
        var errors = ParseErrors("""
            module Test.Suggest

            shap Order {
              Id: String
            }
            """);

        AssertHelpContains(errors, "did you mean `shape`?");
    }

    [Fact]
    public void MisspelledUnionKeyword_SuggestsUnion()
    {
        var errors = ParseErrors("""
            module Test.Suggest

            unoin Status { Draft }
            """);

        AssertHelpContains(errors, "did you mean `union`?");
    }

    [Fact]
    public void MisspelledModuleKeyword_SuggestsModule()
    {
        var errors = ParseErrors("modle Test.Orders");

        AssertHelpContains(errors, "did you mean `module`?");
    }

    [Fact]
    public void UnrelatedIdentifierAtDeclarationLevel_GetsNoMisleadingSuggestion()
    {
        var errors = ParseErrors("""
            module Test.Suggest

            zzzzqqqq Order {
              Id: String
            }
            """);

        AssertNoHelpContains(errors, "did you mean");
    }

    // =========================================================================
    // Suggestion catalog unit tests
    // =========================================================================

    [Theory]
    [InlineData("shap", "shape")]
    [InlineData("shpae", "shape")]      // transposition
    [InlineData("unoin", "union")]      // transposition
    [InlineData("entiti", "entity")]    // substitution
    [InlineData("PURE", "pure")]        // case-insensitive
    public void ClosestKeyword_FindsPlausibleTypos(string typo, string expected)
    {
        Assert.Equal(expected, Suggestions.ClosestKeyword(typo, Suggestions.DeclarationKeywords));
    }

    /// <summary>Two names at one distance give one answer, in any order of the candidates.</summary>
    [Fact]
    public void ClosestKeyword_DoesNotDependOnTheOrderOfTheCandidates() =>
        Assert.Equal(
            Suggestions.ClosestKeyword("Coat", ["Boat", "Goat"]),
            Suggestions.ClosestKeyword("Coat", ["Goat", "Boat"]));

    [Theory]
    [InlineData("zzzzz")]
    [InlineData("x")]
    [InlineData("")]
    public void ClosestKeyword_ReturnsNullForImplausibleWords(string word)
    {
        Assert.Null(Suggestions.ClosestKeyword(word, Suggestions.DeclarationKeywords));
    }

    [Theory]
    [InlineData("", "", 0)]
    [InlineData("abc", "abc", 0)]
    [InlineData("abc", "abd", 1)]   // substitution
    [InlineData("abc", "acb", 1)]   // transposition
    [InlineData("abc", "ab", 1)]    // deletion
    [InlineData("abc", "abcd", 1)]  // insertion
    [InlineData("kitten", "sitting", 3)]
    [InlineData("", "abc", 3)]
    public void DamerauLevenshtein_ComputesEditDistance(string a, string b, int expected)
    {
        Assert.Equal(expected, Suggestions.DamerauLevenshtein(a, b));
    }

    // =========================================================================
    // Recovery does not corrupt the surviving AST
    // =========================================================================

    [Fact]
    public void RecoveredParse_StillReturnsNullModule_PreservingTryParseContract()
    {
        // Even though recovery parses past errors internally, the public
        // contract stays: errors → null module.
        var (module, diagnostics) = TrulicParser.TryParse("""
            module Test.Contract

            shape Order {
              Id String
            }
            """);

        Assert.Null(module);
        Assert.NotEmpty(diagnostics);
    }

    [Fact]
    public void ValidFile_ProducesNoDiagnosticsAndNonNullModule()
    {
        var (module, diagnostics) = TrulicParser.TryParse("""
            module Test.Valid

            shape Order {
              Id: String
            }

            pure Add(a: Integer, b: Integer): Integer
            {
              return a + b
            }
            """);

        Assert.NotNull(module);
        Assert.Empty(diagnostics);
        Assert.Equal(2, module!.Declarations.Count);
    }
}
