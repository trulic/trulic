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
    public void Some_WithoutParentheses_Fails()
    {
        var errors = ParseErrors(WrapInFunction("  return Some 5;"));
        Assert.Contains(errors, e => e.Message.Contains("Some", StringComparison.Ordinal));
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
        Assert.Contains(errors, e =>
            e.Message.Contains("rounding mode", StringComparison.Ordinal)
            && e.Help is not null && e.Help.Contains("HalfUp", StringComparison.Ordinal));
    }

    [Fact]
    public void RoundedDivision_MissingTo_Fails()
    {
        var errors = ParseErrors(WrapInFunction("  return a / b rounded HalfUp 2;"));
        Assert.Contains(errors, e => e.Message.Contains("`to`", StringComparison.Ordinal));
    }

    [Fact]
    public void RoundedSuffix_OnNonDivision_IsConsumedAndDropped()
    {
        // Matches the previous parser: the suffix only rewrites divisions.
        var module = TrulicParser.Parse(WrapInFunction("  return a + b rounded HalfUp to 2;"));
        var fn = module.Declarations.OfType<FunctionDecl>().Single();
        var ret = Assert.IsType<ReturnStatement>(fn.Body!.Statements[0]);
        var bin = Assert.IsType<BinaryExpr>(ret.Value);
        Assert.Equal("+", bin.Operator);
    }

    [Fact]
    public void MemberAccess_DotFollowedByKeyword_Fails()
    {
        var errors = ParseErrors(WrapInFunction("  return a.return;"));
        Assert.Contains(errors, e => e.Message.Contains("member name", StringComparison.Ordinal));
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
        Assert.Contains(errors, e =>
            e.Message.Contains("comparison operator", StringComparison.Ordinal));
    }

    // -------------------------------------------------------------------------
    // With-blocks and field paths
    // -------------------------------------------------------------------------

    [Fact]
    public void WithBlock_FieldNameNotAName_Fails()
    {
        var errors = ParseErrors(WrapInFunction("  return a with { 5: 1 };"));
        Assert.Contains(errors, e => e.Message.Contains("field name", StringComparison.Ordinal));
    }

    [Fact]
    public void WithBlock_DottedPathTrailingDot_Fails()
    {
        var errors = ParseErrors(WrapInFunction("  return a with { X.5: 1 };"));
        Assert.Contains(errors, e =>
            e.Message.Contains("field name after `.`", StringComparison.Ordinal));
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
        Assert.Contains(errors, e =>
            e.Message.Contains("at least one row", StringComparison.Ordinal));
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
        Assert.Contains(errors, e =>
            e.Message.Contains("union", StringComparison.Ordinal)
            && e.Help is not null && e.Help.Contains("shapes, entities", StringComparison.Ordinal));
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
        Assert.Contains(errors, e => e.Message.Contains("function", StringComparison.Ordinal));
    }

    [Fact]
    public void DocComment_OnTagDeclaration_Fails()
    {
        var errors = ParseErrors("""
            module Test.Docs

            /// Personally identifiable information.
            tag PII
            """);
        Assert.Contains(errors, e =>
            e.Message.Contains("tag", StringComparison.Ordinal)
            && e.Help is not null);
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
        Assert.Contains(errors, e => e.Message.Contains("projection", StringComparison.Ordinal));
    }

    [Fact]
    public void SecondModuleHeader_FailsWithSingleModuleHelp()
    {
        var errors = ParseErrors("""
            module Test.First
            module Test.Second
            """);
        Assert.Contains(errors, e =>
            e.Help is not null && e.Help.Contains("one `module`", StringComparison.Ordinal));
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
        Assert.Contains(errors, e =>
            e.Message.Contains("`extern` after `public`", StringComparison.Ordinal));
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
        Assert.Contains(errors, e => e.Found == "Order");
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
        Assert.Contains(errors, e =>
            e.Message.Contains("verify expectation", StringComparison.Ordinal));
    }

    [Fact]
    public void FunctionVerify_IsValueWithoutTagged_Fails()
    {
        var errors = ParseErrors("""
            module Test.Verify

            pure Fn(a: Integer): Integer
              verify "missing tagged" {
                (1) is 1
              }
            {
              return a;
            }
            """);
        Assert.Contains(errors, e => e.Message.Contains("tagged", StringComparison.Ordinal));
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
        Assert.Contains(errors, e =>
            e.Help is not null && e.Help.Contains("verify \"description\"", StringComparison.Ordinal));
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
        Assert.Contains(errors, e =>
            e.Message.Contains("rejects", StringComparison.Ordinal)
            && e.Message.Contains("total", StringComparison.Ordinal));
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
        Assert.Contains(errors, e =>
            e.Message.Contains("`{` after `is`", StringComparison.Ordinal));
    }

    [Fact]
    public void Proof_FulfillsWithoutParen_Fails()
    {
        ParseErrors("""
            module Test.Proofs

            pure Identity(n: Integer): Integer
              proof "bad" fulfills "JIRA-1" forall (n) {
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
              conjecture "bad" forall (n)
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
        Assert.Contains(errors, e =>
            e.Help is not null && e.Help.Contains("transitions on", StringComparison.Ordinal));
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
        Assert.Contains(errors, e =>
            e.Help is not null && e.Help.Contains("using [", StringComparison.Ordinal));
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
        Assert.Contains(errors, e =>
            e.Message.Contains("handles", StringComparison.Ordinal));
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
        Assert.Contains(errors, e =>
            e.Help is not null && e.Help.Contains("init {", StringComparison.Ordinal));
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
        Assert.Contains(errors, e =>
            e.Message.Contains("binding", StringComparison.Ordinal));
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
        Assert.Contains(errors, e =>
            e.Help is not null && e.Help.Contains("blocks [", StringComparison.Ordinal));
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
        Assert.Contains(errors, e =>
            e.Message.Contains("end of file", StringComparison.Ordinal));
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
        Assert.Contains(errors, e =>
            e.Message.Contains("doc comment", StringComparison.Ordinal));
    }
}
