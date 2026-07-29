using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #391 — undefined function/value references are diagnosed during semantic
/// analysis (TRULIC2002, previously emitted only by the LSP move refactor),
/// with Damerau-Levenshtein "did you mean?" suggestions; unknown member calls
/// (not intrinsics, not UFCS-resolvable) are diagnosed instead of passing
/// through to uncompilable C#.
/// </summary>
public class UndefinedReferenceAnalyzerTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return UndefinedReferenceAnalyzer.Analyze(module, symbols);
    }

    // =========================================================================
    // Undefined function references
    // =========================================================================

    [Fact]
    public void UndefinedFunctionCall_ProducesTRULIC2002_WithSuggestion()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Clamp(raw: Integer): Integer { return raw; }
            pure Use(x: Integer): Integer {
              return Clamps(x);
            }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("'Clamps'", error.Message);
        Assert.Contains("did you mean 'Clamp'?", error.Message);
        Assert.Equal(4, error.Location.Line);
        Assert.Equal(10, error.Location.Column);
    }

    [Fact]
    public void UndefinedFunctionCall_NoCloseName_NoSuggestion()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Use(x: Integer): Integer {
              return Zzzzqqq(x);
            }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'Zzzzqqq'", error.Message);
        Assert.DoesNotContain("did you mean", error.Message);
    }

    [Fact]
    public void KnownFunctionCall_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Clamp(raw: Integer): Integer { return raw; }
            pure Use(x: Integer): Integer {
              return Clamp(x);
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void NfdReference_ToNfcDeclaration_Resolves()
    {
        // #579: identifiers are NFC-normalized at lex time, so a function
        // declared with a precomposed "Caf\u00e9" (NFC) and referenced with the
        // decomposed spelling (NFD, e + combining U+0301 — editors differ)
        // is ONE symbol, not a baffling undefined-symbol error between two
        // visually identical names.
        var diags = Analyze("module Test.Undef\n"
            + "pure Caf\u00e9(raw: Integer): Integer { return raw; }\n"
            + "pure Use(x: Integer): Integer {\n"
            + "  return Cafe\u0301(x);\n"
            + "}\n");
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void NfcReference_ToNfdDeclaration_Resolves()
    {
        // The mirror direction: declared NFD, referenced NFC.
        var diags = Analyze("module Test.Undef\n"
            + "pure Cafe\u0301(raw: Integer): Integer { return raw; }\n"
            + "pure Use(x: Integer): Integer {\n"
            + "  return Caf\u00e9(x);\n"
            + "}\n");
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void BareErrorVariantConstructorCall_NoDiagnostic()
    {
        // Alias checks construct rejection variants bare (`InvalidUserId(...)`),
        // so variant names must resolve as call targets.
        var diags = Analyze("""
            module Test.Undef
            error UserError { InvalidUserId(Reason: String) }
            type UserId: String
              check value.length > 0 rejects InvalidUserId("User ID cannot be empty")
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    // =========================================================================
    // Undefined value references
    // =========================================================================

    [Fact]
    public void TypoedParameterReference_ProducesTRULIC2002_WithSuggestion()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Double(total: Integer): Integer {
              return totall + totall;
            }
            """);
        var errors = diags.Where(d => d.Code == DiagnosticCodes.UndefinedSymbol).ToList();
        Assert.Equal(2, errors.Count);
        Assert.All(errors, e =>
        {
            Assert.Contains("'totall'", e.Message);
            Assert.Contains("did you mean 'total'?", e.Message);
            Assert.Equal(3, e.Location.Line);
        });
    }

    [Fact]
    public void TypoedMemberAccessRoot_ProducesTRULIC2002()
    {
        var diags = Analyze("""
            module Test.Undef
            shape Order { Total: Decimal }
            pure Total(order: Order): Decimal {
              return orderr.Total;
            }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'orderr'", error.Message);
        Assert.Contains("did you mean 'order'?", error.Message);
    }

    [Fact]
    public void LetBindingAndLambdaParam_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Sum(items: List<Integer>): List<Integer> {
              let doubled = items.map(i => i + i);
              return doubled;
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void MatchPatternBindings_InArmBodyAndGuard_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Undef
            union Outcome { Ok(Score: Integer), Failed(Reason: String) }
            pure Describe(o: Outcome): String {
              return match o {
                Ok(score) when score > 0 => "positive"
                Ok(score) => "zero"
                Failed(reason) => reason
              };
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact(Skip = "Requires #594: expression-shaped match arm bodies are never walked")]
    public void UndefinedName_InExpressionShapedArmBody_ProducesTRULIC2002()
    {
        // Walk has no ExprStatement/Return/Let/Reject/Emit case — those live in
        // WalkStatement — so an arm whose body is an EXPRESSION is never
        // effectively checked and this yields zero diagnostics today. The
        // block-bodied spelling of the same arm IS checked, so the two
        // spellings disagree. Filed as #594 rather than fixed here: turning the
        // check on lights up a body position never checked before, corpus-wide,
        // as a hard error.
        var diags = Analyze("""
            module Test.Undef
            union Shape { Circle(Radius: Integer), Point }
            pure A(s: Shape): Integer {
              return match s {
                Point => zzzUndefinedInArmBody
                _ => 0
              };
            }
            """);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void NamedRecordPatternBindings_InArmGuardAndBlockBody_NoDiagnostic()
    {
        // ADR-0013's named-record destructure binds payload values exactly as
        // the positional form does — `Rect { Width: w }` binds `w`. The binder
        // (ExpressionTypes.ArmBoundNames) has always known that; this analyzer
        // re-derived the bindings and handled only the positional form, so the
        // named form's bindings were invisible and every use raised a false
        // TRULIC2002 (#586).
        //
        // Both halves are load-bearing, which took care to arrange. The GUARD
        // half always was: a two-field variant CANNOT be destructured
        // positionally (TRULIC2067), so the named form is the only way to guard
        // over its payload. The BODY half was NOT — an expression-shaped arm
        // body is never walked (#594), so a binding used there would have
        // produced no diagnostic either way and the assertion passed
        // vacuously. The bodies below are therefore BLOCKS, which do route
        // through WalkStatement and would report an unbound `w` / `h` / `r`.
        var diags = Analyze("""
            module Test.Undef
            union Shape { Circle(Radius: Integer), Rect(Width: Integer, Height: Integer) }
            pure Describe(s: Shape): Integer {
              match s {
                Rect { Width: w, Height: h } when h > w => {
                  return h - w;
                }
                Rect { Width: w, Height: h } => {
                  return w * h;
                }
                Circle { Radius: r } => {
                  return r;
                }
              };
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void TableRowPatternBindings_InRowResult_NoDiagnostic()
    {
        // A `table` row destructures with the same pattern grammar a match arm
        // uses, and the emitted switch binds the payload identically — but the
        // analyzer's TableExpr case skipped row-pattern bindings outright, on
        // the stated assumption that "row patterns are literals / comparison
        // predicates over the inputs, not value references". Variant
        // destructuring falsifies that, so `r` raised a false TRULIC2002 and
        // analysis alone blocked a feature codegen handles correctly (#586).
        var diags = Analyze("""
            module Test.Undef
            union Shape { Circle(Radius: Integer), Rect(Width: Integer, Height: Integer), Point }
            pure Score(s: Shape, urgent: Boolean): Integer {
              return table (s, urgent) {
                (Circle(r), true) => r * 2
                (Circle(r), false) => r
                (Rect { Width: w, Height: h }, _) => w * h
                (_, _) => 0
              };
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void UndefinedName_InTableRowResult_StillProducesTRULIC2002()
    {
        // Widening the row scope to the pattern's bindings must not switch the
        // row-result check off: a name no column pattern bound is still
        // undefined, and each column contributes only its own bindings.
        var diags = Analyze("""
            module Test.Undef
            union Shape { Circle(Radius: Integer), Point }
            pure Score(s: Shape, urgent: Boolean): Integer {
              return table (s, urgent) {
                (Circle(r), true) => r + depth
                (_, _) => 0
              };
            }
            """);

        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'depth'", error.Message);
        Assert.Equal(5, error.Location.Line);
        Assert.Equal(30, error.Location.Column);
    }

    [Fact]
    public void TableRowBinding_DoesNotLeakIntoAnotherRow()
    {
        // Row scopes are per-row: `r` bound by row 1's pattern must not make
        // row 2's use of `r` resolve. Without this the fix would trade a false
        // negative for a false positive-free-but-wrong scope.
        var diags = Analyze("""
            module Test.Undef
            union Shape { Circle(Radius: Integer), Point }
            pure Score(s: Shape, urgent: Boolean): Integer {
              return table (s, urgent) {
                (Circle(r), true) => r
                (Point, false) => r
                (_, _) => 0
              };
            }
            """);

        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'r'", error.Message);
        Assert.Equal(6, error.Location.Line);
    }

    [Fact]
    public void UndefinedName_InNamedRecordArmGuard_StillProducesTRULIC2002()
    {
        // The fix must widen the arm scope to the pattern's bindings, not switch
        // the guard off: a name the pattern did not bind is still undefined.
        var diags = Analyze("""
            module Test.Undef
            union Shape { Rect(Width: Integer, Height: Integer) }
            pure Describe(s: Shape): String {
              return match s {
                Rect { Width: w, Height: _ } when depth > w => "deep"
                _ => "flat"
              };
            }
            """);

        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'depth'", error.Message);
        Assert.Equal(5, error.Location.Line);
        Assert.Equal(39, error.Location.Column);
    }

    [Fact]
    public void CapabilityReference_InContextualFunction_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Undef
            shape Stamp { At: DateTime }
            contextual MakeStamp(): Stamp
              using [Moment]
            {
              return Stamp { At: Moment };
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void UndefinedValue_InFunctionCheckClause_ProducesTRULIC2002()
    {
        var diags = Analyze("""
            module Test.Undef
            error Limits { TooBig }
            pure Guard(amount: Integer): Integer
              check amuont > 0 rejects Limits.TooBig
            { return amount; }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'amuont'", error.Message);
        Assert.Contains("did you mean 'amount'?", error.Message);
        Assert.Equal(4, error.Location.Line);
    }

    // =========================================================================
    // Shape / entity scopes: checks, transitions
    // =========================================================================

    [Fact]
    public void ShapeCheck_FieldReferences_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Undef
            error Bad { Negative }
            shape Account {
              Balance: Decimal
              check Balance >= 0.0 rejects Bad.Negative
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void TransitionCheck_FieldParamAndCapabilityReferences_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Undef
            union Status { Draft, Paid }
            error PayError { Wrong(Expected: Decimal, Received: Decimal) }
            shape Order {
              Status: Status
              Total: Decimal
              At: Option<DateTime>
              transitions on Status {
                using [Moment]
                Pay(amount: Decimal) {
                  Draft => Paid
                    check amount == Total rejects PayError.Wrong(Total, amount)
                    with { At: Some(Moment) }
                }
              }
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void TransitionCheck_TypoedFieldReference_ProducesTRULIC2002()
    {
        var diags = Analyze("""
            module Test.Undef
            union Status { Draft, Paid }
            error PayError { Wrong }
            shape Order {
              Status: Status
              Total: Decimal
              transitions on Status {
                Pay(amount: Decimal) {
                  Draft => Paid
                    check amount == Totall rejects PayError.Wrong
                }
              }
            }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'Totall'", error.Message);
        Assert.Contains("did you mean 'Total'?", error.Message);
        Assert.Equal(10, error.Location.Line);
    }

    // =========================================================================
    // Projection scopes
    // =========================================================================

    [Fact]
    public void ProjectionHandler_StateAndBinding_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Undef
            union Evt { Bump(By: Integer) }
            shape Counter { Count: Integer }
            projection Counter handles Evt {
              init { Count: 0, }
              when Bump(evt) {
                return state with { Count: state.Count + evt.By };
              }
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void ProjectionHandler_TypoedBinding_ProducesTRULIC2002()
    {
        var diags = Analyze("""
            module Test.Undef
            union Evt { Bump(By: Integer) }
            shape Counter { Count: Integer }
            projection Counter handles Evt {
              init { Count: 0, }
              when Bump(evt) {
                return state with { Count: state.Count + evnt.By };
              }
            }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'evnt'", error.Message);
        Assert.Contains("did you mean 'evt'?", error.Message);
    }

    // =========================================================================
    // Unknown member calls
    // =========================================================================

    [Fact]
    public void LinqStyleMemberCall_ProducesTRULIC2002_WithIntrinsicSuggestion()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Names(items: List<String>): List<String> {
              return items.Select(i => i);
            }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'Select'", error.Message);
        Assert.Contains("did you mean 'map'?", error.Message);
        Assert.Equal(3, error.Location.Line);
    }

    [Theory]
    [InlineData("Where", "filter")]
    [InlineData("Aggregate", "fold")]
    [InlineData("First", "head")]
    [InlineData("OrderBy", "sort")]
    public void KnownLinqSynonyms_SuggestTheTrulicIntrinsic(string linqName, string intrinsic)
    {
        var diags = Analyze($$"""
            module Test.Undef
            pure Use(items: List<String>): List<String> {
              return items.{{linqName}}(i => i);
            }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains($"'{linqName}'", error.Message);
        Assert.Contains($"did you mean '{intrinsic}'?", error.Message);
    }

    [Fact]
    public void TypoedIntrinsicMemberCall_SuggestsByEditDistance()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Use(items: List<String>): List<String> {
              return items.mapp(i => i);
            }
            """);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains("'mapp'", error.Message);
        Assert.Contains("did you mean 'map'?", error.Message);
    }

    [Fact]
    public void IntrinsicMemberCall_NoDiagnostic()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Use(items: List<Integer>): List<Integer> {
              return items.filter(i => i > 0).map(i => i + 1);
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void UfcsMemberCall_ToKnownFunction_NoDiagnostic()
    {
        // UFCS lowering may fail to type the receiver, leaving the member call
        // in place — a member name that resolves to a known function is not an
        // unknown member.
        var diags = Analyze("""
            module Test.Undef
            pure Clamp(raw: Integer, lo: Integer, hi: Integer): Integer { return raw; }
            pure Use(x: Integer): Integer {
              return x.Clamp(0, 10);
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void QualifiedConstructorCall_NoDiagnostic()
    {
        // Money.FromString(...)-style qualified calls are extern boundary
        // constructors, not member calls on a value.
        var diags = Analyze("""
            module Test.Undef
            pure Use(raw: String): Decimal {
              return Money.FromString(raw);
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void PropertyStyleMemberAccess_NoDiagnostic()
    {
        // `.length` is a property access, not a call — member names are only
        // validated in call position.
        var diags = Analyze("""
            module Test.Undef
            pure Count(items: List<Integer>): Integer {
              return items.length;
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    // =========================================================================
    // All errors reported / full pipeline
    // =========================================================================

    [Fact]
    public void MultipleUndefinedReferences_AllReported()
    {
        var diags = Analyze("""
            module Test.Undef
            pure Clamp(raw: Integer): Integer { return raw; }
            pure Use(total: Integer): Integer {
              let a = Clamps(total);
              let b = totall;
              return a + b + missing;
            }
            """);
        var errors = diags.Where(d => d.Code == DiagnosticCodes.UndefinedSymbol).ToList();
        Assert.Equal(3, errors.Count);
        Assert.Contains(errors, e => e.Message.Contains("'Clamps'") && e.Location.Line == 4);
        Assert.Contains(errors, e => e.Message.Contains("'totall'") && e.Location.Line == 5);
        Assert.Contains(errors, e => e.Message.Contains("'missing'") && e.Location.Line == 6);
    }

    [Fact]
    public void UndefinedReference_SurfacedBySemanticAnalyzer()
    {
        var module = TrulicParser.Parse("""
            module Test.Undef
            pure Use(x: Integer): Integer {
              return Clamps(x);
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.Contains(result.Diagnostics, d =>
            d.Code == DiagnosticCodes.UndefinedSymbol &&
            d.Message.Contains("'Clamps'") &&
            d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void ImportedFunction_NoDiagnostic()
    {
        var shared = TrulicParser.Parse("""
            module Test.Shared
            pure Clamp(raw: Integer): Integer { return raw; }
            """);
        var consumer = TrulicParser.Parse("""
            module Test.Consumer
            import Test.Shared
            pure Use(x: Integer): Integer {
              return Clamp(x);
            }
            """);
        var result = SemanticAnalyzer.Analyze([shared, consumer]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }

    [Fact]
    public void VerifyBlocks_AreNotWalked()
    {
        // Verify rows have their own scoping (subject fields, example refs);
        // they are outside this analyzer's contract.
        var diags = Analyze("""
            module Test.Undef
            pure Double(n: Integer): Integer
              verify "doubles" {
                (2) == 4
              }
            { return n + n; }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }
}
