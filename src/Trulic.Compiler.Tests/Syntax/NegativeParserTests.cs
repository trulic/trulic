using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Syntax;

public class NegativeParserTests
{
    [Theory]
    [InlineData("pure Cost(): Integer { return (1 [#1]) + 2 }")]
    [InlineData("pure Cost(): Integer { return 1 [#1] [#2] }")]
    [InlineData("const Cost: Integer = 1 [#1, Policy]")]
    [InlineData("const Cost: Integer = 1 [#0]")]
    [InlineData("[#1]: \"Question?\" { alternative \"Other\" }")]
    [InlineData("[#Policy.Rate]: \"Question?\"")]
    [InlineData("[#1]: \"Question?\" { reference [#Other.1] }")]
    public void InvalidDecisionSyntax(string declaration)
    {
        var (module, diagnostics) = TrulicParser.TryParse("module Fees\n" + declaration);
        Assert.Null(module);
        Assert.Equal(("TRULIC1001", 2), (diagnostics[0].Code, diagnostics[0].Location.Line));
    }

    [Theory]
    [InlineData("Go(Open) is { A and B }", "Use `&&` in place of `and`.")]
    [InlineData("then Go == Open", "Start a history with a command or a list of facts.")]
    [InlineData("and Check() == true", "Start a history with a command or a list of facts.")]
    [InlineData("Go(Open) == Open\n      and IsOpen == true", "expected `(` after the query name, found `==`", 8,
        "the query receives the state first, as in `and IsOpen() == true`")]
    public void HistoryKeywordsGiveContextualAdvice(string row, string message, int line = 7, string? help = null)
    {
        var (_, diagnostics) = TrulicParser.TryParse($$"""
            module Test
            union Door {
              Open
              transitions {
                Go: Open => Open
                verify "test" {
                  {{row}}
                }
              }
            }
            """);
        var error = Assert.Single(diagnostics);
        Assert.Equal(("TRULIC1001", message, line, help), (error.Code, error.Message, error.Location.Line, error.Help));
    }

    [Theory]
    [InlineData(" ", 8, 72)]
    [InlineData("\n    ", 9, 5)]
    public void TransitionRejectsASecondUpdateAfterACheck(string separator, int line, int column)
    {
        var (_, diagnostics) = TrulicParser.TryParse($$"""
            module Test.Clause
            error E { Bad }
            union Light { Off, On }
            shape Lamp {
              Total: Integer
              State: Light
              transitions on State {
                Go(x: Integer): Off => with { Total: 1 } check x > 0 rejects E.Bad{{separator}}with { Total: Total + x }
              }
            }
            """);
        Assert.Equal(new Diagnostic("TRULIC1001", "Put all field updates in the `with` clause after `=>`.",
            DiagnosticSeverity.Error, new SourceLocation(line, column))
        {
            Length = 4, Found = "with",
        }, Assert.Single(diagnostics));
    }

    [Theory]
    [InlineData("x = x + 1", 3, "=", "A binding cannot change. Use `let` to bind a new name.")]
    [InlineData("if (a = b) { return a }", 7, "=", "Use `==` for equality in an `if` condition.")]
    [InlineData("return a and b", 10, "and", "Use `&&` in place of `and`.")]
    [InlineData("return a or b", 10, "or", "Use `||` in place of `or`.")]
    [InlineData("if (a and b) { return a }", 7, "and", "Use `&&` in place of `and`.")]
    public void ForeignSpellingSuggestsTheTrulicForm(string input, int column, string found, string message)
    {
        var (_, diagnostics) = TrulicParser.TryParse(
            "module Test.Bad\npure F(x: Integer, a: Boolean, b: Boolean): Boolean {\n" + input + "\n}");
        Assert.Equal(new Diagnostic("TRULIC1001", message, DiagnosticSeverity.Error, new SourceLocation(3, column))
        {
            Length = found.Length, Found = found,
        }, Assert.Single(diagnostics));
    }

    [Fact]
    public void ForeignSpellingSuggestsSeparateLinesForUnionCases()
    {
        var (_, diagnostics) = TrulicParser.TryParse("module Test.Bad\nunion Status { Draft Submitted Paid }");
        Assert.Equal(new Diagnostic("TRULIC1001",
            "Expected a separator before `Submitted` in union `Status`. Put each case on its own line.",
            DiagnosticSeverity.Error, new SourceLocation(2, 22))
        {
            Length = 9, Found = "Submitted",
        }, Assert.Single(diagnostics));
    }

    [Theory]
    [InlineData("tag Home propagates blocks [Away]", 21)]
    [InlineData("tag Home blocks [Mooment]", 10)]
    public void LegacyTagBlocks_RequiresExplicitRedaction(string declaration, int column)
    {
        var (_, diagnostics) = TrulicParser.TryParse("module Test.Bad\n" + declaration);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(("TRULIC1001", 2, column, "tags no longer support `blocks`",
            "replace `blocks [...]` with `redacts` to keep values hidden. Keep `propagates` if present"),
            (diagnostic.Code, diagnostic.Location.Line, diagnostic.Location.Column, diagnostic.Message, diagnostic.Help));
    }

    [Theory]
    [InlineData("if (true) { return 1; } else 2")]
    public void ElseBranch_NamesBothAcceptedStarts(string body)
    {
        var (_, diagnostics) = TrulicParser.TryParse("module Test.Bad\npure F(): Integer { " + body + " }");
        var diagnostic = Assert.Single(diagnostics, d => d.Message.Contains("after `else`", StringComparison.Ordinal));
        Assert.Equal("TRULIC1001", diagnostic.Code);
        Assert.Equal("expected `{` or `if` after `else`, found `2`", diagnostic.Message);
        Assert.Equal(2, diagnostic.Location.Line);
        Assert.True(diagnostic.Location.Column > 0);
        Assert.Equal("expected `{` or `if` here", diagnostic.Label);
        Assert.Equal("write `else { … }` or `else if (condition) { … }`", diagnostic.Help);
        Assert.Equal(new[] { nameof(TokenKind.LBrace), nameof(TokenKind.If) }, diagnostic.Expected);
    }

    [Theory]
    [InlineData("acc => x => acc + x", 28, "a lambda cannot return another lambda", "a second lambda starts here",
        "a callback with more than one parameter takes them in one list: `(acc, x) => ...`")]
    [InlineData("(acc, acc) => acc", 27, "the lambda names the parameter `acc` twice", "a second parameter with this name",
        "give each parameter its own name, or write `_` for a value the body does not read")]
    [InlineData("(_, x) => xs.fold(1, (_, _) => _)", 52, "the lambda names `_` for more than one parameter, so its body cannot read `_`",
        "a read of `_`", "give the parameter that the body reads its own name")]
    public void LambdaHead_ReportsTheWrittenMistake(string lambda, int column, string message, string label, string help)
    {
        var (_, diagnostics) = TrulicParser.TryParse(
            "module Test.Bad\npure F(xs: List<Integer>): Integer\n{\n  return xs.fold(0, " + lambda + ")\n}");
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(
            ("TRULIC1001", message, 4, column, label, help),
            (diagnostic.Code, diagnostic.Message, diagnostic.Location.Line, diagnostic.Location.Column, diagnostic.Label, diagnostic.Help));
    }

    /// <summary>A repeated <c>_</c> is not read; a nested lambda that names <c>_</c> once can read its own.</summary>
    [Fact]
    public void LambdaHead_AllowsARepeatedDiscard()
    {
        var (_, diagnostics) = TrulicParser.TryParse(
            "module Test.Ok\npure F(xs: List<Integer>): Integer\n{\n  return xs.fold(0, (_, _) => xs.map(_ => _).Length)\n}");
        Assert.Empty(diagnostics);
    }

    public static IEnumerable<object[]> NonAsciiNumericSpellings()
    {
        foreach (var digit in new[] { "٣", "３", "३" })
        foreach (var expression in new[] { digit, digit + ".5", "1." + digit,
            "x rounded HalfUp by " + digit, "x rounded Floor to " + digit,
            "x / " + digit, "0x" + digit })
            yield return new object[] { expression };
    }

    [Theory]
    [MemberData(nameof(NonAsciiNumericSpellings))]
    public void NonAsciiNumericSpellings_ReportLocatedErrors(string expression)
    {
        var source = "module Test.Numeric\npure F(x: Rational): Rational { return " + expression + "; }";
        var (_, diagnostics) = TrulicParser.TryParse(source);
        Assert.Contains(diagnostics, d => d.Severity == DiagnosticSeverity.Error
            && d.Location is { Line: 2, Column: > 0 });
    }

    [Theory]
    [InlineData("123")]
    [InlineData("1_000")]
    [InlineData("1.25")]
    [InlineData(".5")]
    [InlineData("0x2A")]
    [InlineData("a٣ rounded HalfEven to 2")]
    [InlineData("a٣ rounded HalfEven by 0.01")]
    public void NumericSpelling_AsciiNumbersAndUnicodeIdentifiersRemainValid(string expression)
    {
        var (module, diagnostics) = TrulicParser.TryParse(
            "module Test.ValidNumeric\npure F(a٣: Rational): Rational { return " + expression + "; }");
        Assert.NotNull(module);
        Assert.Empty(diagnostics);
    }

    private static void AssertParseFailure(string source)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);

        // Either TryParse returned null module with diagnostics,
        // or if it somehow returned a module, we still want to know.
        Assert.True(
            module is null || diagnostics.Count > 0,
            $"Expected parse failure but got success for input: {source}");
    }

    private static IReadOnlyList<Diagnostic> AssertParseFailureWithDiagnostics(string source)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);
        Assert.True(
            module is null || diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error),
            $"Expected parse failure but got success for input: {source}");
        Assert.NotEmpty(diagnostics);
        return diagnostics;
    }

    // =========================================================================
    // Import — empty braces must be rejected
    // =========================================================================

    [Fact]
    public void Import_EmptyBraces_Fails()
    {
        AssertParseFailure(@"
module Test.Imports

import Examples.Shared { }
");
    }

    // =========================================================================
    // Missing or malformed module declaration
    // =========================================================================

    [Fact]
    public void MissingModuleDeclaration_Fails()
    {
        AssertParseFailure("shape Order { Id: String }");
    }

    [Fact]
    public void ModuleWithoutName_Fails()
    {
        AssertParseFailure("module");
    }

    [Fact]
    public void ExternModule_WithoutName_Fails()
    {
        AssertParseFailure("extern module");
    }

    [Fact]
    public void ExternModule_MalformedName_Fails()
    {
        AssertParseFailure("extern module 123Bad");
    }

    [Fact]
    public void ExternModule_ImplClauseWithoutPath_Fails()
    {
        AssertParseFailure("extern module Standard.Security impl");
    }

    [Fact]
    public void ExternModule_ImplClauseWithNonStringPath_Fails()
    {
        AssertParseFailure("extern module Standard.Security impl Security");
    }

    // =========================================================================
    // ADR-0014: the `namespace` clause was removed from the language.
    // =========================================================================

    [Fact]
    public void NamespaceClause_WithOperand_ReportsRemoved()
    {
        var diagnostics = AssertParseFailureWithDiagnostics(@"
module Test.Orders
namespace Acme.Billing
");
        var error = diagnostics.First(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.NamespaceClauseRemoved, error.Code);
        Assert.Equal(3, error.Location.Line);
        Assert.Contains("namespace", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NamespaceClause_BareKeyword_ReportsRemoved()
    {
        // `namespace` with no operand is still the removed clause.
        var diagnostics = AssertParseFailureWithDiagnostics(@"
module Test.Orders
namespace
");
        var error = diagnostics.First(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.NamespaceClauseRemoved, error.Code);
        Assert.Equal(3, error.Location.Line);
    }

    [Fact]
    public void NamespaceBeforeModule_FailsWithModuleGuidance()
    {
        // `namespace` is an ordinary identifier, so it fails the module
        // header with migration guidance.
        var diagnostics = AssertParseFailureWithDiagnostics(@"
namespace Acme
module Test.Orders
");
        var error = diagnostics.First(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.UnexpectedToken, error.Code);
        Assert.Contains("ADR-0014", error.Help ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void CompletelyEmptyInput_Fails()
    {
        AssertParseFailure("");
    }

    [Fact]
    public void RandomGarbageText_Fails()
    {
        AssertParseFailure("@#$%^&*() not valid trulic code at all!!!");
    }

    // =========================================================================
    // Shape errors
    // =========================================================================

    [Fact]
    public void Shape_MissingClosingBrace_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            shape Order {
              Id: String
            """);
    }

    [Fact]
    public void Shape_MissingColonInField_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            shape Order {
              Id String
            }
            """);
    }

    // =========================================================================
    // Function errors
    // =========================================================================

    [Fact]
    public void Function_MissingReturnType_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            pure Process(input: String)
            {
              return input;
            }
            """);
    }

    [Fact]
    public void Function_ExternFunction_ParsesSuccessfully()
    {
        var module = TrulicParser.Parse("""
            module Test.Stdlib

            extern Process(input: String): String
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Equal(FunctionKind.Extern, func.FunctionKind);
        Assert.Null(func.Body);
        Assert.Equal("Process", func.Name);
    }

    [Fact]
    public void Function_PureWithoutBody_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            pure Process(input: String): String
            """);
    }

    // =========================================================================
    // Generic functions are not allowed (#399 case 5) — a `<` after a function
    // name is an attempted type-parameter list, rejected with a dedicated
    // construct-aware diagnostic (TRULIC2091), not the misleading "expected `(`".
    // =========================================================================

    [Fact]
    public void GenericPureFunction_EmitsTRULIC2091()
    {
        var diags = AssertParseFailureWithDiagnostics("""
            module Test.Bad

            pure Process<T>(x: T): T {
              return x;
            }
            """);

        var error = diags.First(d => d.Code == DiagnosticCodes.GenericFunctionForbidden);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("Process", error.Message);
        Assert.Contains("generic functions are not allowed", error.Message);
        // The caret sits at the `<`, line 3.
        Assert.Equal(3, error.Location.Line);
    }

    [Fact]
    public void GenericContextualFunction_EmitsTRULIC2091()
    {
        var diags = AssertParseFailureWithDiagnostics("""
            module Test.Bad

            contextual Load<T>(): T {
              return it;
            }
            """);

        Assert.Contains(diags, d => d.Code == DiagnosticCodes.GenericFunctionForbidden);
    }

    [Fact]
    public void GenericExternFunction_EmitsTRULIC2091()
    {
        var diags = AssertParseFailureWithDiagnostics("""
            module Test.Bad

            extern Convert<T>(x: T): T
            """);

        Assert.Contains(diags, d => d.Code == DiagnosticCodes.GenericFunctionForbidden);
    }

    // =========================================================================
    // Return-type tag annotation errors (#117)
    // =========================================================================

    [Fact]
    public void ReturnTypeTag_AtWithoutTagName_Fails()
    {
        // `@` immediately followed by `{` — no tag name, no type.
        AssertParseFailureWithDiagnostics("""
            module Test.Bad

            pure Anonymize(input: String): @
            {
              return input;
            }
            """);
    }

    [Fact]
    public void ReturnTypeTag_TagWithoutFollowingType_Fails()
    {
        // Tag present but the return type itself is missing.
        AssertParseFailureWithDiagnostics("""
            module Test.Bad

            pure Anonymize(input: String): @Public
            {
              return input;
            }
            """);
    }

    [Fact]
    public void ReturnTypeTag_LowercaseTagName_Fails()
    {
        // Tag names are TypeIdentifiers; a lowercase name must be rejected.
        AssertParseFailure("""
            module Test.Bad

            pure Anonymize(input: String): @public String
            {
              return input;
            }
            """);
    }

    // =========================================================================
    // Negated tag expectation errors (#117)
    // =========================================================================

    [Fact]
    public void VerifyExpectation_NotWithoutTagged_Fails()
    {
        // `not` in an expectation must be followed by `tagged [...]`.
        AssertParseFailureWithDiagnostics("""
            module Test.Bad

            tag PII propagates

            pure Anonymize(input: @PII String): String
            {
              return "REDACTED";

              verify "Declassification" {
                ("sensitive") is "REDACTED" not [@PII]
              }
            }
            """);
    }

    [Fact]
    public void VerifyExpectation_NotTaggedWithoutTagList_Fails()
    {
        AssertParseFailureWithDiagnostics("""
            module Test.Bad

            tag PII propagates

            pure Anonymize(input: @PII String): String
            {
              return "REDACTED";

              verify "Declassification" {
                ("sensitive") is "REDACTED" not tagged
              }
            }
            """);
    }

    // =========================================================================
    // Union errors
    // =========================================================================

    [Fact]
    public void Union_NoVariants_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            union Status {
            }
            """);
    }

    // =========================================================================
    // Type alias errors
    // =========================================================================

    [Fact]
    public void TypeAlias_MissingBaseType_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            type Money:
            """);
    }

    // =========================================================================
    // Expression / syntax errors
    // =========================================================================

    [Fact]
    public void IncompleteExpression_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            pure Add(a: Integer, b: Integer): Integer
            {
              return a +;
            }
            """);
    }

    [Fact]
    public void DuplicateCommaInParameterList_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            pure Process(a: String,, b: Integer): String
            {
              return a;
            }
            """);
    }

    // =========================================================================
    // Missing parentheses around if condition
    // =========================================================================

    [Fact]
    public void IfWithoutParentheses_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            pure Max(a: Integer, b: Integer): Integer
            {
              if a > b {
                return a;
              } else {
                return b;
              }
            }
            """);
    }

    [Fact]
    public void IfWithOnlyOpeningParen_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            pure Max(a: Integer, b: Integer): Integer
            {
              if (a > b {
                return a;
              }
            }
            """);
    }

    [Fact]
    public void IfExpressionWithoutParentheses_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            pure Max(a: Integer, b: Integer): Integer
            {
              return if a > b { a } else { b };
            }
            """);
    }

    // =========================================================================
    // Statement loss in speculated if blocks (#461)
    // =========================================================================

    [Fact]
    public void GarbageStatementInsideIfBlock_IsReported_NotSilentlyDropped()
    {
        var diagnostics = AssertParseFailureWithDiagnostics("""
            module Test.Bad

            pure F(x: Integer): Integer
            {
              if (x > 0) {
                let = ;
                return x;
              }
              return 0;
            }
            """);

        Assert.Contains(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void ValidIfStatementWithBlockBodies_StillParses()
    {
        // Guards against the #461 fix turning a valid if-statement into a failure.
        var (module, diagnostics) = TrulicParser.TryParse("""
            module Test.Ok

            pure F(x: Integer): Integer
            {
              if (x > 0) {
                let y = x + 1
                return y
              }
              return 0
            }
            """);

        Assert.NotNull(module);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ValidIfExpressionWithBinaryContinuation_StillParses()
    {
        // The if-expression-as-statement fallback (with a postfix/binary
        // continuation) must survive the #461 fix.
        var (module, diagnostics) = TrulicParser.TryParse("""
            module Test.Ok

            pure F(x: Integer): Integer
            {
              return (x > 0 ? 1 : 2) + x
            }
            """);

        Assert.NotNull(module);
        Assert.Empty(diagnostics);
    }

    // =========================================================================
    // Lexer-level errors
    // =========================================================================

    [Fact]
    public void UnterminatedString_ReportsSpecificDiagnostic()
    {
        var (module, diagnostics) = TrulicParser.TryParse("""
            module Test.Bad

            pure Greet(name: String): String
            {
              return "hello;
            }
            """);

        Assert.Null(module);
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UnterminatedString);
    }

    // =========================================================================
    // Theory: various malformed inputs
    // =========================================================================

    [Theory]
    [InlineData("module")]
    [InlineData("")]
    [InlineData("pure")]
    [InlineData("shape")]
    [InlineData("union")]
    [InlineData("{{{")]
    [InlineData("module Test\nshape { }")]
    public void MalformedInput_Fails(string source)
    {
        AssertParseFailure(source);
    }

    // =========================================================================
    // Diagnostic code verification — parse errors produce TRULIC1001
    // =========================================================================

    [Fact]
    public void MissingModule_ProducesTRULIC1001()
    {
        var diags = AssertParseFailureWithDiagnostics("shape Order { Id: String }");
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.UnexpectedToken);
    }

    [Fact]
    public void RationaleWithUnbalancedBrace_ReportsBody_WithoutLeakingInternalTokenName()
    {
        // A lone unquoted `{` in the prose leaves the rationale body unbalanced,
        // so the lexer bails and the parser reports the missing body. The message
        // must use the human phrasing "rationale text", never the internal
        // token-kind name "rationaletext" (#512).
        var diags = AssertParseFailureWithDiagnostics("""
            module Test.Rationale

            rationale {
              Weird note about { characters.
            }
            """);
        var error = diags.First(d => d.Code == DiagnosticCodes.UnexpectedToken);
        Assert.Contains("rationale text", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("rationaletext", error.Message, StringComparison.Ordinal);
        // Location is populated and points inside the rationale (line 3+).
        Assert.True(error.Location.Line >= 3, "Error should point at the rationale block");
        Assert.True(error.Location.Column > 0, "Error should have a valid column");
    }

    [Fact]
    public void UnterminatedString_ProducesTRULIC1002_WithMessage()
    {
        var diags = AssertParseFailureWithDiagnostics("""
            module Test.Bad
            pure Greet(name: String): String
            {
              return "hello;
            }
            """);
        var error = diags.First(d => d.Code == DiagnosticCodes.UnterminatedString);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("Unterminated string", error.Message);
    }

    [Fact]
    public void MissingClosingBrace_ProducesTRULIC1001_WithExpectation()
    {
        var diags = AssertParseFailureWithDiagnostics("""
            module Test.Bad
            shape Order {
              Id: String
            """);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.UnexpectedToken);
    }

    [Fact]
    public void IncompleteExpression_ProducesTRULIC1001()
    {
        var diags = AssertParseFailureWithDiagnostics("""
            module Test.Bad
            pure Add(a: Integer, b: Integer): Integer
            {
              return a +;
            }
            """);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.UnexpectedToken);
    }

    // =========================================================================
    // v0.2: extern vs pure/contextual body requirements
    // =========================================================================

    [Fact]
    public void Function_ContextualWithoutBody_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            contextual Process(input: String): String
              using [Moment]
            """);
    }

    [Fact]
    public void Function_ExternWithBody_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            extern Process(input: String): String
            {
              return input;
            }
            """);
    }

    [Fact]
    public void Function_ExternWithRejectsClause_Fails()
    {
        // Externs may carry verify / forall clauses, but not a
        // `rejects` clause — errors live in the return type. The clause has no
        // syntactic position on an extern, so it fails to parse.
        AssertParseFailure("""
            module Test.Bad
            extern Process(input: String): String
              rejects ProcessError
            """);
    }

    [Fact]
    public void Function_ExternWithRejects_ParsesSuccessfully()
    {
        var module = TrulicParser.Parse("""
            module Test.Stdlib
            error ProcessError { Invalid(Reason: String) }
            extern Process(input: String): Result<String, ProcessError>
            """);
        var func = module.Declarations.OfType<FunctionDeclarationSyntax>().Single();
        Assert.Equal(FunctionKind.Extern, func.FunctionKind);
        Assert.Null(func.Body);
    }

    // =========================================================================
    // v0.2: match expression errors
    // =========================================================================

    [Fact]
    public void Match_MissingArms_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            pure Fn(x: String): Integer
            {
              return match x { };
            }
            """);
    }

    [Fact]
    public void Match_MissingArrow_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            pure Fn(x: String): Integer
            {
              return match x {
                "a" 1
              };
            }
            """);
    }

    [Fact]
    public void Match_MissingClosingBrace_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            pure Fn(x: String): Integer
            {
              return match x {
                "a" => 1
            }
            """);
    }

    // =========================================================================
    // v0.2: table expression errors
    // =========================================================================

    [Fact]
    public void Table_MissingInputColumns_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            pure Fn(x: String): Decimal
            {
              return table {
                ("a") => 1.00
              };
            }
            """);
    }

    [Fact]
    public void Table_MissingArrow_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            pure Fn(x: String, y: String): Decimal
            {
              return match (x, y) {
                ("a", _) 1.00
              };
            }
            """);
    }

    // =========================================================================
    // Declaration-level errors
    // =========================================================================

    [Fact]
    public void Shape_MissingFieldType_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            shape Order {
              Id:
            }
            """);
    }

    [Fact]
    public void TypeAlias_MissingCheck_Condition_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            type Money: Decimal
              check
            """);
    }

    [Fact]
    public void Union_MissingBraces_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            union Status Draft, Submitted
            """);
    }

    [Fact]
    public void Error_MissingVariants_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            error PaymentError { }
            """);
    }

    // =========================================================================
    // Expression errors
    // =========================================================================

    [Fact]
    public void IfMissingElse_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            pure Max(a: Integer, b: Integer): Integer
            {
              return if (a > b) { a };
            }
            """);
    }

    [Fact]
    public void IfMissingClosingBrace_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            pure Max(a: Integer, b: Integer): Integer
            {
              if (a > b) {
                return a;
              else {
                return b;
              }
            }
            """);
    }

    [Fact]
    public void LetMissingEquals_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            pure Fn(x: Integer): Integer
            {
              let y x + 1;
              return y;
            }
            """);
    }

    [Fact]
    public void LetMissingName_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            pure Fn(x: Integer): Integer
            {
              let = x + 1;
              return x;
            }
            """);
    }

    // =========================================================================
    // Parameter list errors
    // =========================================================================

    [Fact]
    public void Function_MissingParamType_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            pure Fn(x): Integer
            {
              return 1;
            }
            """);
    }

    [Fact]
    public void Function_MissingParamName_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            pure Fn(: Integer): Integer
            {
              return 1;
            }
            """);
    }

    [Fact]
    public void Function_TrailingCommaNoNextParam_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            pure Fn(a: Integer,): Integer
            {
              return a;
            }
            """);
    }

    // =========================================================================
    // Multiple errors: first error has accurate location
    // =========================================================================

    [Fact]
    public void ErrorLocation_PointsToOffendingToken()
    {
        var diags = AssertParseFailureWithDiagnostics("""
            module Test.Bad
            pure Fn(x: Integer): Integer
            {
              x
            }
            """);
        var error = diags.First(d => d.Severity == DiagnosticSeverity.Error);
        Assert.True(error.Location.Line > 0, "Line should be set");
        Assert.True(error.Location.Column > 0, "Column should be set");
    }

    [Fact]
    public void ErrorAtEndOfInput_ReportsEndOfInput()
    {
        var diags = AssertParseFailureWithDiagnostics("module Test.Bad\npure Fn(x: Integer): Integer");
        var error = diags.First(d => d.Severity == DiagnosticSeverity.Error);
        Assert.True(error.Location.Line > 0);
    }

    // =========================================================================
    // v0.3 — Trait field aliasing negative cases
    // =========================================================================

    [Fact]
    public void ImplementBlock_OutsideShape_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            implement Taxable {
              Total = OrderTotal
            }
            """);
    }

    [Fact]
    public void ImplementBlock_MissingTraitName_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            shape Order : Taxable {
              OrderTotal: Decimal

              implement {
                Total = OrderTotal
              }
            }
            """);
    }

    [Fact]
    public void ImplementBlock_EmptyBody_Fails()
    {
        AssertParseFailure("""
            module Test.Bad

            shape Order : Taxable {
              OrderTotal: Decimal

              implement Taxable { }
            }
            """);
    }

    // =========================================================================
    // v0.3 — Physical units negative cases
    // =========================================================================

    [Fact]
    public void UnitLiteral_UnknownUnit_ParsesAsMemberAccess()
    {
        // 10.foobar parses as MemberAccessExpr(10, "foobar") — syntactically valid.
        // Unknown unit detection happens at the semantic analysis layer.
        var module = TrulicParser.Parse("""
            module Test.Bad
            pure Broken(): Weight {
              return 10.foobar
            }
            """);
        Assert.NotNull(module);
    }

    // =========================================================================
    // v0.3 — Decision table negative cases
    // =========================================================================

    [Fact]
    public void Table_ComparisonWithoutValue_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            pure Classify(x: Decimal): String {
              return match (x, x) {
                (> , _) => "high"
                (_, _)  => "low"
              };
            }
            """);
    }

    // =========================================================================
    // v0.3 — Deep path indexer negative cases
    // =========================================================================

    [Fact]
    public void IndexedPath_MissingCloseBracket_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            shape Item { Qty: Integer }
            shape Order { Items: List<Item> }
            pure Bad(order: Order): Order {
              return order with { Items[0.Qty: 5 };
            }
            """);
    }

    // =========================================================================
    // v0.3 — Generic negative cases
    // =========================================================================

    [Fact]
    public void GenericShape_MissingClosingAngle_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            shape Page<T {
              Items: List<T>
            }
            """);
    }

    // =========================================================================
    // v0.4: Forbidden transitions — negative cases
    // =========================================================================

    [Fact]
    public void ForbiddenTransition_MissingTarget_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            union Status { Draft Active }
            shape Order {
              Status: Status
              transitions on Status {
                never Draft =>
              }
            }
            """);
    }

    [Fact]
    public void NeverClaim_MissingArrow_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            union Status { Draft Active }
            shape Order {
              Status: Status
              transitions on Status {
                never Draft Active
              }
            }
            """);
    }

    [Fact]
    public void TransitionVerify_MissingExpectation_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            union Status { Draft Active }
            shape Order {
              Status: Status
              transitions on Status {
                Activate() { Draft => Active }
                verify "no expectation" {
                  Activate(Order.Pending)
                }
              }
            }
            """);
    }

    [Fact]
    public void TransitionVerify_MissingName_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            union Status { Draft Active }
            shape Order {
              Status: Status
              transitions on Status {
                Activate() { Draft => Active }
                verify {
                  Activate(Order.Pending) == Order.Pending
                }
              }
            }
            """);
    }

    [Fact]
    public void FactArrowsRequireAnEventAfterEmits()
    {
        AssertParseFailure("""
            module Test.Bad
            union Notice { Closed }
            union State {
              Open, Shut
              transitions {
                init Open
                Notice {
                  Closed: Open => Shut emits
                }
              }
            }
            """);
    }

    [Fact]
    public void TransitionVerify_TaggedExpectation_Fails()
    {
        // is <value> tagged [...] is a valid function-verify expectation
        // but unsupported in the transition test emitter; reject at parse.
        AssertParseFailure("""
            module Test.Bad
            union Status { Draft Active }
            shape Order {
              Status: Status
              transitions on Status {
                Activate() { Draft => Active }
                verify "tagged not supported" {
                  Activate(Order.Pending) is Order.Pending tagged [@PII]
                }
              }
            }
            """);
    }

    [Fact]
    public void ProjectionVerify_MissingExpectation_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            union OrderEvent { Submitted }
            projection Dashboard handles OrderEvent {
              init { Count: 0 }
              when Submitted(evt) { return state; }
              verify "no expectation" {
                [ OrderEvent.Submitted ]
              }
            }
            """);
    }

    /// <summary>
    /// A projection's <c>handles</c> target is a single type identifier: an
    /// import alias or module path in front of it does not parse.
    /// </summary>
    [Fact]
    public void ProjectionHandles_AliasQualifiedUnion_Fails()
    {
        var diagnostics = AssertParseFailureWithDiagnostics("""
            module Test.Bad
            import Other.Lib as L
            shape Dashboard { Count: Integer }
            projection Dashboard handles L.OrderEvent {
              init { Count: 0 }
              when Submitted(evt) { return state; }
            }
            """);

        var error = diagnostics.First(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.UnexpectedToken, error.Code);
        Assert.Contains("projection `Dashboard`", error.Message, StringComparison.Ordinal);
        Assert.True(error.Location.Line > 0 && error.Location.Column > 0);
    }

    // A `rejects` row in a projection without a contract now parses (#744
    // D5): TRULIC2160 is its one refusal, and the merged row of facts is
    // TRULIC2007. The parse error that advised the retired header is gone.

    [Fact]
    public void ProjectionVerify_EmitsExpectation_Fails()
    {
        AssertParseFailure("""
            module Test.Bad
            union OrderEvent { Submitted }
            projection Dashboard handles OrderEvent {
              init { Count: 0 }
              when Submitted(evt) { return state with { Count: state.Count + 1 } }
              verify "emits not supported" {
                [ OrderEvent.Submitted ] == { Count: 1 } emits [ OrderEvent.Submitted ]
              }
            }
            """);
    }

    [Fact]
    public void RetiredBlockOfClaims_EmptyBraces_Fails()
    {
        var diags = AssertParseFailureWithDiagnostics($$"""
            module Test.Bad
            union Status { Draft Active }
            shape Order {
              Status: Status
              transitions on Status {
                {{RetiredTransitionSpellings.Forbidden}} { }
              }
            }
            """);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.UnexpectedToken);
    }

    // =========================================================================
    // Check statement — not allowed in function body
    // =========================================================================

    [Fact]
    public void CheckStatement_InFunctionBody_Fails()
    {
        AssertParseFailure("""
            module Test.Neg

            error E {
              Bad(Reason: String)
            }

            pure Fn(a: Integer): Integer
              rejects E
            {
              check a > 0 rejects E.Bad("negative");
              return a;
            }
            """);
    }

    // =========================================================================
    // Entity — malformed declarations
    // =========================================================================

    [Fact]
    public void Entity_WithoutBody_Fails()
    {
        AssertParseFailure("module Test.Neg\nentity Order");
    }

    [Fact]
    public void Entity_EmptyIdentityClause_Fails()
    {
        AssertParseFailure("""
            module Test.Neg
            entity Order() {
              Id: Uuid
            }
            """);
    }

    [Fact]
    public void Entity_IdentityClauseWithoutFieldName_Fails()
    {
        AssertParseFailure("""
            module Test.Neg
            entity Order(,) {
              Id: Uuid
            }
            """);
    }

    // =========================================================================
    // `verify … forall` block errors (#200, #922)
    // =========================================================================

    [Fact]
    public void VerifyForall_MissingLabel_Fails()
    {
        AssertParseFailure("""
            module Test.PBad

            pure Identity(n: Integer): Integer
            {
              return n;

              verify forall (n) {
                (n) == n
              }
            }
            """);
    }

    [Fact]
    public void VerifyForall_MalformedBindingTypeAnnotation_Fails()
    {
        // `raw:` without a type after the colon must be rejected.
        AssertParseFailure("""
            module Test.PBad

            pure Identity(n: Integer): Integer
            {
              return n;

              verify "bad-type" forall (raw:) {
                (raw) == raw
              }
            }
            """);
    }

    [Fact]
    public void VerifyForall_MissingOpeningBrace_Fails()
    {
        AssertParseFailure("""
            module Test.PBad

            pure Identity(n: Integer): Integer
            {
              return n;

              verify "no-open" forall (n)
                (n) == n
              }
            }
            """);
    }

    [Fact]
    public void VerifyForall_MissingClosingBrace_Fails()
    {
        AssertParseFailure("""
            module Test.PBad

            pure Identity(n: Integer): Integer
            {
              return n;

              verify "no-close" forall (n) {
                (n) == n
            }
            """);
    }

    [Fact]
    public void VerifyForall_WhereBeforeForall_Fails()
    {
        // `where` must follow the binding list — putting it before
        // `forall` reorders the structural clauses and must be rejected.
        AssertParseFailure("""
            module Test.PBad

            pure Identity(n: Integer): Integer
            {
              return n;

              verify "misplaced-where" where n >= 0 forall (n) {
                (n) == n
              }
            }
            """);
    }

    [Fact]
    public void VerifyForall_MalformedFulfillsClause_Fails()
    {
        // `fulfills(` without a closing paren and a string is malformed.
        AssertParseFailure("""
            module Test.CBad

            pure Identity(n: Integer): Integer
            {
              return n;

              verify "bad-fulfills" fulfills( forall (n) {
                (n) == n
              }
            }
            """);
    }

    // =========================================================================
    // #495: a transition arrow's `with { … }` is the transition's own clause,
    // parsed by the transition-arrow production — not an expression `with`-suffix
    // folded into the target. A same-line `with` is therefore THE (single)
    // with-clause; a second `with` is a syntax error. If the first `with`
    // were swallowed into the target as a WithExpr, a second one would parse
    // as the transition clause and the double form would be silently accepted.
    // =========================================================================

    [Fact]
    public void TransitionArrow_DoubleWith_Fails()
    {
        var diagnostics = AssertParseFailureWithDiagnostics("""
            module Test.WithArrow

            union Status {
              Draft
              Submitted
            }

            shape Doc {
              Status: Status
              UpdatedAt: Option<String>
              transitions on Status {
                Submit {
                  Draft => Submitted with { UpdatedAt: Some("x") } with { UpdatedAt: Some("y") }
                }
              }
            }
            """);
        Assert.Contains(diagnostics, d =>
            d.Code == DiagnosticCodes.UnexpectedToken &&
            d.Severity == DiagnosticSeverity.Error);
    }

    // =========================================================================
    // Verify-surface grammar (ADR-0012): malformed `it` / `is { … }`
    // =========================================================================

    [Fact]
    public void SubjectKeyword_It_WithoutApplication_Fails()
    {
        // `it` names the subject and must be applied — `it(args)`; a bare `it`
        // at row start with no `(` is a malformed subject application.
        AssertParseFailure("""
            module Test
            pure Sum(a: Integer, b: Integer): Integer
            {
              return a + b;

              verify "bad" {
                it == 5
              }
            }
            """);
    }

    [Fact]
    public void ColonBoundField_WithNoExpectation_Fails()
    {
        AssertParseFailure("""
            module Test
            shape Order { Total: Decimal }
            pure Check(o: Order): Order
            {
              return o;

              verify "bad" {
                (Order { Total: 1.00 }) is { Total: }
              }
            }
            """);
    }

    [Fact]
    public void ColonBoundComparison_WithNoRightOperand_Fails()
    {
        AssertParseFailure("""
            module Test
            shape Order { Total: Decimal }
            pure Check(o: Order): Order
            {
              return o;

              verify "bad" {
                (Order { Total: 1.00 }) is { Total: > }
              }
            }
            """);
    }

    [Fact]
    public void NestedFieldExpectation_Empty_Fails()
    {
        AssertParseFailure("""
            module Test
            shape Line { Qty: Integer }
            shape Order { Line: Line }
            pure Check(o: Order): Order
            {
              return o;

              verify "bad" {
                (Order { Line: Line { Qty: 1 } }) is { Line: { } }
              }
            }
            """);
    }

    // =========================================================================
    // Check labels (#210) — a leading label must still be followed by a
    // condition and a `rejects` clause; a label alone is not a valid check.
    // =========================================================================

    [Fact]
    public void CheckLabel_WithoutCondition_Fails()
    {
        // `check "only-label"` with nothing after the label leaves no condition
        // to parse.
        AssertParseFailure("""
            module Test.Labels

            type Age: Integer
              check "only-label"
            """);
    }

    [Fact]
    public void CheckLabel_WithoutRejects_Fails()
    {
        // A labelled check must still name a rejection; the label does not
        // absolve the `rejects` clause.
        AssertParseFailure("""
            module Test.Labels

            type Age: Integer
              check "at-least-18" value >= 18
            """);
    }

    // =========================================================================
    // Caret anchoring — a missing terminator after a string literal must anchor
    // the caret one column past the closing quote, not inside the string (#483).
    // =========================================================================

    [Fact]
    public void MissingSemicolonAfterStringLiteral_AnchorsCaretAfterClosingQuote()
    {
        // `  return "hello" return ""` — the closing quote is column 16, so the caret must
        // land at column 17. The bug used Column + Value.Length (10 + 5 = 15),
        // landing inside the literal because `Value` excludes the quotes.
        const string source = "module Test.Bad\n"
            + "pure Greet(): String\n"
            + "{\n"
            + "  return \"hello\" return \"\"\n"
            + "}\n";
        var diagnostics = AssertParseFailureWithDiagnostics(source);
        var diag = diagnostics.First(d => d.Code == DiagnosticCodes.UnexpectedToken);
        Assert.Equal(4, diag.Location.Line);
        Assert.Equal(17, diag.Location.Column);
        Assert.Equal(1, diag.Length);
    }

    // =========================================================================
    // Comparison patterns are only valid in pattern positions (#483). In an
    // ordinary expression a leading relational operator is a missing operand.
    // =========================================================================

    [Fact]
    public void ComparisonPattern_InExpressionPosition_IsRejected()
    {
        const string source = """
            module Test.Bad

            pure F(x: Integer): Integer
            {
              let y = >= 5;
              return y;
            }
            """;
        var diagnostics = AssertParseFailureWithDiagnostics(source);
        var diag = diagnostics.First(d => d.Code == DiagnosticCodes.UnexpectedToken);
        Assert.Equal("expected an expression, found `>=`", diag.Message);
        Assert.Equal(
            "comparison patterns like `>= 5` are only valid in match arms, "
            + "table rows, and `is { ... }` patterns; a comparison here needs a "
            + "left-hand operand (e.g. `a >= 5`)",
            diag.Help);
    }

    // =========================================================================
    // Constructor/`with` blocks separate fields with commas; a bare newline
    // between fields must name the missing comma, not cascade (#483).
    // =========================================================================

}

public class AssertLawParserTests
{
    [Theory]
    [InlineData("verify \"v\" { assert it(1) == 2 }", 5, 16, "an `assert` law states a claim for every input, so it belongs in a `verify … forall` block")]
    [InlineData("verify \"v\" {\n    (1) == 2\n    assert it(1) == 2\n  }", 7, 5, "an `assert` law states a claim for every input, so it belongs in a `verify … forall` block")]
    public void ALawOutsideAForallBlock_IsAParseErrorAtAssert(string block, int line, int column, string message)
    {
        var (_, diagnostics) = TrulicParser.TryParse($$"""
            module Test.Law
            pure Double(n: Integer): Integer
            {
              return n + n
              {{block}}
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((DiagnosticSeverity.Error, line, column, message), (diagnostic.Severity, diagnostic.Location.Line, diagnostic.Location.Column, diagnostic.Message));
    }

    [Fact]
    public void ALawInAnAliasVerifyBlock_NamesTheAliasRowForm()
    {
        var (_, diagnostics) = TrulicParser.TryParse("""
            module Test.Law
            error E { Bad }
            type Radius: Integer
              check value > 0 rejects E.Bad
              verify "b" {
                (1) == 1
                assert it(1) == 1
              }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(
            (DiagnosticSeverity.Error, 7, 5, "an `assert` law is a claim about a function; an alias's verify rows check its construction"),
            (diagnostic.Severity, diagnostic.Location.Line, diagnostic.Location.Column, diagnostic.Message));
    }

    [Theory]
    [InlineData("E.Bad(1)")]
    [InlineData("E.Bad { N: 1 }")]
    public void UniversalRejectionClaimsNameOnlyTheKind(string error)
    {
        var (_, diagnostics) = TrulicParser.TryParse($$"""
            module Shop
            pure Price(n: Integer): Integer {
              return n
              verify "bad" forall (n) { (n) rejects {{error}} }
            }
            """);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("a universal rejection claim names only an error kind", diagnostic.Message);
    }

    [Fact]
    public void ALawInATransitionClaim_IsAParseError()
    {
        var (_, diagnostics) = TrulicParser.TryParse("""
            module Test.Law
            union Light { Off, On }
            shape Lamp {
              State: Light
              transitions on State {
                Switch(): Off => On
                verify "on" forall (l: Lamp) { assert Switch(l) == Switch(l) }
              }
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(
            (DiagnosticSeverity.Error, 7, 36, "an `assert` law is a claim about a function; a transition claim calls its command"),
            (diagnostic.Severity, diagnostic.Location.Line, diagnostic.Location.Column, diagnostic.Message));
    }

    [Fact]
    public void ALawInAFunctionForall_IsALawRowWithNoInputs()
    {
        var (module, _, _) = TrulicParser.TryParseWithTree("""
            module Test.Law
            pure Double(n: Integer): Integer
            {
              return n + n
              verify "v" forall (n) {
                assert it(n) - n == n
                (n) == n + n
              }
            }
            """);

        var function = Assert.IsType<FunctionDeclarationSyntax>(Assert.Single(module!.Declarations));
        var rows = Assert.Single(function.ForallBlocks).Assertions;
        Assert.Equal(
            [(true, 0, "it(n) - n == n"), (false, 1, null)],
            rows.Select(row => (row.IsLaw, row.Inputs.Count, row.Expected?.Law?.ToString())));
    }
}
