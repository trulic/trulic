using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class ExpressionEmitterTests
{
    [Theory]
    [InlineData("value.slice(0, 1)", "value.slice(0, 1)")]
    [InlineData("value.last", "value.last")]
    public void TypedIntrinsicWithoutAReceiverFact_RemainsVerbatim(string source, string expected)
    {
        Assert.Equal(expected, ExpressionEmitter.Emit(TrulicParser.ParseExpression(source)));
    }

    /// <summary>
    /// A member name the emitter writes as written is escaped when it is a C#
    /// keyword, so the generated file always parses (#830). An intrinsic name
    /// outside a call target never reaches that lowering: analysis lowers or
    /// refuses it first, so the emitter fails loudly (#1036 U2).
    /// </summary>
    [Fact]
    public void AVerbatimMemberThatIsACSharpKeyword_IsEscaped()
    {
        Assert.Equal("value.@in(zone)", ExpressionEmitter.Emit(TrulicParser.ParseExpression("value.in(zone)")));
        var loud = Assert.Throws<UnlowerableMemberException>(
            () => ExpressionEmitter.Emit(TrulicParser.ParseExpression("value.in")));
        Assert.Equal(
            "Intrinsic member 'in' reached the verbatim member lowering; every intrinsic lowers through its owner or is refused in analysis (#1036).",
            loud.Message);
        Assert.Equal(
            "value.@event",
            ExpressionEmitter.Emit(new QualifiedIdentifierExpr(["value", "event"], new SourceLocation(1, 1))));
    }

    /// <summary>
    /// Every segment of a qualified path is a member access, whatever the
    /// path's root (#823, #809). A zero-argument intrinsic lowers at any
    /// position, as it does on a value.
    /// </summary>
    [Theory]
    [InlineData(new[] { "Zone", "Utc", "text", "length" },
        "global::Trulic.Runtime.TrulicString.Length(global::Trulic.Runtime.TrulicText.Of(global::Trulic.Runtime.Zone.Utc))")]
    [InlineData(new[] { "Subject", "Sample", "Label", "length" },
        "global::Trulic.Runtime.TrulicString.Length(Subject.Sample.Label)")]
    [InlineData(new[] { "Subject", "Sample", "Label", "reverse" },
        "global::Trulic.Runtime.TrulicSequence.Reverse(Subject.Sample.Label)")]
    public void EverySegmentOfAPath_LowersAsAMemberAccess(string[] parts, string expected)
    {
        Assert.Equal(expected, ExpressionEmitter.Emit(new QualifiedIdentifierExpr(parts, new SourceLocation(1, 1))));
    }

    /// <summary>
    /// The call form of a zero-argument intrinsic at the end of a path lowers
    /// as its parenless form does, as <c>s.reverse()</c> does on a value
    /// (#1036). <c>head</c> and <c>firstOrNone</c> have a signature (#1081),
    /// so they lower from the binder's receiver type, which this altitude does
    /// not have; <c>PathSegmentLoweringTests</c> runs their call form.
    /// </summary>
    [Theory]
    [InlineData("Subject.Sample.Label.reverse")]
    [InlineData("Subject.Sample.Label.length")]
    [InlineData("Zone.Utc.text.reverse")]
    public void TheCallFormOfAZeroArityMemberOnAPath_LowersAsItsParenlessForm(string path)
    {
        static string Normalised(string emitted) =>
            System.Text.RegularExpressions.Regex.Replace(emitted, "__seq[0-9]+", "__seq");

        Assert.Equal(
            Normalised(ExpressionEmitter.Emit(TrulicParser.ParseExpression(path))),
            Normalised(ExpressionEmitter.Emit(TrulicParser.ParseExpression(path + "()"))));
    }

    private static string EmitFunction(string body)
    {
        var source = $$"""
            module Test.Expr
            pure Fn(x: Integer): Integer
            {
              {{body}}
            }
            """;
        var module = TrulicParser.Parse(source);
        return string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));
    }

    private static string EmitBytesBody(string body)
    {
        var source = $$"""
            module Test.Expr
            pure Fn(): Bytes
            {
              {{body}}
            }
            """;
        var module = TrulicParser.Parse(source);
        return string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));
    }

    [Fact]
    public void BytesEmpty_EmitsTheRuntimeEmptyValue()
    {
        Assert.Contains("TrulicBytes.Empty", EmitBytesBody("return Bytes.Empty;"));
    }

    [Fact]
    public void BytesFromHex_EmitsTheRuntimeHexDecoder()
    {
        Assert.Contains("TrulicBytes.FromHex(\"abcd\")", EmitBytesBody("return Bytes.FromHex(\"abcd\");"));
    }

    [Fact]
    public void BytesFromString_EmitsTheRuntimeUtf8Encoder()
    {
        Assert.Contains("TrulicBytes.FromUtf8(\"abc\")", EmitBytesBody("return Bytes.FromString(\"abc\");"));
    }

    [Fact]
    public void ListRepeat_EmitsTrulicListRepeat()
    {
        var source = """
            module Test.Expr
            pure Fn(n: Integer): List<Decimal>
            {
              return List.Repeat(1.0, n);
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("TrulicList.Repeat<decimal>(1.0m, n)", code);
    }

    [Fact]
    public void Division_EmitsRealDecimalDivision()
    {
        // Trulic `/` is always real (Decimal) division: the left operand is cast
        // so C# never performs integer division. #531: a Decimal result narrowed
        // to an integer position is refused by the analyzer, so this cast form is
        // the sole `/` emit — it is not conditioned on operand types.
        var source = """
            module Test.Expr
            pure Ratio(a: Integer, b: Integer): Decimal
            { return a / b; }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("((decimal)(a) / (b))", code);
    }

    [Fact]
    public void StringLiteral_EmitsQuotedString()
    {
        var source = """
            module Test.Expr
            pure Fn(x: String): String
            {
              return "hello";
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("\"hello\"", code);
    }

    [Fact]
    public void IntegerLiteral_EmitsNumber()
    {
        var code = EmitFunction("return 42;");

        Assert.Contains("42", code);
    }

    [Theory]
    [InlineData("return x + x;", "checked(x + x)")]
    [InlineData("return x - x;", "checked(x - x)")]
    [InlineData("return x * x;", "checked(x * x)")]
    public void IntegerArithmetic_IsGuardedWithChecked(string body, string expected)
    {
        // Overflow must throw, not silently wrap (the "guarded arithmetic"
        // contract). The `/` operator is excluded — it is real (decimal) division.
        Assert.Contains(expected, EmitFunction(body));
    }

    [Fact]
    public void UnaryNegation_IsGuardedWithChecked()
    {
        Assert.Contains("checked(-(x))", EmitFunction("return -x;"));
    }

    [Fact]
    public void DecimalLiteral_EmitsMSuffix()
    {
        var source = """
            module Test.Expr
            pure Fn(x: Decimal): Decimal
            {
              return 3.14;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("3.14m", code);
    }

    // ---- Decorated division (rounded) emission -----------------------------

    private static string EmitRoundedBody(string returnType, string body)
    {
        var source = $$"""
            module Test.Expr
            pure Fn(x: Integer, y: Integer): {{returnType}}
            {
              {{body}}
            }
            """;
        var module = TrulicParser.Parse(source);
        return string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));
    }

    [Theory]
    [InlineData("HalfUp")]
    [InlineData("HalfEven")]
    [InlineData("HalfDown")]
    [InlineData("Truncate")]
    [InlineData("Floor")]
    [InlineData("Ceiling")]
    [InlineData("Away")]
    public void RoundedDivision_EveryMode_EmitsRunnableCall(string mode)
    {
        var code = EmitRoundedBody("Decimal", $"return x / y rounded {mode} to 2;");

        // An unmapped mode would emit a `/* Mode */` comment in place of the
        // rounding argument, producing C# that does not compile. Every mode
        // must route through the runtime helper.
        Assert.Contains($"global::Trulic.Runtime.TrulicMath.Round(((decimal)(x) / (y)), 2, global::Trulic.Runtime.TrulicRounding.{mode})", code);
        Assert.DoesNotContain("/*", code);
    }

    [Fact]
    public void RoundedDivision_ToZero_CastsToIntegerType()
    {
        // `to 0` yields a whole number usable where an Integer is expected.
        var code = EmitRoundedBody("Integer", "return x / y rounded Ceiling to 0;");

        Assert.Contains("(long)global::Trulic.Runtime.TrulicMath.Round(((decimal)(x) / (y)), 0, global::Trulic.Runtime.TrulicRounding.Ceiling)", code);
    }

    [Fact]
    public void RoundedDivision_ToZero_InInt32Function_CastsToInt()
    {
        // #359: the whole-number cast follows the function's integer return
        // width, so an Int32 result emits `(int)`, not a hard-coded `(long)`.
        var code = EmitRoundedBody("Int32", "return x / y rounded Ceiling to 0;");

        Assert.Contains("(int)global::Trulic.Runtime.TrulicMath.Round(((decimal)(x) / (y)), 0, global::Trulic.Runtime.TrulicRounding.Ceiling)", code);
        Assert.DoesNotContain("(long)TrulicMath.Round", code);
    }

    [Fact]
    public void RoundedDivision_ToNonZero_StaysDecimal()
    {
        // `to N` (N > 0) is a Decimal: no integer cast, scale preserved.
        var code = EmitRoundedBody("Decimal", "return x / y rounded HalfUp to 4;");

        Assert.Contains("global::Trulic.Runtime.TrulicMath.Round(((decimal)(x) / (y)), 4, global::Trulic.Runtime.TrulicRounding.HalfUp)", code);
        Assert.DoesNotContain("(long)TrulicMath.Round", code);
    }

    [Fact]
    public void RoundedDivision_ByIncrement_EmitsRoundToIncrement()
    {
        // `by <increment>` snaps to the nearest multiple and stays Decimal.
        var code = EmitRoundedBody("Decimal", "return x / y rounded HalfUp by 0.05;");

        Assert.Contains("global::Trulic.Runtime.TrulicMath.RoundToIncrement(((decimal)(x) / (y)), 0.05m, global::Trulic.Runtime.TrulicRounding.HalfUp)", code);
        Assert.DoesNotContain("TrulicMath.Round(", code);
    }

    [Fact]
    public void BooleanLiteralTrue_EmitsLowercase()
    {
        var source = """
            module Test.Expr
            pure Fn(x: Boolean): Boolean
            {
              return true;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("true", code);
    }

    [Fact]
    public void BooleanLiteralFalse_EmitsLowercase()
    {
        var source = """
            module Test.Expr
            pure Fn(x: Boolean): Boolean
            {
              return false;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("false", code);
    }

    [Fact]
    public void SomeExpression_EmitsOptionSome()
    {
        var code = EmitFunction("return Some(x);");

        // `Some(x)` over an `Integer` has the bound type `Option<Integer>`,
        // so it lowers at the element type (#1131).
        Assert.Contains("Option.Some<long>(x)", code);
    }

    [Fact]
    public void NoneExpression_EmitsDefault()
    {
        var code = EmitFunction("return None;");

        Assert.Contains("default", code);
    }

    [Fact]
    public void BinaryExpressionAdd_EmitsPlusOperator()
    {
        var code = EmitFunction("return x + 1;");

        Assert.Contains("(x + 1)", code);
    }

    [Fact]
    public void BinaryEquality_RoutesThroughTheRuntimeHelper()
    {
        // `==` never reaches C#'s operator. That operator is reference identity
        // for `byte[]` (#723). It does not exist at all for an unconstrained
        // type parameter (#738). The emitter has no type context to tell the
        // two apart, and the helper needs none.
        var source = """
            module Test.Expr
            pure Fn(a: Integer, b: Integer): Boolean
            {
              return a == b;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("(global::Trulic.Runtime.TrulicEquality.AreEqual<long>(a, b))", code);
        Assert.DoesNotContain("(a == b)", code);
    }

    [Fact]
    public void BinaryInequality_NegatesTheSameHelper()
    {
        // `!=` must not fall back to the host operator either. Both halves of
        // one comparison answer by the same rule.
        var source = """
            module Test.Expr
            pure Fn(a: Integer, b: Integer): Boolean
            {
              return a != b;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("(!global::Trulic.Runtime.TrulicEquality.AreEqual<long>(a, b))", code);
        Assert.DoesNotContain("(a != b)", code);
    }

    [Fact]
    public void UnaryNot_EmitsExclamation()
    {
        var source = """
            module Test.Expr
            pure Fn(x: Boolean): Boolean
            {
              return !x;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("!(x)", code);
    }

    [Fact]
    public void MemberAccess_EmitsDotNotation()
    {
        var source = """
            module Test.Expr
            pure Fn(order: Order): Integer
            {
              return order.Total;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains(".Total", code);
    }

    [Fact]
    public void MemberAccess_Length_EmitsPascalCase()
    {
        var source = """
            module Test.Expr
            pure Fn(s: String): Integer
            {
              return s.length;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains(".Length", code);
        Assert.DoesNotContain(".length", code);
    }

    [Fact]
    public void QualifiedIdentifier_FieldLength_LowersToTrulicStringLength()
    {
        // A bare capitalized field followed by `.length` in a shape check parses
        // as a qualified identifier (`Items.length`), not a member-access node.
        // The intrinsic must still lower through TrulicString.Length (#375) so
        // the emitted check compiles, not the invalid verbatim `.length`.
        var source = """
            module Test.Expr

            shape Bag<T> {
              Items: List<T>
              Capacity: Integer
              check Items.length <= Capacity rejects BadBag("over")
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        // The emitted Validate() condition lowers through the runtime length
        // intrinsic; the un-mapped verbatim `.length` would not compile against
        // List<T>. (The rendered doc comment still shows the Trulic surface
        // `Items.length`, so assert on the lowered condition, not the whole file.)
        Assert.Contains("TrulicString.Length<T>(Items) <= Capacity", code);
    }

    [Fact]
    public void CallExpression_Length_LowersToSingleIntrinsicInvocation()
    {
        var source = """
            module Test.Expr
            pure Fn(s: String): Integer
            {
              return s.length();
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        // Call syntax `s.length()` lowers to exactly one intrinsic invocation —
        // never `TrulicString.Length(s)()` (double invocation) and never the
        // verbatim `.length`.
        Assert.Contains("TrulicString.Length(s)", code);
        Assert.DoesNotContain("TrulicString.Length(s)()", code);
        Assert.DoesNotContain(".length", code);
    }

    [Fact]
    public void CallExpression_EmitsFunctionCall()
    {
        var source = """
            module Test.Expr
            pure Fn(a: Integer): Integer
            {
              return Calc(a);
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("Calc(a)", code);
    }

    [Fact]
    public void UfcsCall_EmitsFunctionCallWithReceiverAsFirstArgument()
    {
        var source = """
            module Test.Expr

            shape Order {
              Id: String
            }

            shape User {
              Id: String
            }

            pure Submit(order: Order, user: User): Order {
              return order;
            }

            pure Process(order: Order, user: User): Order {
              return order.Submit(user);
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("return Submit(order, user);", code);
        Assert.DoesNotContain("order.Submit(user)", code);
    }

    [Fact]
    public void UfcsCall_OnLetBoundResultOfZeroArgFunction_IsRewritten()
    {
        // Zero-arg pure functions must be part of the type-inference lookup:
        // otherwise a `let` bound to their result has no type in scope and a
        // downstream UFCS call leaks into the emitted C#.
        var source = """
            module Test.Expr

            shape Order {
              Total: Integer
            }

            pure MakeOrder(): Order { return Order { Total: 5 }; }
            pure GetTotal(o: Order): Integer { return o.Total; }

            pure Run(): Integer {
              let o = MakeOrder();
              return o.GetTotal();
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("GetTotal(o)", code);
        Assert.DoesNotContain("o.GetTotal()", code);
    }

    [Fact]
    public void UfcsCall_InsideConstructExpr_IsRewritten()
    {
        // Regression: the UFCS rewriter walks expressions but must also
        // descend into `ConstructExpr` field assignments, otherwise
        // `Shape { Field: x.Method() }` leaks a raw member-access call into
        // the emitted C#, which then fails to compile.
        var source = """
            module Test.Expr

            shape Order {
              Total: Integer
            }

            pure Double(n: Integer): Integer { return n * 2; }

            pure Create(i: Integer): Order {
              return Order { Total: i.Double() };
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("Double(i)", code);
        Assert.DoesNotContain("i.Double()", code);
    }

    [Fact]
    public void WithExpression_EmitsWithBlock()
    {
        var source = """
            module Test.Expr
            pure Fn(order: Order): Order
            {
              return order with { Total: 100 };
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("with {", code);
    }

    [Fact]
    public void IfExpression_EmitsTernary()
    {
        var source = """
            module Test.Expr
            pure Fn(a: Integer, b: Integer): Integer
            {
              return if (a > b) { a } else { b };
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("(a > b) ?", code);
    }

    [Fact]
    public void LetBinding_EmitsATypedDeclaration()
    {
        var code = EmitFunction("""
            let y = x + 1;
                  return y;
            """);

        Assert.Contains("long y =", code);
    }

    [Fact]
    public void ReturnStatement_EmitsReturn()
    {
        var code = EmitFunction("return x;");

        Assert.Contains("return", code);
    }

    [Fact]
    public void RejectStatement_EmitsResultError()
    {
        var source = """
            module Test.Expr

            error TestError {
              Invalid
            }

            pure Fn(x: Integer): Integer
              rejects TestError
            {
              reject TestError.Invalid;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("Result.Error<long, TestError>(", code);
    }

    [Fact]
    public void ContainsKey_EmitsContainsKeyCall()
    {
        var source = """
            module Test.Expr
            pure Fn(m: Map<String, Integer>): Boolean
            {
              return m.containsKey("x");
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains(".ContainsKey(", code);
        Assert.DoesNotContain(".containsKey(", code);
    }

    /// <summary>The whole lowering of <c>items.head()</c> and
    /// <c>items.firstOrNone()</c>: the receiver is evaluated once, and LINQ is
    /// called statically, so a user <c>First</c> or <c>Any</c> cannot capture
    /// the call (#1102).</summary>
    private const string OptionWrappedFirst =
        "return (items is global::System.Collections.Generic.IEnumerable<long> __seq0 && global::System.Linq.Enumerable.Any<long>(__seq0) "
        + "? global::Trulic.Runtime.Option.Some<long>(global::System.Linq.Enumerable.First<long>(__seq0)) : default);";

    [Fact]
    public void Head_EmitsOptionWrappedFirst_EvaluatesReceiverOnce()
    {
        var source = """
            module Test.Expr
            pure Fn(items: List<Integer>): Option<Integer>
            {
              return items.head();
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Equal(OptionWrappedFirst, Assert.Single(code.Split('\n'), line => line.Contains("__seq")).Trim());
    }

    [Fact]
    public void FirstOrNone_EmitsOptionWrappedFirst_EvaluatesReceiverOnce()
    {
        var source = """
            module Test.Expr
            pure Fn(items: List<Integer>): Option<Integer>
            {
              return items.firstOrNone();
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Equal(OptionWrappedFirst, Assert.Single(code.Split('\n'), line => line.Contains("__seq")).Trim());
    }

    // =========================================================================
    // Collection ops — parameterless calls that are valid in current syntax
    // Lambda-requiring ops (.map, .filter, .fold) cannot be called without
    // args because lambda syntax is not yet supported in the parser (post-v0.2).
    // The no-arg LINQ branch is only reachable by methods that validly take
    // zero arguments: .any(), .head(), .firstOrNone(), .contains(), etc.
    // =========================================================================

    [Fact]
    public void Any_WithoutArgs_EmitsParameterlessAny()
    {
        var source = """
            module Test.Expr
            pure Fn(items: List<Integer>): Boolean
            {
              return items.any();
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains(".Any<long>()", code);
    }

    [Fact]
    public void Contains_WithArg_EmitsContainsCall()
    {
        var source = """
            module Test.Expr
            pure Fn(items: List<Integer>): Boolean
            {
              return items.contains(42);
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains(".Contains(42)", code);
    }

    [Fact]
    public void Map_WithLambda_EmitsSelectWithArg()
    {
        var source = """
            module Test.Expr
            pure Fn(items: List<Integer>): List<Integer>
            {
              return items.map(x => x + 1);
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains(".Select<long, long>((long x) => checked(x + 1))", code);
        Assert.Contains("TrulicList.From<long>(", code);
        Assert.DoesNotContain("ImmutableList", code);
    }

    [Fact]
    public void Filter_WithLambda_EmitsWhereWithArg()
    {
        var source = """
            module Test.Expr
            pure Fn(items: List<Integer>): List<Integer>
            {
              return items.filter(x => x > 0);
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains(".Where<long>((long x) => (x > 0))", code);
        Assert.Contains("TrulicList.From<long>(", code);
        Assert.DoesNotContain("ImmutableList", code);
    }

    [Fact]
    public void Fold_WithCurriedLambda_EmitsUncurriedAggregateArg()
    {
        var source = """
            module Test.Expr
            pure Fn(items: List<Integer>): Integer
            {
              return items.fold(100, acc => x => acc + x);
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        // The return position targets the integer-literal seed at the declared
        // Integer width (see the fold-seed-width section below).
        Assert.Contains(".Aggregate<long, long>((long)(100), (long acc, long x) => checked(acc + x))", code);
        Assert.DoesNotContain("acc => x =>", code);
    }

    [Fact]
    public void Fold_WithCollidingCurriedParamNames_RenamesOuterToAvoidCSharpError()
    {
        // `x => x => x * 2` shadows the outer x; flattening to `(x, x) => ...`
        // would be a C# duplicate-parameter error. The outer must be renamed
        // since the body references only the (shadowed) inner.
        var source = """
            module Test.Expr
            pure Fn(items: List<Integer>): Integer
            {
              return items.fold(0, x => x => x * 2);
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.DoesNotContain("(x, x)", code);
        Assert.Contains(".Aggregate<long, long>((long)(0), (long @__trulic_unused, long x) => checked(x * 2))", code);
    }

    [Fact]
    public void Reduce_WithCurriedLambda_EmitsUncurriedAggregateArg()
    {
        var source = """
            module Test.Expr
            pure Fn(items: List<Integer>): Integer
            {
              return items.reduce(acc => x => acc + x);
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains(".Aggregate<long>((long acc, long x) => checked(acc + x))", code);
        Assert.DoesNotContain("acc => x =>", code);
    }

    [Fact]
    public void Lambda_ParameterConflictsWithCSharpKeyword_IsEscapedEverywhere()
    {
        // Lambda parameter name `params` collides with a C# reserved keyword.
        // Both the parameter declaration and the reference inside the body
        // must be emitted as `@params` for the generated C# to compile.
        var source = """
            module Test.Expr
            pure Fn(items: List<Integer>): List<Integer>
            {
              return items.map(params => params + 1);
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("(long @params) =>", code);
        Assert.Contains("(@params + 1)", code);
    }

    [Fact]
    public void ReturnStatement_InRejectsFunction_WrapsInResultOk()
    {
        var source = """
            module Test.Expr

            error TestError {
              Bad
            }

            pure Fn(x: Integer): Integer
              rejects TestError
            {
              return x;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("Result.Ok<long, TestError>(", code);
    }

    [Fact]
    public void StatementShapedMatch_WithGuardedArm_EmitsCaseWithWhenClause()
    {
        // The parser does not currently produce guarded match arms, but the
        // analyzer and rewriter layers do — so the statement-shaped
        // lowering must carry `arm.Guard` through as a C# `when` clause.
        // Without this, a guarded arm collapses to an unguarded case label,
        // changing semantics (`_ when cond` becomes unconditional `default:`)
        // and arms differing only by guard produce duplicate case labels.
        var loc = new SourceLocation(0, 0);
        var match = new MatchExpr(
            new IdentifierExpr("x", loc),
            [
                new MatchArm(
                    new LiteralExpr(LiteralKind.Integer, "0", loc),
                    new BinaryExpr(
                        new IdentifierExpr("y", loc), ">",
                        new LiteralExpr(LiteralKind.Integer, "0", loc), loc),
                    new ReturnStatement(
                        new LiteralExpr(LiteralKind.String, "positive-zero", loc), loc),
                    loc),
                new MatchArm(
                    new IdentifierExpr("_", loc),
                    new BinaryExpr(
                        new IdentifierExpr("y", loc), "<",
                        new LiteralExpr(LiteralKind.Integer, "0", loc), loc),
                    new ReturnStatement(
                        new LiteralExpr(LiteralKind.String, "guarded-default", loc), loc),
                    loc),
                new MatchArm(
                    new IdentifierExpr("_", loc),
                    null,
                    new ReturnStatement(
                        new LiteralExpr(LiteralKind.String, "fallback", loc), loc),
                    loc),
            ],
            loc);

        var code = ExpressionEmitter.EmitStatement(match);

        Assert.Contains("switch (x)", code);
        Assert.Contains("case 0 when (y > 0):", code);
        // A guarded wildcard is `case object _ when …`: a bare `_` in a switch
        // *statement* label is read as a constant expression by C# (CS0103),
        // and `var _` would leave the type to C# (#1241).
        Assert.Contains("case object _ when (y < 0):", code);
        // Only the unguarded wildcard becomes the catch-all `default:`.
        Assert.Contains("default:", code);
    }

    [Fact]
    public void StatementShapedMatch_TrailingMatchWithNonExitingWildcard_OuterCaseStillBreaks()
    {
        // EmitArmBody must not treat every block with a TrailingExpr as
        // "always exits": a trailing statement-shaped match lowers to
        // an inline switch whose unguarded wildcard arm can fall through
        // — when that happens the outer case must still emit `break;`
        // rather than fall through to the next case.
        var loc = new SourceLocation(0, 0);
        var innerWildcardBody = new Block(
            [new ExprStatement(new LiteralExpr(LiteralKind.Integer, "0", loc), loc)],
            null,
            loc);
        var innerMatch = new MatchExpr(
            new IdentifierExpr("y", loc),
            [
                new MatchArm(
                    new LiteralExpr(LiteralKind.Integer, "1", loc),
                    null,
                    new ReturnStatement(
                        new LiteralExpr(LiteralKind.String, "one", loc), loc),
                    loc),
                new MatchArm(
                    new IdentifierExpr("_", loc),
                    null,
                    innerWildcardBody,
                    loc),
            ],
            loc);
        var outerArmBlock = new Block([], innerMatch, loc);
        var outerMatch = new MatchExpr(
            new IdentifierExpr("x", loc),
            [
                new MatchArm(
                    new LiteralExpr(LiteralKind.Integer, "0", loc),
                    null,
                    outerArmBlock,
                    loc),
                new MatchArm(
                    new IdentifierExpr("_", loc),
                    null,
                    new ReturnStatement(
                        new LiteralExpr(LiteralKind.String, "fallback", loc), loc),
                    loc),
            ],
            loc);

        var code = ExpressionEmitter.EmitStatement(outerMatch);

        // The inner wildcard arm's block has no return and no trailing
        // expression — its lowering ends with `break;` and the inner
        // switch falls through. The OUTER case 0 must therefore still
        // emit a trailing `break;` so the outer switch does not fall
        // into the next arm. The marker `break;` followed by the outer
        // case closing brace and the next outer case label proves the
        // outer case did not fall through.
        Assert.Contains(
            "                break;\n            }\n            default:",
            code.Replace("\r\n", "\n"));
    }

    [Fact]
    public void TrailingExpr_InRejectsFunction_WrapsInResultOk()
    {
        var source = """
            module Test.Expr

            error TestError {
              Bad
            }

            pure Fn(x: Integer): Integer
              rejects TestError
            {
              let y = x + 1;
              y;
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("Result.Ok<long, TestError>(", code);
    }

    // -- #340: CanEmit classifier + fail-closed Emit ------------------------

    private static readonly SourceLocation Loc = new(1, 1);

    public static TheoryData<AstNode> ExpressionEmittableNodes() => new()
    {
        new LiteralExpr(LiteralKind.Integer, "1", Loc),
        new IdentifierExpr("x", Loc),
        new QualifiedIdentifierExpr(new[] { "A", "B" }, Loc),
        new BinaryExpr(new IdentifierExpr("x", Loc), "+", new IdentifierExpr("y", Loc), Loc),
        new UnaryExpr("-", new IdentifierExpr("x", Loc), Loc),
        new CallExpr(new IdentifierExpr("f", Loc), Array.Empty<AstNode>(), Loc),
        new MemberAccessExpr(new IdentifierExpr("x", Loc), "M", Loc),
        new IndexExpr(new IdentifierExpr("x", Loc), new LiteralExpr(LiteralKind.Integer, "0", Loc), Loc),
        new WithExpr(new IdentifierExpr("x", Loc), Array.Empty<AstNode>(), Loc),
        new MatchExpr(new IdentifierExpr("x", Loc), Array.Empty<MatchArm>(), Loc),
        new TableExpr(Array.Empty<AstNode>(), new[] { new TableRow(Array.Empty<AstNode>(), new LiteralExpr(LiteralKind.Integer, "1", Loc), Loc) }, Loc),
        new ConstructExpr(TypeRef.Simple("Foo"), Array.Empty<FieldAssignment>(), Loc),
        new SomeExpr(new LiteralExpr(LiteralKind.Integer, "1", Loc), Loc),
        new NoneExpr(Loc),
        new IfExpr(new IdentifierExpr("c", Loc), new LiteralExpr(LiteralKind.Integer, "1", Loc), new LiteralExpr(LiteralKind.Integer, "2", Loc), Loc),
        new ListExpr(Array.Empty<AstNode>(), Loc),
        new RoundedExpr(new IdentifierExpr("x", Loc), "HalfUp", 2, Loc),
        new FieldAssignment(new[] { "F" }, new LiteralExpr(LiteralKind.Integer, "1", Loc), Loc),
        new LambdaExpr("p", new IdentifierExpr("p", Loc), Loc),
        // ExprStatement wrapping an expression is transparently emittable.
        new ExprStatement(new LiteralExpr(LiteralKind.Integer, "1", Loc), Loc),
    };

    public static TheoryData<AstNode> NonExpressionEmittableNodes() => new()
    {
        new Block(Array.Empty<AstNode>(), null, Loc),
        new ReturnStatement(new LiteralExpr(LiteralKind.Integer, "1", Loc), Loc),
        new RejectStatement(new IdentifierExpr("e", Loc), Loc),
        new LetStatement("y", null, new LiteralExpr(LiteralKind.Integer, "1", Loc), Loc),
        new EmitStatement(new IdentifierExpr("e", Loc), Loc),
        new IfStatement(new IdentifierExpr("c", Loc), new Block(Array.Empty<AstNode>(), null, Loc), null, Loc),
    };

    // -----------------------------------------------------------------------
    // Untargeted list literals: an all-integer-literal list pins Trulic's
    // Integer width (`TrulicList.Of<long>(…)`) — `TrulicList.Of(1, 2)` infers
    // int and a chained row value then mismatches every long element position
    // (CS1503). The classification sees through numeric negation (the same
    // shapes ManifestEmitter.LiteralCastType coerces for scalars); any other
    // element mix declines and keeps today's inference.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("[1, 2]", "global::Trulic.Runtime.TrulicList.Of<long>(1, 2)")]
    [InlineData("[-1, 2]", "global::Trulic.Runtime.TrulicList.Of<long>(checked(-(1)), 2)")]
    public void IntegerListLiteral_PinsLongElementWidth(string literal, string expected)
    {
        Assert.Equal(expected, ExpressionEmitter.Emit(TrulicParser.ParseExpression(literal)));
    }

    [Theory]
    [InlineData("[1.5, 2.5]", "global::Trulic.Runtime.TrulicList.Of(1.5m, 2.5m)")]
    [InlineData("[1, 2.5]", "global::Trulic.Runtime.TrulicList.Of(1, 2.5m)")]
    [InlineData("[\"a\"]", "global::Trulic.Runtime.TrulicList.Of(\"a\")")]
    [InlineData("[x, 2]", "global::Trulic.Runtime.TrulicList.Of(x, 2)")]
    [InlineData("[]", "global::Trulic.Runtime.TrulicList.Of()")]
    public void NonIntegerListLiteral_KeepsTodaysInference(string literal, string expected)
    {
        Assert.Equal(expected, ExpressionEmitter.Emit(TrulicParser.ParseExpression(literal)));
    }

    // -----------------------------------------------------------------------
    // Fold seed width: the scalar sibling of the list-literal pin above. A
    // bare integer-literal seed emits as `int` and fixes Aggregate's
    // TAccumulate=int against the receiver's `long`/`decimal` elements
    // (CS0266/CS1662). In targeted positions EmitCoerced pins the seed to the
    // declared scalar's C# width; the classification sees through numeric
    // negation (322cbf0's shapes). Anything else — a non-literal seed, a
    // decimal literal (already width-correct via its `m` suffix), an
    // unresolvable target, an untargeted position (the accumulator width is
    // not determined by the seed alone: `List<Int32>` folds legally
    // accumulate at `int`) — declines and keeps today's emit.
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("Integer", "(long)(0)", "long")]
    [InlineData("Int64", "(long)(0)", "long")]
    [InlineData("Int32", "(int)(0)", "int")]
    [InlineData("Decimal", "(decimal)(0)", "decimal")]
    public void FoldIntegerLiteralSeed_TargetedReturn_PinsDeclaredScalarWidth(string declared, string seed, string host)
    {
        var source = $$"""
            module Test.Expr
            pure Fn(items: List<{{declared}}>): {{declared}}
            {
              return items.fold(0, acc => x => acc + x);
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        // The accumulator is the slot the constant seed takes, spelled on
        // the call and on the step's parameters (#1241).
        Assert.Contains($".Aggregate<{host}, {host}>({seed}, ({host} acc, {host} x) => checked(acc + x))", code);
    }

    [Fact]
    public void FoldNegatedLiteralSeed_TargetedReturn_PinsDeclaredScalarWidth()
    {
        var source = """
            module Test.Expr
            pure Fn(items: List<Integer>): Integer
            {
              return items.fold(-5, acc => x => acc + x);
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains(".Aggregate<long, long>((long)(checked(-(5))), (long acc, long x) => checked(acc + x))", code);
    }

    [Theory]
    [InlineData("items.fold(seed, acc => x => acc + x)", "Integer", ".Aggregate<long, long>(seed, (long acc, long x) => checked(acc + x))")]
    [InlineData("items.fold(0.5, acc => x => acc + x)", "Decimal", ".Aggregate<decimal, decimal>(0.5m, (decimal acc, decimal x) => checked(acc + x))")]
    public void FoldNonPinnableSeed_TargetedReturn_KeepsTodaysEmit(string call, string declared, string expected)
    {
        var source = $$"""
            module Test.Expr
            pure Fn(items: List<{{declared}}>, seed: {{declared}}): {{declared}}
            {
              return {{call}};
            }
            """;
        var module = TrulicParser.Parse(source);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains(expected, code);
    }

    [Fact]
    public void FoldIntegerLiteralSeed_UntargetedPosition_Declines()
    {
        // Plain Emit has no declared accumulator width to pin to — and the
        // seed alone does not determine one (`List<Int32>` folds legally
        // accumulate at `int`), so an untargeted seed keeps today's emit.
        var emitted = ExpressionEmitter.Emit(
            TrulicParser.ParseExpression("items.fold(0, acc => x => acc + x)"));

        Assert.Equal("global::Trulic.Runtime.TrulicSequence.Elements(items).Aggregate(0, (acc, x) => checked(acc + x))", emitted);
    }

    [Fact]
    public void FoldIntegerLiteralSeed_UnresolvableTargetName_Declines()
    {
        // EmitCoerced cannot resolve a constrained alias to its base scalar
        // (no alias chains at this altitude) — decline, keep today's emit.
        var emitted = ExpressionEmitter.EmitCoerced(
            TrulicParser.ParseExpression("items.fold(0, acc => x => acc + x)"),
            TypeRef.Simple("Money"));

        Assert.Equal("global::Trulic.Runtime.TrulicSequence.Elements(items).Aggregate(0, (acc, x) => checked(acc + x))", emitted);
    }

    [Fact]
    public void CanEmit_False_ForExprStatementWrappingNonExpression()
    {
        // ExprStatement is transparent: emittable only when its inner node is.
        var wrapped = new ExprStatement(new Block(Array.Empty<AstNode>(), null, Loc), Loc);
        Assert.False(ExpressionEmitter.CanEmit(wrapped));
        // Emit unwraps it and throws naming the real offender (the Block).
        var ex = Assert.Throws<InvalidOperationException>(() => ExpressionEmitter.Emit(wrapped));
        Assert.Contains("Block", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(ExpressionEmittableNodes))]
    public void CanEmit_True_ForExpressionEmittableNodes(AstNode node)
    {
        Assert.True(ExpressionEmitter.CanEmit(node),
            $"CanEmit should be true for {node.GetType().Name}");
    }

    [Theory]
    [MemberData(nameof(NonExpressionEmittableNodes))]
    public void CanEmit_False_ForNonExpressionNodes(AstNode node)
    {
        Assert.False(ExpressionEmitter.CanEmit(node),
            $"CanEmit should be false for {node.GetType().Name}");
    }

    [Theory]
    [MemberData(nameof(ExpressionEmittableNodes))]
    public void Emit_DoesNotThrow_WhenCanEmitIsTrue(AstNode node)
    {
        // The codegen guard and the analyzer must agree: anything CanEmit
        // green-lights must actually lower without throwing.
        var ex = Record.Exception(() => ExpressionEmitter.Emit(node));
        Assert.Null(ex);
    }

    [Theory]
    [MemberData(nameof(NonExpressionEmittableNodes))]
    public void Emit_Throws_WhenCanEmitIsFalse(AstNode node)
    {
        // Fail closed: a non-expression-emittable node must throw, not render
        // an `/* unsupported */` comment that compiles to garbage.
        var ex = Assert.Throws<InvalidOperationException>(() => ExpressionEmitter.Emit(node));
        Assert.Contains(node.GetType().Name, ex.Message, StringComparison.Ordinal);
    }
}
