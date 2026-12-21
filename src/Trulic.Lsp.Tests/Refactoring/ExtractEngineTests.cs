using OmniSharp.Extensions.LanguageServer.Protocol;
using Trulic.Lsp.Refactoring;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;
using Protocol = OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// Tests for Extract Type (function check clause -> named type alias, with
/// module-wide structural matching) and Extract Function (selection -> named
/// function with inferred pure/contextual kind).
///
/// Note: the language has no field-level inline checks — the extractable
/// inline check lives on function preconditions, so Extract Type operates on
/// those.
/// </summary>
public class ExtractEngineTests
{
    // -------------------------------------------------------------------------
    // Extract Type
    // -------------------------------------------------------------------------

    private const string ChecksModule = """
        module Ex.Checks

        pure Withdraw(amount: Decimal, balance: Decimal): Decimal
          check amount >= 0.0 rejects InvalidAmount("negative")
        {
          return balance - amount
        }

        pure Deposit(sum: Decimal, balance: Decimal): Decimal
          check sum >= 0.0 rejects InvalidAmount("negative")
        {
          return balance + sum
        }

        pure Transfer(value: Decimal, fee: Decimal): Decimal
          check value >= 100.0 rejects InvalidAmount("too small")
        {
          return value - fee
        }
        """;

    [Fact]
    public void ExtractType_CheckClause_CreatesAliasAndRetypesParameter()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///checks.trulic", ChecksModule);

        // Cursor on the check clause of Withdraw (line 4)
        var outcome = ExtractEngine.ExtractType(
            workspace, "file:///checks.trulic", 4, 3, "NonNegativeAmount");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var result = ApplyEdits(ChecksModule, outcome.Edits);

        // A new type alias is declared with the check rewritten over `value`
        Assert.Contains("type NonNegativeAmount: Decimal", result);
        Assert.Contains("check value >= 0.0 rejects InvalidAmount(\"negative\")", result);

        // The parameter is retyped to the new alias
        Assert.Contains("amount: NonNegativeAmount", result);

        // The original check clause is removed from Withdraw
        Assert.DoesNotContain("check amount >= 0.0", result);

        // The result still parses cleanly
        var (module, diagnostics) = TrulicParser.TryParse(result);
        Assert.NotNull(module);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void ExtractType_ModuleWideMatching_ReplacesStructurallyIdenticalChecks()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///checks.trulic", ChecksModule);

        var outcome = ExtractEngine.ExtractType(
            workspace, "file:///checks.trulic", 4, 3, "NonNegativeAmount");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var result = ApplyEdits(ChecksModule, outcome.Edits);

        // Deposit's check is alpha-equivalent (sum >= 0.0 over Decimal with the
        // same rejects) -> its parameter is retyped too and its check removed
        Assert.Contains("sum: NonNegativeAmount", result);
        Assert.DoesNotContain("check sum >= 0.0", result);

        // Transfer's check has a different bound (>= 100.0) -> untouched
        Assert.Contains("value: Decimal", result);
        Assert.Contains("check value >= 100.0 rejects InvalidAmount(\"too small\")", result);
    }

    [Fact]
    public void ExtractType_AliasInsertedBeforeFirstUsingDeclaration()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///checks.trulic", ChecksModule);

        var outcome = ExtractEngine.ExtractType(
            workspace, "file:///checks.trulic", 4, 3, "NonNegativeAmount");

        Assert.NotNull(outcome.Edits);

        // The alias declaration is inserted before Withdraw (line 3)
        var aliasInsertion = outcome.Edits.Single(e => e.NewText.Contains("type NonNegativeAmount"));
        Assert.True(aliasInsertion.StartLine <= 3,
            $"alias should be inserted before the first use (line 3), got line {aliasInsertion.StartLine}");
    }

    [Fact]
    public void ExtractType_NameConflictsWithExistingType_Refused()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///checks.trulic", ChecksModule);

        // "Decimal" is a built-in type
        var outcome = ExtractEngine.ExtractType(
            workspace, "file:///checks.trulic", 4, 3, "Decimal");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameConflict, outcome.Refusal.Code);
        Assert.Contains("Decimal", outcome.Refusal.Message);
    }

    [Fact]
    public void ExtractType_InvalidTypeName_Refused()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///checks.trulic", ChecksModule);

        var outcome = ExtractEngine.ExtractType(
            workspace, "file:///checks.trulic", 4, 3, "lowercase");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameInvalidName, outcome.Refusal.Code);
    }

    // A check whose `because` rationale sits on its own line: the whole span
    // (condition + rejects + because) is the extractable unit (#505).
    private const string MultilineCheckModule = """
        module Ex.Rationale

        pure Register(age: Integer): Integer
          check age >= 18 rejects AgeError.TooYoung(age)
            because "Must be an adult"
        {
          return age
        }
        """;

    [Fact]
    public void ExtractType_MultiLineCheckWithBecause_PreservesRationaleAndStillParses()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///rationale.trulic", MultilineCheckModule);

        // Cursor on the check clause of Register (line 4)
        var outcome = ExtractEngine.ExtractType(
            workspace, "file:///rationale.trulic", 4, 3, "Adult");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var result = ApplyEdits(MultilineCheckModule, outcome.Edits);

        // The alias carries the check AND its rationale (the language's selling
        // point is executable rationale — it must not be silently dropped).
        Assert.Contains("type Adult: Integer", result);
        Assert.Contains("check value >= 18 rejects AgeError.TooYoung(value)", result);
        Assert.Contains("because \"Must be an adult\"", result);

        // The parameter is retyped and the whole check span removed from the
        // function header — no orphaned `because` line is left behind.
        Assert.Contains("age: Adult", result);
        Assert.DoesNotContain("check age >= 18", result);

        // Structural pin: the post-edit text re-parses without errors. The
        // corruption bug left a dangling `because` in the header that failed
        // TRULIC1004, so re-parsing is the regression guard.
        var (module, diagnostics) = TrulicParser.TryParse(result);
        Assert.NotNull(module);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        // Exactly one `because` survives (on the alias), none orphaned.
        Assert.Equal(1, CountOccurrences(result, "because"));
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    private const string MultiParamCheck = """
        module Ex.Multi

        pure Pay(amount: Decimal, total: Decimal): Decimal
          check amount == total rejects Mismatch("amounts differ")
        {
          return amount
        }
        """;

    [Fact]
    public void ExtractType_CheckReferencingMultipleParameters_Refused()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///multi.trulic", MultiParamCheck);

        // The check constrains two parameters — it's not a single-value
        // refinement, so there's no type alias to extract
        var outcome = ExtractEngine.ExtractType(
            workspace, "file:///multi.trulic", 4, 3, "Constrained");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.ExtractInvalidSelection, outcome.Refusal.Code);
    }

    [Fact]
    public void ExtractType_PositionNotOnCheckClause_NoOp()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///checks.trulic", ChecksModule);

        // Line 6 is the function body, not a check clause
        var outcome = ExtractEngine.ExtractType(
            workspace, "file:///checks.trulic", 6, 3, "Whatever");

        Assert.Null(outcome.Edits);
        Assert.Null(outcome.Refusal);
    }

    // -------------------------------------------------------------------------
    // Extract Function
    // -------------------------------------------------------------------------

    private const string TwiceModule = """
        module Ex.Twice

        error E { TooYoung }

        pure Admit(age: Integer): Boolean
          rejects E
          check age >= 18 rejects E.TooYoung
          check age >= 18 rejects E.TooYoung
        {
          return true
        }
        """;

    /// <summary>Two matching clauses on one parameter go, and the parameter's type changes once (#1795).</summary>
    [Fact]
    public void ExtractType_TwoMatchingClausesOnOneParameter_RetypeItOnce()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///twice.trulic", TwiceModule);

        var outcome = ExtractEngine.ExtractType(workspace, "file:///twice.trulic", 7, 3, "Adult");

        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        Assert.Equal("""
            module Ex.Twice

            error E { TooYoung }

            type Adult: Integer
              check value >= 18 rejects E.TooYoung

            pure Admit(age: Adult): Boolean
              rejects E
            {
              return true
            }
            """.Replace("\r\n", "\n"), ApplyEdits(TwiceModule, outcome.Edits));
    }

    private const string ValueBinderModule = """
        module Ex.Binder

        error E { TooYoung }

        pure Admit(age: Integer): Boolean
          rejects E
          check match age + 1 { value => age >= 18 && value <= 65 } rejects E.TooYoung
        {
          return true
        }

        pure Enter(years: Integer): Boolean
          rejects E
          check match years + 1 { value => value >= 18 && value <= 65 } rejects E.TooYoung
        {
          return true
        }
        """;

    /// <summary>In <c>Admit</c> the arm binds <c>value</c> and reads <c>age</c>, so over <c>value</c> the read would
    /// name the arm's binding and 17 would pass (#1795): the extraction is refused.</summary>
    [Fact]
    public void ExtractType_ReadUnderABindingNamedValue_IsRefused()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///binder.trulic", ValueBinderModule);

        var outcome = ExtractEngine.ExtractType(workspace, "file:///binder.trulic", 7, 3, "Adult");

        Assert.Null(outcome.Edits);
        Assert.Equal(DiagnosticCodes.ExtractInvalidSelection, outcome.Refusal?.Code);
        Assert.Equal(
            "Cannot extract: the check reads 'age' where it binds 'value', so in the alias that read would name the binding instead of the alias's value. Rename the binding 'value' first.",
            outcome.Refusal?.Message);
    }

    /// <summary><c>Enter</c> reads <c>years</c> outside its arm, so it extracts. <c>Admit</c>'s clause has the same
    /// text once its parameter is written <c>value</c>, but its read is the arm's binding there, so it is not a
    /// match and keeps its type and its clause (#1795).</summary>
    [Fact]
    public void ExtractType_ClauseWhoseReadABindingNamedValueHolds_IsNotAMatch()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///binder.trulic", ValueBinderModule);

        var outcome = ExtractEngine.ExtractType(workspace, "file:///binder.trulic", 14, 3, "Adult");

        Assert.True(outcome.Edits is not null, outcome.Refusal?.Message);
        Assert.Equal("""
            module Ex.Binder

            error E { TooYoung }

            pure Admit(age: Integer): Boolean
              rejects E
              check match age + 1 { value => age >= 18 && value <= 65 } rejects E.TooYoung
            {
              return true
            }

            type Adult: Integer
              check match value + 1 { value => value >= 18 && value <= 65 } rejects E.TooYoung

            pure Enter(years: Adult): Boolean
              rejects E
            {
              return true
            }
            """.Replace("\r\n", "\n"), ApplyEdits(ValueBinderModule, outcome.Edits));
    }

    private const string BodyModule = """
        module Ex.Body

        pure Price(quantity: Integer, unitPrice: Decimal, taxRate: Decimal): Decimal
        {
          let subtotal = quantity * unitPrice
          return subtotal + subtotal * taxRate
        }
        """;

    [Fact]
    public void ExtractFunction_Expression_CreatesPureFunctionAndReplacesSelection()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///body.trulic", BodyModule);

        // Select "subtotal + subtotal * taxRate" on line 6 (cols 10-38)
        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///body.trulic", 6, 10, 6, 39, "WithTax");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var combined = string.Join("\n", outcome.Edits.Select(e => e.NewText));

        // A new pure function with the free variables as parameters
        Assert.Contains("pure WithTax(", combined);
        Assert.Contains("subtotal", combined);
        Assert.Contains("taxRate", combined);
        Assert.Contains("return subtotal + subtotal * taxRate\n", combined);

        // The selection is replaced with a call
        Assert.Contains("WithTax(subtotal, taxRate)", combined);
    }

    [Fact]
    public void ExtractFunction_FreeVariablesBecomeTypedParameters()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///body.trulic", BodyModule);

        // Select "quantity * unitPrice" on line 5 (cols 18-37)
        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///body.trulic", 5, 18, 5, 38, "Subtotal");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var combined = string.Join("\n", outcome.Edits.Select(e => e.NewText));

        // Parameter types come from the enclosing function's parameter declarations
        Assert.Contains("quantity: Integer", combined);
        Assert.Contains("unitPrice: Decimal", combined);
    }

    private const string ContextualModule = """
        module Ex.Ctx

        entity Order {
          Id: Uuid
          UpdatedAt: Option<Instant>
        }

        contextual Touch(order: Order): Order
          using [Moment]
        {
          return order with { UpdatedAt: Some(Moment) }
        }
        """;

    [Fact]
    public void ExtractFunction_SelectionUsesCapability_CreatesContextualFunction()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///ctx.trulic", ContextualModule);

        // Select "order with { UpdatedAt: Some(Moment) }" on line 11 (cols 10-47)
        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///ctx.trulic", 11, 10, 11, 48, "Stamp");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var combined = string.Join("\n", outcome.Edits.Select(e => e.NewText));

        // The selection touches the Moment capability -> contextual, carrying it
        Assert.Contains("contextual Stamp(", combined);
        Assert.Contains("using [Moment]", combined);
        // The capability is not turned into a parameter
        Assert.DoesNotContain("Moment:", combined);
    }

    [Fact]
    public void ExtractFunction_NoCapabilityUse_StaysPure()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///ctx.trulic", ContextualModule);

        // Select just "order" on line 11 (cols 10-15): no capability touched
        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///ctx.trulic", 11, 10, 11, 15, "Identity");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var combined = string.Join("\n", outcome.Edits.Select(e => e.NewText));
        Assert.Contains("pure Identity(", combined);
        Assert.DoesNotContain("using [", combined);
    }

    private const string RejectingMatchModule = """
        module Ex.Risk

        error E {
          Bad
        }

        pure Risk(n: Integer): Integer
          rejects E
        {
          if (n < 0) {
            reject E.Bad
          }
          return n
        }

        pure Score(n: Integer): Integer
        {
          return match Risk(n) {
            E.Bad => 0
            value => value + 1
          }
        }
        """;

    [Fact]
    public void ExtractFunction_InARejectingMatchsSuccessArm_TakesTheBinderAtTheSuccessType()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///risk.trulic", RejectingMatchModule);

        // Select "value + 1" on line 20 (cols 14-22)
        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///risk.trulic", 20, 14, 20, 23, "Next");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        var combined = string.Join("\n", outcome.Edits.Select(e => e.NewText));
        Assert.Contains("pure Next(value: Integer)", combined);
        Assert.Contains("Next(value)", combined);
    }

    [Fact]
    public void ExtractFunction_NameConflict_Refused()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///body.trulic", BodyModule);

        // "Price" already exists in the module
        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///body.trulic", 6, 10, 6, 39, "Price");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.RenameConflict, outcome.Refusal.Code);
        Assert.Contains("Price", outcome.Refusal.Message);
    }

    [Fact]
    public void ExtractFunction_SelectionIsNotAnExpression_Refused()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///body.trulic", BodyModule);

        // Selecting the keyword "return" plus a fragment is not an expression
        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///body.trulic", 6, 3, 6, 18, "Broken");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.ExtractInvalidSelection, outcome.Refusal.Code);
    }

    [Fact]
    public void ExtractFunction_SelectionOutsideFunctionBody_Refused()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///body.trulic", BodyModule);

        // Line 1 is the module declaration
        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///body.trulic", 1, 1, 1, 10, "Nothing");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
        Assert.Equal(DiagnosticCodes.ExtractInvalidSelection, outcome.Refusal.Code);
    }

    [Theory]
    [InlineData(4, 9, 4, 14, true)]   // "n * 2" in the return statement
    [InlineData(7, 5, 7, 10, false)]  // "2 + 1" in the row, inside the body's braces but no statement
    public async Task ExtractFunction_IsOfferedOnlyInTheStatements(
        int line, int startCharacter, int endLine, int endCharacter, bool offered)
    {
        const string source = """
            module Ex.Verified

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "doubles" {
                (2 + 1) == 6
              }
            }
            """;
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///verified.trulic", source);
        var handler = new TrulicCodeActionHandler(workspace);

        var result = await handler.Handle(
            new Protocol.CodeActionParams
            {
                TextDocument = new Protocol.TextDocumentIdentifier { Uri = DocumentUri.From("file:///verified.trulic") },
                Range = new LspRange(new Protocol.Position(line, startCharacter), new Protocol.Position(endLine, endCharacter)),
                Context = new Protocol.CodeActionContext { Diagnostics = new Protocol.Container<LspDiagnostic>() },
            },
            CancellationToken.None);

        var titles = (result ?? new Protocol.CommandOrCodeActionContainer()).Where(item => item.IsCodeAction)
            .Select(item => item.CodeAction!.Title).ToList();
        Assert.Equal(offered, titles.Contains("Extract function from selection"));
    }

    [Theory]
    [InlineData("subtotal / taxRate", 16, 34, "Rational")]   // division is always Rational
    [InlineData("quantity + quantity", 16, 35, "Integer")]  // same-type arithmetic keeps the type
    [InlineData("taxRate - unitPrice", 16, 35, "Rational")]  // fractional arithmetic returns Rational
    public void ExtractFunction_ArithmeticInference_FullMapping(
        string expression, int startColumn, int endColumn, string expectedType)
    {
        Assert.True(endColumn > startColumn);
        // Select the whole expression independently of the legacy coordinate data.
        var source = "module Ex.Arith\n\n" +
            "pure Calc(quantity: Integer, unitPrice: Decimal, taxRate: Decimal, subtotal: Decimal): Decimal\n" +
            "{\n" +
            $"  let outcome = {expression};\n" +
            "  return outcome;\n" +
            "}\n";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///arith.trulic", source);

        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///arith.trulic", 5, 17, 5, 17 + expression.Length, "Helper");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var combined = string.Join("\n", outcome.Edits.Select(e => e.NewText));
        Assert.Contains($"): {expectedType}", combined);
    }

    [Fact]
    public void ExtractFunction_OutOfBoundsSelectionColumns_ClampedNotCrash()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///body.trulic", BodyModule);

        // End column far past the line end: clamped to the line's end, so the
        // selection is "subtotal + subtotal * taxRate" and its call replaces
        // exactly that text, with no exception
        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///body.trulic", 6, 10, 6, 999, "Clamped");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);
        var call = outcome.Edits[0];
        Assert.Equal((6, 10, 6, 39, "Clamped(subtotal, taxRate)"),
            (call.StartLine, call.StartColumn, call.EndLine, call.EndColumn, call.NewText));
    }

    [Fact]
    public void ExtractFunction_SelectionLinesOutsideDocument_RefusedNotCrash()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///body.trulic", BodyModule);

        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///body.trulic", 999, 1, 999, 10, "Outside");

        Assert.Null(outcome.Edits);
        Assert.NotNull(outcome.Refusal);
    }

    [Fact]
    public void ExtractFunction_MixedNumericArithmetic_ProducesRational()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///body.trulic", BodyModule);

        // Select "quantity * unitPrice" (Integer * Decimal) on line 5 (cols 18-38)
        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///body.trulic", 5, 18, 5, 38, "Subtotal");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var combined = string.Join("\n", outcome.Edits.Select(e => e.NewText));
        // Integer * Decimal computes an exact Rational result.
        Assert.Contains("): Rational", combined);
    }

    private const string SubstringParamsModule = """
        module Ex.Substr

        pure Calc(rate: Decimal, taxRate: Decimal): Decimal
        {
          return taxRate * rate
        }
        """;

    [Fact]
    public void ExtractFunction_ParameterNamesThatAreSubstrings_KeepSourceOrder()
    {
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument("file:///substr.trulic", SubstringParamsModule);

        // Select "taxRate * rate" on line 5 (cols 10-23): "taxRate" appears
        // first, and "rate" is a substring of it — ordering must follow the
        // AST, not text IndexOf
        var outcome = ExtractEngine.ExtractFunction(
            workspace, "file:///substr.trulic", 5, 10, 5, 24, "Combined");

        Assert.Null(outcome.Refusal);
        Assert.NotNull(outcome.Edits);

        var combined = string.Join("\n", outcome.Edits.Select(e => e.NewText));

        // Parameters and call arguments in source-appearance order
        Assert.Contains("Combined(taxRate: Decimal, rate: Decimal)", combined);
        Assert.Contains("Combined(taxRate, rate)", combined);
    }

    public static IEnumerable<object[]> RepeatedSelectionCells =>
        from pair in new[] { ("Integer", "Rational"), ("Rational", "Integer"), ("Rational", "Rational") }
        from whitespace in new[] { false, true }
        from parentheses in new[] { false, true }
        select new object[] { pair.Item1, pair.Item2, whitespace, parentheses };

    [Theory]
    [MemberData(nameof(RepeatedSelectionCells))]
    public void ExtractFunction_RepeatedText_SelectsWrittenScope(string first, string second, bool whitespace, bool parentheses)
    {
        var expression = parentheses ? "(x / 2)" : "x / 2";
        var source = $"module Ex.Scope\nunion Choice {{ First(Value: {first}), Second(Value: {second}) }}\n" +
            "pure F(p: Choice): Rational {\n  return match p {\n" +
            $"    First(x) => {expression}\n    Second(x) => {expression}\n  }};\n}}\n";
        const string uri = "file:///scope.trulic";
        var workspace = new TrulicWorkspace();
        workspace.OpenDocument(uri, source);
        var start = whitespace ? 17 : 18;
        var end = 18 + expression.Length;
        var outcome = ExtractEngine.ExtractFunction(workspace, uri, 6, start, 6, end, "Helper");
        Assert.Null(outcome.Refusal);
        var edits = Assert.IsAssignableFrom<IReadOnlyList<RangeEdit>>(outcome.Edits);
        Assert.Equal(2, edits.Count);
        Assert.Equal(new RangeEdit(uri, 6, start, 6, end, "Helper(x)"), edits[0]);
        Assert.Equal($"\npure Helper(x: {second}): Rational\n{{\n  return {(whitespace ? " " : "")}{expression}\n}}\n", edits[1].NewText);
        Assert.Equal(source.Replace($"Second(x) => {expression}", whitespace ? "Second(x) =>Helper(x)" : "Second(x) => Helper(x)") + edits[1].NewText,
            ApplyEdits(source, edits));
    }

    /// <summary>
    /// Applies range edits to source text (last edit first so positions stay
    /// valid), mirroring how an LSP client applies a WorkspaceEdit.
    /// </summary>
    /// <summary>Applies <paramref name="edits"/> as an editor does, which refuses edits that overlap.</summary>
    internal static string ApplyEdits(string source, IReadOnlyList<RangeEdit> edits)
    {
        var ordered = edits.OrderBy(e => (e.Uri, e.StartLine, e.StartColumn, e.EndLine, e.EndColumn)).ToList();
        for (var i = 1; i < ordered.Count; i++)
        {
            var (before, after) = (ordered[i - 1], ordered[i]);
            Assert.False(
                before.Uri == after.Uri && (after.StartLine, after.StartColumn).CompareTo((before.EndLine, before.EndColumn)) < 0,
                $"Overlapping edits: {before} and {after}");
        }

        var lines = source.Replace("\r\n", "\n").Split('\n').ToList();

        foreach (var edit in edits
            .OrderByDescending(e => e.StartLine)
            .ThenByDescending(e => e.StartColumn))
        {
            var prefix = edit.StartLine - 1 < lines.Count
                ? lines[edit.StartLine - 1][..Math.Min(edit.StartColumn - 1, lines[edit.StartLine - 1].Length)]
                : "";
            var suffixLineIndex = edit.EndLine - 1;
            var suffix = suffixLineIndex < lines.Count
                ? lines[suffixLineIndex][Math.Min(edit.EndColumn - 1, lines[suffixLineIndex].Length)..]
                : "";

            var replacementLines = (prefix + edit.NewText + suffix).Split('\n').ToList();

            var removeFrom = edit.StartLine - 1;
            var removeCount = Math.Min(edit.EndLine, lines.Count) - edit.StartLine + 1;
            lines.RemoveRange(removeFrom, Math.Max(0, removeCount));
            lines.InsertRange(removeFrom, replacementLines);
        }

        return string.Join("\n", lines);
    }
}
