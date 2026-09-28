using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Unit tests for the valid-input miscompiles of #465, #502, #359 and the
/// codegen half of #471: each test pins the emitted C# fragment.
/// The E2E companions in <c>CodeGenCompilationTests</c> feed the same
/// sources through Roslyn; the round-trip companions in
/// <c>EmittedCodeExecutionTests</c> execute them.
/// </summary>
public class EmitterCorrectnessTests
{
    private static string Emit(string source)
    {
        var module = TrulicParser.Parse(source);
        return string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));
    }

    // =========================================================================
    // #465 — qualified variant patterns
    // =========================================================================

    [Fact]
    public void QualifiedVariantPattern_RoutesThroughVariantsBackingType()
    {
        // `Status.Draft` in a match arm names the static factory member — a
        // value, not a type — so the emitted pattern must target the nested
        // backing record `Status.Variants.Draft` (CS0150 otherwise).
        var code = Emit("""
            module Test.Pat

            union Status {
              Draft
              Live
            }

            pure Describe(s: Status): Integer {
              return match s {
                Status.Draft => 0
                Status.Live => 1
              };
            }
            """);

        Assert.Contains("Status.Variants.Draft", code);
        Assert.Contains("Status.Variants.Live", code);
        Assert.DoesNotContain("case Status.Draft ", code);
    }

    // =========================================================================
    // #465 — unique `__seqN` temps
    // =========================================================================

    [Fact]
    public void TwoHeadCallsInOneStatement_GetDistinctSeqTemps()
    {
        var code = Emit("""
            module Test.Seq

            pure BothPresent(a: List<Integer>, b: List<Integer>): Boolean {
              return a.head() == b.head();
            }
            """);

        Assert.Contains("__seq0", code);
        Assert.Contains("__seq1", code);
    }

    // =========================================================================
    // #465 — 64-bit integer literals
    // =========================================================================

    [Fact]
    public void IntegerLiteral_AboveIntRange_GetsLSuffix()
    {
        // A bare literal above int.MaxValue infers uint/long in C#; under
        // `var` + `checked` arithmetic that breaks against long operands.
        var code = Emit("""
            module Test.Lit

            pure Big(): Integer {
              let x = 3000000000;
              return x;
            }
            """);

        Assert.Contains("3000000000L", code);
    }

    [Fact]
    public void IntegerLiteral_WithinIntRange_StaysBare()
    {
        // Small literals stay width-adaptive: they widen to long implicitly
        // in an Integer context and still fit an Int32 context.
        var code = Emit("""
            module Test.Lit

            pure Small(x: Int32): Int32 {
              return x + 1;
            }
            """);

        Assert.Contains("x + 1", code);
        Assert.DoesNotContain("1L", code);
    }

    // =========================================================================
    // #465 — string escapes: U+2028 / U+2029 / U+0085
    // =========================================================================

    [Theory]
    [InlineData('\u2028', "\\u2028")]
    [InlineData('\u2029', "\\u2029")]
    [InlineData('\u0085', "\\u0085")]
    public void LineSeparators_AreEscapedInStringLiterals(char ch, string expectedEscape)
    {
        Assert.Equal($"a{expectedEscape}b", CommonEmitter.EscapeStringLiteral($"a{ch}b"));
    }

    // =========================================================================
    // #502 — `with` as a binary operand
    // =========================================================================

    [Fact]
    public void WithExpression_AsBinaryOperand_IsParenthesized()
    {
        // Trulic's `with` suffix binds loosest, so the with-as-operand form is
        // written with source parens: `q == (p with { X: 1 })`. C#'s `with`
        // also binds looser than `==`, so re-emitting the operand bare —
        // `q == p with {…}` — silently regroups to `(q == p) with {…}`
        // (CS0117 on bool). The emitted with-expression must keep its parens.
        var code = Emit("""
            module Test.WithExpr

            shape Pt {
              X: Integer
            }

            pure Same(p: Pt, q: Pt): Boolean {
              return q == (p with { X: 1 });
            }
            """);

        Assert.Contains("(p with { X = 1 })", code);
        Assert.DoesNotContain("q == p with", code);
    }

    // =========================================================================
    // #502 — empty and typed list literals
    // =========================================================================

    [Fact]
    public void EmptyListLiteral_InReturnPosition_EmitsTypedOf()
    {
        var code = Emit("""
            module Test.Lists

            pure NoItems(): List<Integer> {
              return [];
            }
            """);

        Assert.Contains("TrulicList.Of<long>()", code);
    }

    [Fact]
    public void ListLiteral_AgainstDeclaredList_EmitsDeclaredElementWidth()
    {
        // Bare int elements would infer TrulicList<int>, which does not
        // convert to the declared TrulicList<long>.
        var code = Emit("""
            module Test.Lists

            pure Items(): List<Integer> {
              return [1, 2, 3];
            }
            """);

        Assert.Contains("TrulicList.Of<long>(1, 2, 3)", code);
    }

    [Fact]
    public void AnnotatedLet_EmptyListLiteral_EmitsTypedOf()
    {
        var code = Emit("""
            module Test.Lists

            pure Count(): Integer {
              let xs: List<String> = [];
              return 0;
            }
            """);

        Assert.Contains("TrulicList.Of<string>()", code);
    }

    // =========================================================================
    // #502 — construct-field coercion (+ #471 invariant culture)
    // =========================================================================

    [Fact]
    public void ConstructExpression_CoercesFieldValues_ToDeclaredTypes()
    {
        var code = Emit("""
            module Test.Construct

            shape Blob {
              Data: Bytes
              At: Instant
            }

            pure Make(): Blob {
              return Blob { Data: [0x01, 0x02], At: "2024-01-01T00:00:00Z" };
            }
            """);

        Assert.Contains("new byte[] { 0x01, 0x02 }", code);
        // The styles are part of the coercion, not decoration (#724): the
        // literal has already been refused unless it carries its own offset, so
        // `AssumeUniversal` never applies, and `AdjustToUniversal` puts the
        // value at offset zero — where every generated ingress puts one. The
        // styles come from HostInstantFormats rather than being spelled again:
        // this side is the OWNER, the other is the emitter's output, so the
        // assertion still fails if the emitter stops passing them.
        Assert.Contains(
            "global::System.DateTimeOffset.Parse(\"2024-01-01T00:00:00Z\", "
            + "global::System.Globalization.CultureInfo.InvariantCulture, "
            + "global::System.Globalization.DateTimeStyles.AllowWhiteSpaces | "
            + "global::System.Globalization.DateTimeStyles.AdjustToUniversal | "
            + "global::System.Globalization.DateTimeStyles.AssumeUniversal)",
            code);
    }

    [Fact]
    public void EmittedDateParsing_IsCultureInvariant()
    {
        // #471 (codegen half): every emitted *.Parse of a date/time literal
        // carries InvariantCulture so the same source produces the same
        // instant on every machine locale.
        var code = Emit("""
            module Test.Dates

            shape Window {
              From: Date
              At: Time
            }

            pure Make(): Window {
              return Window { From: "2024-01-01", At: "12:30:00" };
            }
            """);

        Assert.Contains(
            "global::System.DateOnly.Parse(\"2024-01-01\", global::System.Globalization.CultureInfo.InvariantCulture)", code);
        Assert.Contains(
            "global::System.TimeOnly.Parse(\"12:30:00\", global::System.Globalization.CultureInfo.InvariantCulture)", code);
    }

    // =========================================================================
    // #502 — projection init coercion and `reject` in a projection handler
    // =========================================================================

    [Fact]
    public void ProjectionInit_CoercesFieldValues_ToStateFieldTypes()
    {
        var code = Emit("""
            module Test.Proj

            union AccountEvent {
              Opened(At: Instant)
            }

            shape Activity {
              LastAt: Instant
            }

            projection Activity handles AccountEvent {
              init {
                LastAt: "2024-01-01T00:00:00Z",
              }

              when Opened(evt) {
                return state with { LastAt: evt.At };
              }
            }
            """);

        Assert.Contains(
            "global::System.DateTimeOffset.Parse(\"2024-01-01T00:00:00Z\", "
            + "global::System.Globalization.CultureInfo.InvariantCulture, "
            + "global::System.Globalization.DateTimeStyles.AllowWhiteSpaces | "
            + "global::System.Globalization.DateTimeStyles.AdjustToUniversal | "
            + "global::System.Globalization.DateTimeStyles.AssumeUniversal)",
            code);
    }

    [Fact]
    public void RejectInProjectionHandler_EmitsThrowStatement_NotReturnThrow()
    {
        // A projection handler has no Result context, so `reject` falls back
        // to a thrown exception; `return throw …` is not C# (CS8115).
        var code = Emit("""
            module Test.Proj

            error FeedError {
              Corrupt
            }

            union AccountEvent {
              Opened(At: Instant)
            }

            shape Activity {
              Count: Integer
            }

            projection Activity handles AccountEvent {
              init {
                Count: 0,
              }

              when Opened(evt) {
                reject FeedError.Corrupt;
              }
            }
            """);

        Assert.DoesNotContain("return throw", code);
        Assert.Contains("throw new global::System.InvalidOperationException", code);
    }

    // =========================================================================
    // #502 — parameterized field tags
    // =========================================================================

    [Fact]
    public void ParameterizedFieldTag_EmitsPositionalConstructorArgs()
    {
        // The tag attribute declares a primary constructor with get-only
        // properties — named `X = v` args targeted the properties (CS0617).
        var code = Emit("""
            module Test.Tags

            tag Owner {
              Team: String
              Tier: Integer
            }

            shape Payment {
              @Owner(Team: "Payments", Tier: 1)
              Amount: Decimal
            }
            """);

        Assert.Contains("[property: OwnerAttribute(\"Payments\", 1)]", code);
        Assert.DoesNotContain("Team = ", code);
    }

    [Fact]
    public void ParameterizedFieldTag_ArgsReorderToDeclarationOrder()
    {
        // Positional ctor args must follow the tag's field declaration order,
        // not the application's spelling order.
        var code = Emit("""
            module Test.Tags

            tag Owner {
              Team: String
              Tier: Integer
            }

            shape Payment {
              @Owner(Tier: 2, Team: "Risk")
              Amount: Decimal
            }
            """);

        Assert.Contains("[property: OwnerAttribute(\"Risk\", 2)]", code);
    }

    // =========================================================================
    // #359 — `rounded … to 0` respects the typed result context
    // =========================================================================

    [Fact]
    public void RoundedToZero_InInt32ReturnContext_CastsToInt()
    {
        var code = Emit("""
            module Test.Rounding

            pure Pages(x: Int32, y: Int32): Int32 {
              return x / y rounded Ceiling to 0;
            }
            """);

        Assert.Contains("(int)global::Trulic.Runtime.TrulicMath.Round", code);
        Assert.DoesNotContain("(long)global::Trulic.Runtime.TrulicMath.Round", code);
    }

    [Fact]
    public void RoundedToZero_InAnnotatedInt32Let_CastsToInt()
    {
        // The let annotation is the typed context — even inside a function
        // whose own return width is 64-bit.
        var code = Emit("""
            module Test.Rounding

            pure Pages(x: Int32, y: Int32): Integer {
              let pages: Int32 = x / y rounded Ceiling to 0;
              return pages;
            }
            """);

        Assert.Contains("int pages = (int)global::Trulic.Runtime.TrulicMath.Round", code);
    }

    [Fact]
    public void RoundedToZero_InIntegerContext_KeepsLongCast()
    {
        var code = Emit("""
            module Test.Rounding

            pure Pages(x: Integer, y: Integer): Integer {
              return x / y rounded Ceiling to 0;
            }
            """);

        Assert.Contains("(long)global::Trulic.Runtime.TrulicMath.Round", code);
    }
}
