using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// Error-path tests for every explicit error production in the recursive-descent
/// parser (#263): each invalid construct must produce a located, construct-aware
/// diagnostic — never an unhandled exception or a silent mis-parse.
/// </summary>
public class ParserErrorPathTests
{
    private static List<Diagnostic> ParseErrors(string source)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);
        Assert.Null(module);
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.NotEmpty(errors);
        Assert.All(errors, e =>
        {
            Assert.True(e.Location.Line > 0, $"missing line on: {e.Message}");
            Assert.True(e.Location.Column > 0, $"missing column on: {e.Message}");
        });
        return errors;
    }

    /// <summary>
    /// Asserts that some reported error's message contains all given fragments.
    /// Branch-free on purpose: joining messages avoids compound lambda
    /// predicates whose short-circuit branches never execute in passing runs.
    /// </summary>
    private static void AssertMessageContains(IEnumerable<Diagnostic> errors, params string[] fragments)
    {
        var allMessages = string.Join("\n---\n", errors.Select(e => e.Message));
        foreach (var fragment in fragments)
            Assert.Contains(fragment, allMessages, StringComparison.Ordinal);
    }

    /// <summary>Asserts that some reported error's help text contains all given fragments.</summary>
    private static void AssertHelpContains(IEnumerable<Diagnostic> errors, params string[] fragments)
    {
        // string.Join treats null elements as empty strings, so no ?? needed.
        var allHelp = string.Join("\n---\n", errors.Select(e => e.Help));
        foreach (var fragment in fragments)
            Assert.Contains(fragment, allHelp, StringComparison.Ordinal);
    }

    private static string WrapInFunction(string statements) => $$"""
        module Test.ErrorPath

        pure Fn(a: Integer, b: Integer): Integer
        {
        {{statements}}
        }
        """;

    // =========================================================================
    // Expression error productions
    // =========================================================================

    [Fact]
    public void MalformedMatch_DoesNotCascadeToDeclarationError()
    {
        // A `match` arm missing its `=>` must report exactly the arrow error at
        // its site — the leftover `};` must not resurface as a misleading
        // top-level TRULIC1004 "expected a declaration" (#390).
        var errors = ParseErrors("""
            module Test.Exprs

            pure Fn(x: String): Integer
            {
              return match x {
                "a" 1
              };
            }
            """);
        Assert.Contains(errors, e => e.Code == DiagnosticCodes.UnexpectedToken);
        Assert.DoesNotContain(errors, e => e.Code == DiagnosticCodes.ExpectedDeclaration);
    }

    [Fact]
    public void ExpectedDeclarationError_LabelIsModuleLevel()
    {
        // A genuine stray-block declaration error keeps its label, now scoped to
        // "module-level" so it reads correctly at top level (#390).
        var errors = ParseErrors("""
            module Test.Funcs

            extern Process(input: String): String
            {
              return input;
            }
            """);
        var decl = Assert.Single(errors, e => e.Code == DiagnosticCodes.ExpectedDeclaration);
        Assert.Contains("module-level declaration", decl.Label);
    }

    [Fact]
    public void LoneStrayCloser_WithNoPriorError_ReportsDeclarationError()
    {
        // A stray closer at module level with nothing else wrong is not cascade
        // debris — it is genuinely invalid syntax and must report TRULIC1004
        // rather than be swallowed silently (#390 follow-up).
        var errors = ParseErrors("""
            module Test.Stray

            }

            shape S { Id: String }
            """);
        var decl = Assert.Single(errors, e => e.Code == DiagnosticCodes.ExpectedDeclaration);
        Assert.Contains("module-level declaration", decl.Label);
    }

    [Fact]
    public void StrayClosers_AfterPriorError_DoNotCascade()
    {
        // Once an error has been reported, later closers are treated as recovery
        // debris and skipped silently — exactly one declaration error, not one
        // per closer (#390).
        var errors = ParseErrors("""
            module Test.Stray

            } } ;

            shape S { Id: String }
            """);
        Assert.Single(errors, e => e.Code == DiagnosticCodes.ExpectedDeclaration);
    }

    [Fact]
    public void Some_WithoutParentheses_Fails()
    {
        var errors = ParseErrors(WrapInFunction("  return Some 5;"));
        AssertMessageContains(errors, "Some");
    }

    [Fact]
    public void Some_Unclosed_Fails()
    {
        ParseErrors(WrapInFunction("  return Some(5;"));
    }

    [Fact]
    public void RoundedDivision_InvalidMode_FailsWithModeListHelp()
    {
        var errors = ParseErrors(WrapInFunction("  return a / b rounded Nearest to 2;"));
        AssertMessageContains(errors, "rounding mode");
        AssertHelpContains(errors, "HalfUp");
    }

    [Fact]
    public void RoundedDivision_MissingTo_Fails()
    {
        var errors = ParseErrors(WrapInFunction("  return a / b rounded HalfUp 2;"));
        AssertMessageContains(errors, "`to`");
    }

    [Fact]
    public void RoundedDivision_PlacesOverflowsInt32_FailsWithRangeDiagnostic()
    {
        // int.Parse would crash with OverflowException here; the parser must
        // report a located diagnostic instead.
        var errors = ParseErrors(WrapInFunction("  return a / b rounded HalfUp to 99999999999999;"));
        AssertMessageContains(errors, "decimal places", "`99999999999999`");
        AssertHelpContains(errors, "28");
    }

    [Fact]
    public void RoundedDivision_PlacesAboveDecimalScale_Fails()
    {
        var errors = ParseErrors(WrapInFunction("  return a / b rounded HalfUp to 29;"));
        AssertMessageContains(errors, "between 0 and 28", "`29`");
    }

    [Fact]
    public void RoundedDivision_PlacesAtDecimalScaleLimit_Parses()
    {
        var module = TrulicParser.Parse(WrapInFunction("  return a / b rounded HalfUp to 28;"));
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var ret = Assert.IsType<ReturnStatement>(fn.Body!.Statements[0]);
        var rounded = Assert.IsType<RoundedExpr>(ret.Value);
        Assert.IsType<BinaryExpr>(rounded.Operand);
        Assert.Equal(28, rounded.DecimalPlaces);
    }

    [Fact]
    public void RoundedDivision_ByIncrement_ParsesIncrementLiteral()
    {
        var module = TrulicParser.Parse(WrapInFunction("  return a / b rounded HalfUp by 0.05;"));
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var ret = Assert.IsType<ReturnStatement>(fn.Body!.Statements[0]);
        var rounded = Assert.IsType<RoundedExpr>(ret.Value);
        var increment = Assert.IsType<LiteralExpr>(rounded.Increment);
        Assert.Equal(LiteralKind.Decimal, increment.Kind);
        Assert.Equal("0.05", increment.RawValue);
    }

    [Fact]
    public void RoundedDivision_ByMissingIncrement_Fails()
    {
        var errors = ParseErrors(WrapInFunction("  return a / b rounded HalfUp by;"));
        AssertMessageContains(errors, "positive number");
        AssertHelpContains(errors, "0.05");
    }

    [Fact]
    public void RoundedDivision_ByNonNumericIncrement_Fails()
    {
        var errors = ParseErrors(WrapInFunction("  return a / b rounded HalfUp by x;"));
        AssertMessageContains(errors, "positive number");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("0.00")]
    public void RoundedDivision_ByNonPositiveIncrement_Fails(string increment)
    {
        var errors = ParseErrors(WrapInFunction($"  return a / b rounded HalfUp by {increment};"));
        AssertMessageContains(errors, "increment must be positive", $"`{increment}`");
    }

    [Fact]
    public void RoundedSuffix_OnAProduct_RoundsTheProduct()
    {
        var module = TrulicParser.Parse(WrapInFunction("  return total * rate rounded HalfUp to 2;"));
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var ret = Assert.IsType<ReturnStatement>(fn.Body!.Statements[0]);
        var rounded = Assert.IsType<RoundedExpr>(ret.Value);
        Assert.Equal("*", Assert.IsType<BinaryExpr>(rounded.Operand).Operator);
    }

    [Fact]
    public void RoundedSuffix_OnAName_RoundsTheName()
    {
        var module = TrulicParser.Parse(WrapInFunction("  return chosen rounded HalfEven to 2;"));
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var ret = Assert.IsType<ReturnStatement>(fn.Body!.Statements[0]);
        var rounded = Assert.IsType<RoundedExpr>(ret.Value);
        Assert.Equal("chosen", Assert.IsType<IdentifierExpr>(rounded.Operand).Name);
        Assert.Equal("HalfEven", rounded.RoundingMode);
        Assert.Equal(2, rounded.DecimalPlaces);
    }

    [Theory]
    [InlineData("subtotal + tax rounded HalfUp to 2", "+",
        "write `(subtotal + tax) rounded HalfUp to 2` to round the sum, or `subtotal + (tax rounded HalfUp to 2)` to round one term")]
    [InlineData("subtotal - tax rounded HalfUp by 0.05", "-",
        "write `(subtotal - tax) rounded HalfUp by 0.05` to round the difference, or `subtotal - (tax rounded HalfUp by 0.05)` to round one term")]
    [InlineData("fee + a / b rounded Floor to 0", "+",
        "write `(fee + a / b) rounded Floor to 0` to round the sum, or `fee + (a / b rounded Floor to 0)` to round one term")]
    [InlineData("tax rounded HalfUp to 2 + subtotal", "+",
        "write `(tax rounded HalfUp to 2) + …`")]
    public void RoundedTerm_BesideAnAdditiveOperator_IsAmbiguous(string expression, string op, string help)
    {
        var source = WrapInFunction($"  return {expression};");
        var errors = ParseErrors(source);
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.AmbiguousRoundedOperand, error.Code);
        Assert.Equal(
            $"a `rounded` term cannot be an operand of `{op}`; parenthesise the part you round",
            error.Message);
        Assert.Equal(help, error.Help);
        // The caret sits on the `rounded` keyword.
        Assert.Equal(source.Split('\n')[error.Location.Line - 1].IndexOf("rounded", System.StringComparison.Ordinal) + 1,
            error.Location.Column);
    }

    [Theory]
    [InlineData("(subtotal + tax) rounded HalfUp to 2")]
    [InlineData("subtotal + (tax rounded HalfUp to 2)")]
    [InlineData("(tax rounded HalfUp to 2) + subtotal")]
    [InlineData("subtotal < tax rounded HalfUp to 2")]
    [InlineData("-tax rounded HalfUp to 2")]
    public void RoundedTerm_Parenthesised_OrBesideAComparison_Parses(string expression)
    {
        var (module, diagnostics) = TrulicParser.TryParse(WrapInFunction($"  return {expression};"));
        Assert.NotNull(module);
        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("chosen / 1 rounded HalfEven to 2", "chosen")]
    [InlineData("chosen / 1.0 rounded HalfEven to 2", "chosen")]
    [InlineData("chosen / 1.00 rounded HalfUp by 0.05", "chosen")]
    [InlineData("share * 100.0 / 1.0 rounded HalfEven to 1", "share * 100.0")]
    [InlineData("(n / 1) rounded Floor to 0", "n")]
    public void RoundedDivision_ByALiteralOne_IsRefused(string expression, string operand)
    {
        var errors = ParseErrors(WrapInFunction($"  return {expression};"));
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.RoundedDivisionByOne, error.Code);
        Assert.Equal("dividing by 1 changes nothing; round the value directly", error.Message);
        Assert.Equal($"write `{operand} rounded …`", error.Help);
    }

    [Theory]
    [InlineData("chosen / 2 rounded HalfEven to 2")]
    [InlineData("chosen / 0.1 rounded HalfEven to 2")]
    [InlineData("chosen / 10 rounded HalfEven to 2")]
    [InlineData("chosen / 1")]
    public void RoundedDivision_ByAnythingButOne_Parses(string expression)
    {
        var (module, diagnostics) = TrulicParser.TryParse(WrapInFunction($"  return {expression};"));
        Assert.NotNull(module);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void GenericArgsWithoutConstructor_ParseAsComparison_ThenFailOnMissingOperand()
    {
        // Generic type arguments in expression position are recognized only in
        // front of a constructor block (#512). Without a following `{`,
        // `Threshold<Max>` is the comparison `Threshold < Max > …`, so `>` is
        // left needing a right-hand operand where `;` appears.
        var errors = ParseErrors(WrapInFunction("  let x = Threshold<Max>;"));
        AssertMessageContains(errors, "expression");
    }

    [Fact]
    public void GenericArgsBeforeCall_ParseAsComparison_ThenFail()
    {
        // `Threshold<Max>()` is not a generic call (generic args are
        // constructor-only); it reads as `Threshold < Max > ()`, whose empty
        // parentheses have no expression (#512).
        var errors = ParseErrors(WrapInFunction("  let x = Threshold<Max>();"));
        AssertMessageContains(errors, "expression");
    }

    [Fact]
    public void DuplicateRejectsClause_Fails()
    {
        var errors = ParseErrors("""
            module Test.DuplicateClauses

            pure Fn(a: Integer, b: Integer): Integer
              rejects FirstError
              rejects SecondError
            {
              return a;
            }
            """);
        AssertMessageContains(errors, "duplicate", "`rejects`");
    }

    [Fact]
    public void DuplicateUsingClause_Fails()
    {
        var errors = ParseErrors("""
            module Test.DuplicateClauses

            contextual Fn(a: Integer, b: Integer): Integer
              using [Moment]
              using [CauseId]
            {
              return a;
            }
            """);
        AssertMessageContains(errors, "duplicate", "`using`");
    }

    [Fact]
    public void DuplicateUsingClause_WithEmptyFirstClause_Fails()
    {
        // An empty first `using []` still marks the clause as seen, so a second
        // clause is a duplicate rather than a silent overwrite.
        var errors = ParseErrors("""
            module Test.DuplicateClauses

            contextual Fn(a: Integer, b: Integer): Integer
              using []
              using [CauseId]
            {
              return a;
            }
            """);
        AssertMessageContains(errors, "duplicate", "`using`");
    }

    [Fact]
    public void DuplicateFulfillsClause_Fails()
    {
        var errors = ParseErrors("""
            module Test.DuplicateClauses

            pure Fn(a: Integer, b: Integer): Integer
              fulfills("SPEC-1")
              fulfills("SPEC-2")
            {
              return a;
            }
            """);
        AssertMessageContains(errors, "duplicate", "`fulfills`");
    }

    [Fact]
    public void DuplicateExternBecauseClause_Fails()
    {
        var errors = ParseErrors("""
            extern module Test.Externs impl "Test.impl.cs"

            public extern Hash(data: Bytes): Bytes
              because "first"
              because "second"
            """);
        var error = Assert.Single(errors);
        Assert.Equal("duplicate `because` clause in function signature", error.Message);
        Assert.Equal((5, 3), (error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void ExternBecause_WithoutAString_Fails()
    {
        var errors = ParseErrors("""
            extern module Test.Externs impl "Test.impl.cs"

            public extern Hash(data: Bytes): Bytes because deterministic
            """);
        AssertMessageContains(errors, "after `because` to state what the domain relies on in the host implementation");
    }

    [Fact]
    public void MemberAccess_DotFollowedByKeyword_Fails()
    {
        var errors = ParseErrors(WrapInFunction("  return a.return;"));
        AssertMessageContains(errors, "member name");
    }

    // -------------------------------------------------------------------------
    // Comparison patterns: every primary-atom form
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("(>= \"high\") => 1")]
    [InlineData("(>= true) => 1")]
    [InlineData("(>= 0x1F) => 1")]
    [InlineData("(> (1 + 2)) => 1")]
    [InlineData("(<= limit) => 1")]
    [InlineData("(< Money.Max) => 1")]
    [InlineData("(>= 1.5) => 1")]
    public void ComparisonPattern_AcceptsPrimaryAtoms(string row)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Patterns

            pure Fn(x: Decimal): Integer
            {
              return table (x) {
                {{row}}
                (_) => 0
              };
            }
            """);
        Assert.NotNull(module);
    }

    [Fact]
    public void ComparisonPattern_CompoundExpressionOperand_Fails()
    {
        // match / table / if are not primary atoms — invalid after a comparison operator.
        var errors = ParseErrors(WrapInFunction("  return table (a) {\n    (>= match b { _ => 1 }) => 1\n  };"));
        AssertMessageContains(errors, "comparison operator");
    }

    // -------------------------------------------------------------------------
    // With-blocks and field paths
    // -------------------------------------------------------------------------

    [Fact]
    public void WithBlock_FieldNameNotAName_Fails()
    {
        var errors = ParseErrors(WrapInFunction("  return a with { 5: 1 };"));
        AssertMessageContains(errors, "field name");
    }

    [Fact]
    public void WithBlock_DottedPathTrailingDot_Fails()
    {
        var errors = ParseErrors(WrapInFunction("  return a with { X.5: 1 };"));
        AssertMessageContains(errors, "field name after `.`");
    }

    [Fact]
    public void WithBlock_IndexedSegmentUnclosed_Fails()
    {
        ParseErrors(WrapInFunction("  return a with { Items[0: 5 };"));
    }

    [Fact]
    public void WithBlock_IndexedDottedSegment_Parses()
    {
        var module = TrulicParser.Parse(WrapInFunction("  return a with { Items[0].Qty: 5 };"));
        Assert.NotNull(module);
    }

    // -------------------------------------------------------------------------
    // Constructors
    // -------------------------------------------------------------------------

    [Fact]
    public void Constructor_Empty_Parses()
    {
        var module = TrulicParser.Parse(WrapInFunction("  return Empty { };"));
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var ret = Assert.IsType<ReturnStatement>(fn.Body!.Statements[0]);
        var ctor = Assert.IsType<ConstructExpr>(ret.Value);
        Assert.Empty(ctor.Assignments);
    }

    [Fact]
    public void Constructor_DottedFieldPath_Parses()
    {
        var module = TrulicParser.Parse(WrapInFunction("  return Order { Audit.UpdatedAt: now };"));
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var ret = Assert.IsType<ReturnStatement>(fn.Body!.Statements[0]);
        var ctor = Assert.IsType<ConstructExpr>(ret.Value);
        Assert.Equal(new[] { "Audit", "UpdatedAt" }, ctor.Assignments[0].Path);
    }

    // -------------------------------------------------------------------------
    // Lists and tables
    // -------------------------------------------------------------------------

    [Fact]
    public void ListLiteral_NewlineBeforeClosingBracket_Fails()
    {
        // Matches the previous parser: list elements and `]` must not be
        // separated by a bare newline.
        ParseErrors(WrapInFunction("  return [1\n];"));
    }

    [Fact]
    public void Table_Empty_FailsWithRowHelp()
    {
        var errors = ParseErrors(WrapInFunction("  return table (a) { };"));
        AssertMessageContains(errors, "at least one row");
    }

    [Fact]
    public void Table_UppercaseInputColumn_Fails()
    {
        // Table inputs are lowercase identifiers (function parameters).
        ParseErrors(WrapInFunction("  return table (A) {\n    (_) => 1\n  };"));
    }

    [Fact]
    public void Table_SecondInputMissing_Fails()
    {
        ParseErrors(WrapInFunction("  return table (a, ) {\n    (_, _) => 1\n  };"));
    }

    // =========================================================================
    // Declaration error productions
    // =========================================================================

    [Fact]
    public void TagApplication_OnUnion_Fails()
    {
        var errors = ParseErrors("""
            module Test.Tags

            @Sensitive
            union Status { Draft }
            """);
        AssertMessageContains(errors, "union");
        AssertHelpContains(errors, "shapes, entities");
    }

    [Fact]
    public void TagApplication_OnFunction_Fails()
    {
        var errors = ParseErrors("""
            module Test.Tags

            @Sensitive
            pure Fn(a: Integer): Integer
            {
              return a;
            }
            """);
        AssertMessageContains(errors, "function");
    }

    [Fact]
    public void DocComment_OnTagDeclaration_Fails()
    {
        var errors = ParseErrors("""
            module Test.Docs

            /// Personally identifiable information.
            tag PII
            """);
        AssertMessageContains(errors, "tag");
        AssertHelpContains(errors, "comment");
    }

    [Fact]
    public void DocComment_OnProjectionDeclaration_Fails()
    {
        var errors = ParseErrors("""
            module Test.Docs

            union Evt { Happened }

            /// Counts events.
            projection Dashboard handles Evt {
              init { Count: 0 }
            }
            """);
        AssertMessageContains(errors, "projection");
    }

    [Fact]
    public void SecondModuleHeader_FailsWithSingleModuleHelp()
    {
        var errors = ParseErrors("""
            module Test.First
            module Test.Second
            """);
        AssertHelpContains(errors, "one `module`");
    }

    [Fact]
    public void PublicWithoutExtern_FailsWithAdrHelp()
    {
        var errors = ParseErrors("""
            module Test.Public

            public pure Fn(a: Integer): Integer
            {
              return a;
            }
            """);
        AssertMessageContains(errors, "`extern` after `public`");
    }

    [Fact]
    public void ImportAlias_LowercaseName_Fails()
    {
        ParseErrors("""
            module Test.Imports

            import Examples.Shared as shared
            """);
    }

    [Fact]
    public void ShapeName_StringLiteral_Fails()
    {
        var errors = ParseErrors("""
            module Test.Names

            shape "Order" {
              Id: String
            }
            """);
        // The found-token description quotes the string.
        Assert.Contains("Order", string.Join("\n", errors.Select(e => e.Found)), StringComparison.Ordinal);
    }

    [Fact]
    public void FieldsSeparatedByNewlineThenComma_Parses()
    {
        // The member separator accepts a comma on the following line.
        var module = TrulicParser.Parse("""
            module Test.Sep

            shape Point {
              X: Integer
              , Y: Integer
            }
            """);
        var shape = module.Declarations.OfType<ShapeDecl>().Single();
        Assert.Equal(2, shape.Fields.Count);
    }

    // =========================================================================
    // Verify / proof error productions
    // =========================================================================

    [Fact]
    public void FunctionVerify_MissingExpectation_Fails()
    {
        var errors = ParseErrors("""
            module Test.Verify

            pure Fn(a: Integer): Integer
              verify "no expectation" {
                (1)
              }
            {
              return a;
            }
            """);
        AssertMessageContains(errors, "verify expectation");
    }

    [Fact]
    public void FunctionVerify_TagClauseOnComparison_FailsWithTagDiagnostic()
    {
        // Tag clauses attach only to equality expectations (`is` / `==`), never
        // to a comparison — reported as TRULIC1005 rather than derailing the
        // verify block's terminator.
        var errors = ParseErrors("""
            module Test.Verify

            pure Fn(a: Integer): Integer
              verify "tagged comparison" {
                (1) > 0 tagged [@PII]
              }
            {
              return a;
            }
            """);
        Assert.Contains(errors, e => e.Code == DiagnosticCodes.TagOnComparisonExpectation);
        AssertMessageContains(errors, "tag clauses are only valid on equality");
    }

    [Fact]
    public void FunctionVerify_TagClauseOnIsNot_FailsWithTagDiagnostic()
    {
        var errors = ParseErrors("""
            module Test.Verify

            union Status { Draft, Active }

            pure Fn(a: Status): Status
              verify "tagged is not" {
                (Status.Draft) is not Active tagged [@PII]
              }
            {
              return a;
            }
            """);
        Assert.Contains(errors, e => e.Code == DiagnosticCodes.TagOnComparisonExpectation);
    }

    [Fact]
    public void FunctionVerify_MissingName_Fails()
    {
        var errors = ParseErrors("""
            module Test.Verify

            pure Fn(a: Integer): Integer
              verify {
                (1) == 1
              }
            {
              return a;
            }
            """);
        AssertHelpContains(errors, "verify \"description\"");
    }

    [Fact]
    public void ProjectionVerify_RejectsExpectation_FailsWithTotalFoldHelp()
    {
        // The projection itself is well-formed; only the expectation form is
        // invalid, so the error specifically names the unsupported `rejects`.
        var errors = ParseErrors("""
            module Test.Projections

            union OrderEvent { Submitted }
            error E { Bad }

            projection Dashboard handles OrderEvent {
              init { Count: 0 }
              when Submitted(evt) {
                return state with { Count: state.Count + 1 };
              }
              verify "rejects unsupported" {
                [ OrderEvent.Submitted ] rejects E.Bad
              }
            }
            """);
        AssertMessageContains(errors, "rejects", "total");
    }

    [Fact]
    public void ProjectionVerify_ComparisonOperatorExpectation_FailsWithFunctionVerifiesMessage()
    {
        // A leading comparison operator (`>`) carries an implicit LHS and is only
        // valid in function verifies. The projection/transition sets must report
        // that explicitly (mirroring the `is not` branch) rather than falling
        // through to the generic "expected a verify expectation" error.
        var errors = ParseErrors("""
            module Test.Projections

            union OrderEvent { Submitted }

            projection Dashboard handles OrderEvent {
              init { Count: 0 }
              when Submitted(evt) {
                return state with { Count: state.Count + 1 };
              }
              verify "comparison unsupported" {
                [ OrderEvent.Submitted ] > 0
              }
            }
            """);
        AssertMessageContains(errors, "comparison expectations", "function verifies");
    }

    [Fact]
    public void TransitionVerify_TaggedValueExpectation_FailsWithStructuralPatternMessage()
    {
        // Transition verifies support `is { ... }` but not `is value tagged [...]`.
        var errors = ParseErrors("""
            module Test.Transitions

            union Status { Draft, Active }

            shape Order {
              Status: Status
              transitions on Status {
                Activate() { Draft => Active }
                verify "tagged unsupported" {
                  Activate(Order.Pending) is Order.Pending tagged [@PII]
                }
              }
            }
            """);
        AssertMessageContains(errors, "tagged-value expectations", "function verifies");
    }

    [Theory]
    [InlineData("verify \"bad\" fulfills \"JIRA-1\" {", "after `fulfills`")]
    [InlineData("verify \"bad\" fulfills( {", "for the tracker reference")]
    [InlineData("verify \"bad\" fulfills(\"JIRA-1\") fulfills(\"JIRA-2\") {", "to open the verify block")]
    public void VerifyHeader_MalformedFulfillsClause_Fails(string header, string message)
    {
        var errors = ParseErrors($$"""
            module Test.VerifyFulfills

            pure Identity(n: Integer): Integer
              {{header}}
                (n) == n
              }
            { return n; }
            """);
        AssertMessageContains(errors, message);
    }

    [Fact]
    public void Proof_FulfillsWithoutParen_Fails()
    {
        ParseErrors("""
            module Test.Proofs

            pure Identity(n: Integer): Integer
              verify "bad" fulfills "JIRA-1" forall (n) {
                (n) == n
              }
            { return n; }
            """);
    }

    [Fact]
    public void Conjecture_WhereWithoutCondition_Fails()
    {
        ParseErrors("""
            module Test.Conjectures

            pure Identity(n: Integer): Integer
              verify "bad" forall (n)
                where {
                (n) == n
              }
            { return n; }
            """);
    }

    // =========================================================================
    // Transitions error productions
    // =========================================================================

    [Fact]
    public void Transitions_MissingOn_FailsWithSyntaxHelp()
    {
        var errors = ParseErrors("""
            module Test.Transitions

            union Status { Draft, Active }

            shape Order {
              Status: Status
              transitions Status {
                Activate() { Draft => Active }
              }
            }
            """);
        AssertHelpContains(errors, "transitions on");
    }

    [Fact]
    public void Transitions_BracketedSourceUnclosed_Fails()
    {
        ParseErrors("""
            module Test.Transitions

            union Status { Draft, Active }

            shape Order {
              Status: Status
              transitions on Status {
                Activate() { [Draft, Active => Active }
              }
            }
            """);
    }

    [Fact]
    public void Transitions_UsingWithoutBrackets_Fails()
    {
        var errors = ParseErrors("""
            module Test.Transitions

            union Status { Draft, Active }

            shape Order {
              Status: Status
              transitions on Status {
                using Moment
                Activate() { Draft => Active }
              }
            }
            """);
        AssertHelpContains(errors, "using [");
    }

    // =========================================================================
    // Projection error productions
    // =========================================================================

    [Fact]
    public void Projection_MissingHandles_Fails()
    {
        var errors = ParseErrors("""
            module Test.Projections

            union Evt { Happened }

            projection Dashboard {
              init { Count: 0 }
            }
            """);
        AssertMessageContains(errors, "handles");
    }

    [Fact]
    public void Projection_MissingInit_FailsWithInitHelp()
    {
        var errors = ParseErrors("""
            module Test.Projections

            union Evt { Happened }

            projection Dashboard handles Evt {
              when Happened(evt) { return state; }
            }
            """);
        AssertHelpContains(errors, "init {");
    }

    [Fact]
    public void Projection_WhenBindingUppercase_Fails()
    {
        var errors = ParseErrors("""
            module Test.Projections

            union Evt { Happened }

            projection Dashboard handles Evt {
              init { Count: 0 }
              when Happened(Evt) { return state; }
            }
            """);
        AssertMessageContains(errors, "binding");
    }

    // =========================================================================
    // Tag declaration error productions
    // =========================================================================

    [Fact]
    public void TagDecl_BlocksWithoutBracket_Fails()
    {
        var errors = ParseErrors("""
            module Test.Tags

            tag PII propagates blocks Export
            """);
        AssertHelpContains(errors, "blocks [");
    }

    // =========================================================================
    // Single-construct facade entry points: lexer failures surface as ParseException
    // =========================================================================

    [Fact]
    public void ParseExpression_UnterminatedString_ThrowsParseException()
    {
        var ex = Assert.Throws<ParseException>(() => TrulicParser.ParseExpression("\"abc"));
        Assert.Contains("Unterminated", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseStatement_IfStatement_Parses()
    {
        var stmt = TrulicParser.ParseStatement("if (x > 0) { return x; }");
        Assert.IsType<IfStatement>(stmt);
    }

    [Fact]
    public void ParseTypeRef_Invalid_ThrowsWithUppercaseHelp()
    {
        var ex = Assert.Throws<ParseException>(() => TrulicParser.ParseTypeRef("lowercase"));
        Assert.Contains("type", ex.Message, StringComparison.Ordinal);
    }

    // =========================================================================
    // Token descriptions in messages: found-token rendering forms
    // =========================================================================

    [Fact]
    public void ErrorAtEndOfFile_SaysEndOfFile()
    {
        var errors = ParseErrors("module Test.Eof\npure Fn(a: Integer): Integer");
        AssertMessageContains(errors, "end of file");
    }

    [Fact]
    public void ErrorAtDocComment_DescribesDocComment()
    {
        // A stray doc comment where a field type is expected.
        var errors = ParseErrors("""
            module Test.Docs

            shape Order {
              Id: /// not a type
            }
            """);
        AssertMessageContains(errors, "doc comment");
    }
}
