using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="GenericCheckVisibilityAnalyzer"/> (#399 case 1): a value
/// of a declaration's type parameter is opaque inside a <c>check</c>. Type-agnostic
/// operations (equality, container operations whose result is <c>T</c>-free) are
/// allowed; ordering, arithmetic, member access, and indexing on a bare-<c>T</c>
/// value are rejected as TRULIC2089.
/// </summary>
public class GenericCheckVisibilityAnalyzerTests
{
    private static System.Collections.Generic.IReadOnlyList<Diagnostic> Analyze(string src) =>
        GenericCheckVisibilityAnalyzer.Analyze(TrulicParser.Parse(src));

    // ------------------------------------------------------------------
    // Allowed — type-agnostic operations on a generic envelope's checks
    // ------------------------------------------------------------------

    [Fact]
    public void Page_TypeAgnosticChecks_AreAllowed()
    {
        // PageNumber >= 1 is over Integer (no T). Items.Length <= PageSize reads
        // .length off List<T> (receiver is List<T>, not a bare T) — result T-free.
        var diagnostics = Analyze("""
            module Test.Page

            shape Page<T> {
              Items: List<T>
              PageNumber: Integer
              PageSize: Integer
              check PageNumber >= 1 rejects BadPage("num")
              check Items.Length <= PageSize rejects BadPage("size")
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void LengthOnTypeParameterList_IsAllowed()
    {
        // `.Length` is the canonical allowed type-agnostic operation: the receiver
        // is List<T> (a container), not a bare T, and the result (Integer) is
        // T-free. This pins that the example the TRULIC2089 message cites actually
        // passes the analyzer — it must never be flagged (length is T-agnostic).
        var diagnostics = Analyze("""
            module Test.Length

            shape Bag<T> {
              Items: List<T>
              Capacity: Integer
              check Items.Length <= Capacity rejects BadBag("over")
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Equality_OnTypeParameterValue_IsAllowed()
    {
        // The analyzer permits == / != on a bare T. This pins analysis only.
        // EqualityOnABareTypeParameter_Compiles pins that the emitted program
        // builds, which needs the runtime helper rather than C#'s == (#738).
        var diagnostics = Analyze("""
            module Test.Eq

            shape Pair<T> {
              First: T
              Second: T
              check First == Second rejects Duplicate("same")
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void NonGenericShape_WithOrdering_IsUnaffected()
    {
        // No type parameters: the analyzer must not touch a concrete shape.
        var diagnostics = Analyze("""
            module Test.Concrete

            shape Span {
              Start: Integer
              End: Integer
              check Start <= End rejects BadSpan("order")
            }
            """);

        Assert.Empty(diagnostics);
    }

    // ------------------------------------------------------------------
    // Rejected — type-specific operations on a bare-T value
    // ------------------------------------------------------------------

    [Fact]
    public void Range_OrderingOnTypeParameter_IsRejected()
    {
        var diagnostics = Analyze("""
            module Test.Range

            shape Range<T> {
              Start: T
              End: T
              check Start <= End rejects BadRange("order")
            }
            """);

        var d = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.TypeParamCheckOperation, d.Code);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("shape 'Range'", d.Message);
        Assert.Contains("ordering operator `<=`", d.Message);
        Assert.Contains("type parameter 'T'", d.Message);
        // The message names the offending sub-expression for locatability.
        Assert.Contains("`Start <= End`", d.Message);
        // The cited allowed operations must be real surface syntax — never `.isSome()`.
        Assert.Contains("`.Length`", d.Message);
        Assert.DoesNotContain("isSome", d.Message);
        // Location points at the offending `Start <= End` expression (line 6).
        Assert.Equal(6, d.Location.Line);
    }

    [Theory]
    [InlineData("<")]
    [InlineData("<=")]
    [InlineData(">")]
    [InlineData(">=")]
    public void AllOrderingOperators_OnTypeParameter_AreRejected(string op)
    {
        var diagnostics = Analyze($$"""
            module Test.Ord

            shape Range<T> {
              Start: T
              End: T
              check Start {{op}} End rejects BadRange("order")
            }
            """);

        var d = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.TypeParamCheckOperation, d.Code);
        Assert.Contains($"ordering operator `{op}`", d.Message);
    }

    [Fact]
    public void ArithmeticOnTypeParameter_IsRejected()
    {
        var diagnostics = Analyze("""
            module Test.Arith

            shape Acc<T> {
              Left: T
              Right: T
              Total: T
              check Left + Right == Total rejects BadAcc("sum")
            }
            """);

        var d = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.TypeParamCheckOperation, d.Code);
        Assert.Contains("arithmetic operator `+`", d.Message);
    }

    [Fact]
    public void MemberAccessOnTypeParameter_IsRejected()
    {
        var diagnostics = Analyze("""
            module Test.Member

            shape Boxed<T> {
              Value: T
              check Value.Field == 1 rejects BadBox("member")
            }
            """);

        var d = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.TypeParamCheckOperation, d.Code);
        Assert.Contains("member access `.Field`", d.Message);
    }

    [Fact]
    public void LambdaOverElementOfTypeParameter_IsRejected()
    {
        // Items is List<T>; the lambda parameter x is bound to a bare-T element,
        // so `x <= End` orders two T values.
        var diagnostics = Analyze("""
            module Test.Lambda

            shape Bounded<T> {
              Items: List<T>
              End: T
              check Items.all(x => x <= End) rejects BadBound("elem")
            }
            """);

        var d = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.TypeParamCheckOperation, d.Code);
        Assert.Contains("ordering operator `<=`", d.Message);
    }

    [Fact]
    public void LambdaElementOrdering_WithNoOtherOpaqueOperand_IsRejected()
    {
        // The element parameter x is the ONLY opaque-T operand — `x < x` orders a
        // T element against itself. `Items.all(...)` on a PascalCase field parses
        // as a call on a qualified-identifier target, so this exercises the
        // QID-target lambda-binding path (regression for the false negative where
        // x was never marked opaque).
        var diagnostics = Analyze("""
            module Test.LambdaSelf

            shape Box<T> {
              Items: List<T>
              check Items.all(x => x < x) rejects BadBox("ord")
            }
            """);

        var d = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.TypeParamCheckOperation, d.Code);
        Assert.Contains("ordering operator `<`", d.Message);
    }

    [Fact]
    public void LambdaElementMemberAccess_IsRejected()
    {
        var diagnostics = Analyze("""
            module Test.LambdaMember

            shape Box<T> {
              Items: List<T>
              check Items.any(x => x.Field == 1) rejects BadBox("member")
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.TypeParamCheckOperation
            && d.Message.Contains("member access `.Field`"));
    }

    [Fact]
    public void LambdaElementEquality_IsAllowed()
    {
        // Equality on two T elements is parametric — allowed, no false positive.
        var diagnostics = Analyze("""
            module Test.LambdaEq

            shape Box<T> {
              Items: List<T>
              check Items.all(x => x == x) rejects BadBox("eq")
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void MethodCallOnTypeParameterValue_ViaQualifiedTarget_IsRejected()
    {
        // `Value.method()` on a bare-T field parses as a call on a
        // qualified-identifier target; calling a method on an opaque-T value is a
        // type-specific member operation.
        var diagnostics = Analyze("""
            module Test.CallT

            shape Box<T> {
              Value: T
              check Value.compareTo(Value) == 0 rejects BadBox("call")
            }
            """);

        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.TypeParamCheckOperation
            && d.Message.Contains("member operation `.compareTo`"));
    }

    [Fact]
    public void MultipleViolations_AreAllReported()
    {
        // Two independent T-specific operations in two checks: both must fire.
        var diagnostics = Analyze("""
            module Test.Many

            shape Range<T> {
              Start: T
              End: T
              check Start <= End rejects BadRange("order")
              check Start + End == End rejects BadRange("sum")
            }
            """);

        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, d => Assert.Equal(DiagnosticCodes.TypeParamCheckOperation, d.Code));
        Assert.Contains(diagnostics, d => d.Message.Contains("ordering operator `<=`"));
        Assert.Contains(diagnostics, d => d.Message.Contains("arithmetic operator `+`"));
    }

    [Fact]
    public void GenericEntity_OrderingOnTypeParameter_IsRejected()
    {
        // The entity arm of the analyzer.
        var diagnostics = Analyze("""
            module Test.Ent

            entity Ordered<T> {
              Id: Integer
              Low: T
              High: T
              check Low <= High rejects BadOrder("order")
            }
            """);

        var d = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.TypeParamCheckOperation, d.Code);
        Assert.Contains("entity 'Ordered'", d.Message);
    }

    // ------------------------------------------------------------------
    // Wiring — the rule fires through the full semantic pipeline
    // ------------------------------------------------------------------

    [Fact]
    public void Wiring_RejectedThroughSemanticAnalyzer()
    {
        var module = TrulicParser.Parse("""
            module Test.Wire

            shape Range<T> {
              Start: T
              End: T
              check Start <= End rejects BadRange("order")
            }
            """);

        var result = SemanticAnalyzer.Analyze(new[] { module });

        Assert.Contains(result.Diagnostics,
            d => d.Code == DiagnosticCodes.TypeParamCheckOperation);
    }
    // ------------------------------------------------------------------
    // #1149 — a field of a map entry is typed by the binder
    // ------------------------------------------------------------------

    private const string Opaque =
        "; a type-parameter value is opaque — only type-agnostic operations (equality, and container "
        + "operations like `.Length` whose result is type-parameter-free) are allowed, not ordering, "
        + "arithmetic, member access, or indexing";

    /// <summary>
    /// A field of a map entry, read in a callback at any depth or in a
    /// <c>Some(e)</c> arm, is a value of the type parameter the binder gives
    /// it. Arithmetic and ordering over it are TRULIC2089, with the message a
    /// bare field <c>Item: T</c> gets. Equality and a concrete field type stay
    /// legal.
    /// </summary>
    [Theory]
    [InlineData("Items.all(kv => kv.Value + 1 == kv.Value)",
        "shape 'Bag' applies arithmetic operator `+` to a value of type parameter 'T' in `kv.Value + 1`")]
    [InlineData("Items.all(kv => \"a\" + kv.Value == \"a\")",
        "shape 'Bag' applies arithmetic operator `+` to a value of type parameter 'T' in `\"a\" + kv.Value`")]
    [InlineData("Keyed.all(kv => kv.Key < kv.Key)",
        "shape 'Bag' applies ordering operator `<` to a value of type parameter 'T' in `kv.Key < kv.Key`")]
    [InlineData("Items.all(kv => Counts.any(n => kv.Value * 2 == n))",
        "shape 'Bag' applies arithmetic operator `*` to a value of type parameter 'T' in `kv.Value * 2`")]
    [InlineData("match Items.max(kv => kv.Key) {\n    Some(e) => e.Value > e.Value\n    None => true\n  }",
        "shape 'Bag' applies ordering operator `>` to a value of type parameter 'T' in `e.Value > e.Value`")]
    [InlineData("Item + 1 == Item",
        "shape 'Bag' applies arithmetic operator `+` to a value of type parameter 'T' in `Item + 1`")]
    [InlineData("Items.all(kv => kv.Value == Item)", null)]
    [InlineData("Counts.all(kv => kv.Value + 1 > 0)", null)]
    public void AnEntryFieldOfATypeParameter_IsOpaque(string check, string? expected)
    {
        var diagnostics = Analyze($$"""
            module Test.Bag

            shape Bag<T> {
              Items: Map<String, T>
              Keyed: Map<T, Integer>
              Counts: Map<String, Integer>
              Item: T
              check {{check}} rejects Bad("x")
            }
            """);
        Assert.Equal(
            expected is null ? [] : [$"{DiagnosticCodes.TypeParamCheckOperation} {expected}{Opaque}"],
            diagnostics.Select(d => $"{d.Code} {d.Message}").ToList());
    }
}
