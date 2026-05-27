using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.TestGen;

namespace Trulic.Compiler.Tests.CodeGen;

public class TestEmitterTests
{
    private static string EmitTests(string source)
    {
        var module = TrulicParser.Parse(source);
        var outputs = XUnitTestEmitter.Emit(module).ToList();
        return string.Join("\n", outputs.Select(o => o.SourceText));
    }

    private static string EmitTestsForModule(ModuleDecl target, params ModuleDecl[] allModules)
    {
        var outputs = XUnitTestEmitter.Emit(target, allModules).ToList();
        return string.Join("\n", outputs.Select(o => o.SourceText));
    }

    [Fact]
    public void FunctionWithEqualityVerify_GeneratesAssertEqual()
    {
        var code = EmitTests("""
            module Test.V

            pure Double(n: Integer): Integer
              verify "Double value" {
                (2) == 4
                (5) == 10
              }
            {
              return n * 2;
            }
            """);

        Assert.Contains("Assert.Equal(", code);
        Assert.Contains("Double(", code);
    }

    [Fact]
    public void FunctionWithRejectsVerify_GeneratesIsErrorAssertion()
    {
        var code = EmitTests("""
            module Test.V

            error DivError {
              DivByZero
            }

            pure SafeDiv(a: Integer, b: Integer): Integer
              rejects DivError
              verify "Rejects on zero" {
                (10, 0) rejects DivError.DivByZero
              }
            {
              return a / b;
            }
            """);

        Assert.Contains("Assert.True(result.IsError)", code);
    }

    [Fact]
    public void FunctionWithPatternVerify_GeneratesMultipleAssertEqual()
    {
        var code = EmitTests("""
            module Test.V

            shape Point {
              X: Integer
              Y: Integer
            }

            pure MakePoint(x: Integer, y: Integer): Point
              verify "Creates point" {
                (1, 2) is {
                  X: 1,
                  Y: 2,
                }
              }
            {
              return Point { X: x, Y: y };
            }
            """);

        Assert.Contains("Assert.Equal((decimal)(1), (decimal)(value.X))", code);
        Assert.Contains("Assert.Equal((decimal)(2), (decimal)(value.Y))", code);
    }

    [Fact]
    public void VerifyBlock_WithUfcsCallInExpectation_LowersToFunctionCall()
    {
        // Regression: UfcsRewriter only walked FunctionDecl.Body, so UFCS
        // calls inside verify expectations leaked into the generated test
        // as raw member-access syntax that wouldn't match the static
        // function defined in the module.
        var code = EmitTests("""
            module Test.V

            shape Box {
              Value: Integer
            }

            pure MakeBox(n: Integer): Box { return Box { Value: n }; }
            pure Unwrap(b: Box): Integer { return b.Value; }

            pure Identity(n: Integer): Integer
              verify "ufcs in expectation" {
                (5) == MakeBox(5).Unwrap()
              }
            {
              return n;
            }
            """);

        Assert.Contains("Unwrap(MakeBox(5))", code);
        Assert.DoesNotContain("MakeBox(5).Unwrap()", code);
    }

    [Fact]
    public void FunctionWithNoVerifyBlocks_NoTestOutput()
    {
        var code = EmitTests("""
            module Test.V

            pure Add(a: Integer, b: Integer): Integer {
              return a + b;
            }
            """);

        Assert.Equal("", code);
    }

    [Fact]
    public void TestClassNaming_MatchesFunctionName()
    {
        var code = EmitTests("""
            module Test.V

            pure CalculateTotal(a: Integer): Integer
              verify "Basic calc" {
                (5) == 5
              }
            {
              return a;
            }
            """);

        Assert.Contains("public class CalculateTotalTests", code);
    }

    [Fact]
    public void TestMethod_HasFactAttribute()
    {
        var code = EmitTests("""
            module Test.V

            pure Identity(n: Integer): Integer
              verify "Returns same" {
                (42) == 42
              }
            {
              return n;
            }
            """);

        Assert.Contains("[Fact]", code);
    }

    [Fact]
    public void TestMethod_CallsFunctionQualifiedByItsClass()
    {
        // Functions are emitted as C# extension methods; `using static` does
        // not import extension methods as plain static names, so the call
        // under test must be qualified with the declaring Functions class.
        var code = EmitTests("""
            module Test.V

            pure Double(n: Integer): Integer
              verify "doubles" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """);

        Assert.Contains("VFunctions.Double(2)", code);
    }

    [Fact]
    public void EqualityVerify_WithRejectsFunction_ChecksIsOk()
    {
        var code = EmitTests("""
            module Test.V

            error MyError {
              Bad
            }

            pure SafeOp(n: Integer): Integer
              rejects MyError
              verify "Success case" {
                (5) == 5
              }
            {
              return n;
            }
            """);

        Assert.Contains("Assert.True(result.IsOk)", code);
        Assert.Contains("Assert.Equal(", code);
    }

    [Fact]
    public void TestEmitter_GeneratesCorrectNamespace()
    {
        var code = EmitTests("""
            module Test.V

            pure Id(n: Integer): Integer
              verify "identity" {
                (1) == 1
              }
            {
              return n;
            }
            """);

        Assert.Contains("namespace Test_V.Tests;", code);
    }

    [Fact]
    public void TestEmitter_GeneratesUsings()
    {
        var code = EmitTests("""
            module Test.V

            pure Id(n: Integer): Integer
              verify "identity" {
                (1) == 1
              }
            {
              return n;
            }
            """);

        Assert.Contains("using Xunit;", code);
        Assert.Contains("using Trulic.Runtime;", code);
    }

    [Fact]
    public void MultipleAssertions_GenerateMultipleTestMethods()
    {
        var code = EmitTests("""
            module Test.V

            pure Double(n: Integer): Integer
              verify "Double value" {
                (2) == 4
                (5) == 10
              }
            {
              return n * 2;
            }
            """);

        Assert.Contains("_Case1", code);
        Assert.Contains("_Case2", code);
    }

    [Fact]
    public void HintName_IncludesModuleAndFunctionName()
    {
        var module = TrulicParser.Parse("""
            module Test.V

            pure Double(n: Integer): Integer
              verify "Double value" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """);

        var outputs = XUnitTestEmitter.Emit(module).ToList();
        Assert.Single(outputs);
        Assert.Contains("DoubleTests", outputs[0].HintName);
    }

    // =========================================================================
    // Pattern verify (is { Field: value })
    // =========================================================================

    [Fact]
    public void PatternVerify_WithoutRejects_NoIsOkCheck()
    {
        var code = EmitTests("""
            module Test.V

            shape Coord {
              X: Integer
              Y: Integer
              Z: Integer
            }

            pure MakeCoord(x: Integer, y: Integer, z: Integer): Coord
              verify "Creates coord" {
                (1, 2, 3) is {
                  X: 1,
                  Y: 2,
                  Z: 3,
                }
              }
            {
              return Coord { X: x, Y: y, Z: z };
            }
            """);

        Assert.Contains("Assert.Equal((decimal)(1), (decimal)(value.X))", code);
        Assert.Contains("Assert.Equal((decimal)(2), (decimal)(value.Y))", code);
        Assert.Contains("Assert.Equal((decimal)(3), (decimal)(value.Z))", code);
        Assert.DoesNotContain("IsOk", code);
    }

    [Fact]
    public void PatternVerify_WithRejects_ChecksIsOkThenFields()
    {
        var code = EmitTests("""
            module Test.V

            error MakeErr {
              Invalid
            }

            shape Pair {
              A: Integer
              B: Integer
            }

            pure MakePair(a: Integer, b: Integer): Pair
              rejects MakeErr
              verify "Valid pair" {
                (1, 2) is {
                  A: 1,
                  B: 2,
                }
              }
            {
              return Pair { A: a, B: b };
            }
            """);

        Assert.Contains("Assert.True(result.IsOk)", code);
        Assert.Contains("Assert.Equal((decimal)(1), (decimal)(value.A))", code);
        Assert.Contains("Assert.Equal((decimal)(2), (decimal)(value.B))", code);
    }

    // =========================================================================
    // Emits verify
    // =========================================================================

    [Fact]
    public void EmitsVerify_GeneratesEventListAssertions()
    {
        var code = EmitTests("""
            module Test.V

            union OrderEvent {
              Created(Id: Uuid)
            }

            contextual PlaceOrder(id: Uuid): String
              verify "Emits created event" {
                (Uuid.Empty) == "ok" emits [OrderEvent.Created]
              }
            {
              return "ok";
            }
            """);

        // Generated test unwraps the DomainOutcome shape — picks up
        // .Result / .Events from the outcome, not the legacy tuple.
        // Materialization uses the typed List<T> ctor so the generated
        // file stays free of System.Linq.
        Assert.Contains("var __outcome =", code);
        Assert.Contains(".Result;", code);
        Assert.Contains("new List<IDomainEvent>(", code);
        Assert.DoesNotContain("using System.Linq;", code);
        Assert.Contains("Assert.Equal(", code);
    }

    // =========================================================================
    // Multiple verify blocks on one function
    // =========================================================================

    [Fact]
    public void MultipleVerifyBlocks_GeneratesMultipleTestMethods()
    {
        var code = EmitTests("""
            module Test.V

            pure Abs(n: Integer): Integer
              verify "Positive stays positive" {
                (5) == 5
              }
              verify "Negative becomes positive" {
                (-3) == 3
              }
            {
              return n;
            }
            """);

        Assert.Contains("Positive_stays_positive", code);
        Assert.Contains("Negative_becomes_positive", code);
        Assert.Contains("[Fact]", code);
    }

    // =========================================================================
    // Named capability inputs
    // =========================================================================

    [Fact]
    public void VerifyWithNamedCapabilityInput_GeneratesVariableDeclaration()
    {
        var code = EmitTests("""
            module Test.V

            contextual GetTime(label: String): String
              using [Moment]
              verify "Returns time label" {
                ("test", Moment: "2026-01-20T12:00:00Z") == "test"
              }
            {
              return label;
            }
            """);

        Assert.Contains("var moment", code);
        Assert.Contains("\"2026-01-20T12:00:00Z\"", code);
    }

    // =========================================================================
    // None assertion
    // =========================================================================

    [Fact]
    public void VerifyAssertionWithNone_GeneratesNoneCheck()
    {
        var code = EmitTests("""
            module Test.V

            pure FindNothing(n: Integer): Option<Integer>
              verify "Returns none" {
                (0) == None
              }
            {
              return None;
            }
            """);

        Assert.Contains("Option.None", code);
    }

    // =========================================================================
    // Some(value) assertion
    // =========================================================================

    [Fact]
    public void VerifyAssertionWithSome_GeneratesSomeCheck()
    {
        var code = EmitTests("""
            module Test.V

            pure FindSomething(n: Integer): Option<Integer>
              verify "Returns some" {
                (5) == Some(5)
              }
            {
              return Some(n);
            }
            """);

        Assert.Contains("Option.Some(5)", code);
    }

    // =========================================================================
    // Rejects with variant arguments
    // =========================================================================

    [Fact]
    public void RejectsWithArguments_GeneratesTypeAssertion()
    {
        var code = EmitTests("""
            module Test.V

            error OrderError {
              InvalidPayment(Expected: Decimal, Received: Decimal)
            }

            pure Pay(amount: Decimal, total: Decimal): String
              rejects OrderError
              verify "Payment mismatch" {
                (50.00, 100.00) rejects OrderError.InvalidPayment(100.00, 50.00)
              }
            {
              return "ok";
            }
            """);

        Assert.Contains("Assert.True(result.IsError)", code);
        Assert.Contains("Assert.IsType<OrderError.InvalidPayment_>(result.Error)", code);
    }

    [Fact]
    public void RejectsVariantTypeCheck_UsesFullyQualifiedName()
    {
        var code = EmitTests("""
            module Test.V

            error DivError {
              DivByZero
            }

            pure SafeDiv(a: Integer, b: Integer): Integer
              rejects DivError
              verify "Rejects on zero" {
                (10, 0) rejects DivError.DivByZero
              }
            {
              return a / b;
            }
            """);

        Assert.Contains("Assert.IsType<DivError.DivByZero_>(result.Error)", code);
    }

    // =========================================================================
    // Function without rejects and with verify
    // =========================================================================

    [Fact]
    public void PureFunctionWithVerify_NoRejects_NoErrorAssertion()
    {
        var code = EmitTests("""
            module Test.V

            pure Square(n: Integer): Integer
              verify "Squares the value" {
                (3) == 9
              }
            {
              return n * n;
            }
            """);

        Assert.Contains("Assert.Equal((decimal)(9), (decimal)(result))", code);
        Assert.DoesNotContain("IsOk", code);
        Assert.DoesNotContain("IsError", code);
    }

    // =========================================================================
    // EmitValue branch coverage
    // =========================================================================

    [Fact]
    public void VerifyWithBinaryExpr_GeneratesBinaryExpression()
    {
        var code = EmitTests("""
            module Test.V

            pure Add(a: Integer, b: Integer): Integer
              verify "Adds values" {
                (2, 3) == 2 + 3
              }
            {
              return a + b;
            }
            """);

        Assert.Contains("+", code);
    }

    [Fact]
    public void VerifyWithNegativeInput_GeneratesUnaryExpression()
    {
        var code = EmitTests("""
            module Test.V

            pure Negate(n: Integer): Integer
              verify "Negates value" {
                (5) == -5
              }
            {
              return -n;
            }
            """);

        Assert.Contains("-5", code);
    }

    [Fact]
    public void VerifyWithDecimalLiteral_GeneratesSuffix()
    {
        var code = EmitTests("""
            module Test.V

            pure Half(n: Decimal): Decimal
              verify "Halves value" {
                (10.0) == 5.0
              }
            {
              return n / 2.0;
            }
            """);

        Assert.Contains("5.0m", code);
        Assert.Contains("10.0m", code);
    }

    [Fact]
    public void VerifyWithBooleanLiteral_GeneratesLowercase()
    {
        var code = EmitTests("""
            module Test.V

            pure IsPositive(n: Integer): Boolean
              verify "Check positive" {
                (5) == true
                (-1) == false
              }
            {
              return n > 0;
            }
            """);

        Assert.Contains("true", code);
        Assert.Contains("false", code);
    }

    [Fact]
    public void TransitionVerifyBlock_GeneratesTransitionTestClass()
    {
        var code = EmitTests("""
            module Test.TV

            union Light {
              Red
              Green
            }

            shape Signal {
              State: Light
              transitions on State {
                Go() {
                  Red => Green
                }
                verify "advances" {
                  Go(Signal.Resting) == Signal.Resting with { State: Light.Green }
                  Go(Signal.Active) rejects "Invalid state transition"
                }
              }
              example Resting { State: Light.Red }
              example Active { State: Light.Green }
            }
            """);

        Assert.Contains("public class SignalTransitionsTests", code);
        Assert.Contains("SignalTransitions.Go(Signal.Resting)", code);
        Assert.Contains("SignalTransitions.Go(Signal.Active)", code);
        Assert.Contains("Assert.True(result.IsOk)", code);
        Assert.Contains("Assert.True(result.IsError)", code);
    }

    [Fact]
    public void TransitionVerifyBlock_WithPatternExpectation_AssertsResultFields()
    {
        var code = EmitTests("""
            module Test.TV

            union Light {
              Red
              Green
            }

            shape Signal {
              State: Light
              transitions on State {
                Go() {
                  Red => Green
                }
                verify "advances" {
                  Go(Signal.Resting) is { State: Light.Green }
                }
              }
              example Resting { State: Light.Red }
            }
            """);

        Assert.Contains("var value = result.Value;", code);
        Assert.Contains("value.State", code);
    }

    [Fact]
    public void TransitionVerifyBlock_PositionalArg_CoercesStringToDateTime()
    {
        var code = EmitTests("""
            module Test.TV

            union Light {
              Red
              Green
            }

            shape Signal {
              State: Light
              transitions on State {
                Mark(stamp: DateTime) {
                  Red => Green
                }
                verify "marks" {
                  Mark(Signal.Resting, "2026-01-01T00:00:00Z") == Signal.Resting
                }
              }
              example Resting { State: Light.Red }
            }
            """);

        // The DateTime parameter receives a string literal in the verify
        // call; it must be coerced via DateTimeOffset.Parse, not passed
        // through as a raw string.
        Assert.Contains("DateTimeOffset.Parse(\"2026-01-01T00:00:00Z\")", code);
    }

    [Fact]
    public void VerifyBlock_NestedPathPattern_CoercesStringToDateTime()
    {
        var code = EmitTests("""
            module Test.V

            shape Inner { When: DateTime }
            shape Outer { Nested: Inner }

            pure Make(t: DateTime): Outer
              verify "makes" {
                ("2026-01-01T00:00:00Z") is { Nested.When: "2026-01-01T00:00:00Z" }
              }
            {
              return Outer { Nested: Inner { When: t } };
            }
            """);

        // Nested path Nested.When resolves to DateTime, so the string
        // literal coerces via DateTimeOffset.Parse rather than comparing as
        // a raw string.
        Assert.Contains("DateTimeOffset.Parse(\"2026-01-01T00:00:00Z\")", code);
    }

    [Fact]
    public void ProjectionVerifyBlock_GeneratesProjectionTestClass()
    {
        var code = EmitTests("""
            module Test.PV

            union CountEvent {
              Incremented(By: Integer)
            }

            shape Counter {
              Total: Integer
            }

            projection Counter handles CountEvent {
              init {
                Total: 0
              }

              when Incremented(evt) {
                return state with { Total: state.Total + evt.By };
              }

              verify "accumulates" {
                [ CountEvent.Incremented { By: 5 } ] is { Total: 5 }
              }
            }
            """);

        Assert.Contains("public class CounterProjectionTests", code);
        Assert.Contains("var state = CounterProjection.Initial;", code);
        Assert.Contains("CounterProjection.Apply(state, CountEvent.Incremented(5))", code);
        Assert.Contains("state.Total", code);
    }

    [Fact]
    public void ProjectionVerifyBlock_CrossModuleEvent_ResolvesImportedVariant()
    {
        // Projection in module A handles an event union declared in module B.
        // A braced verify event literal must resolve the imported variant
        // and emit the static factory call (not `new ...(field: ...)`,
        // which would not compile against the abstract record + factory
        // shape unions emit). The generated test must also `using` the
        // imported module's namespace.
        var sharedModule = TrulicParser.Parse("""
            module Shared.Events

            union CountEvent {
              Incremented(By: Integer)
            }
            """);
        var projectionModule = TrulicParser.Parse("""
            module Test.Cross

            import Shared.Events

            shape Counter {
              Total: Integer
            }

            projection Counter handles CountEvent {
              init {
                Total: 0
              }

              when Incremented(evt) {
                return state with { Total: state.Total + evt.By };
              }

              verify "accumulates" {
                [ CountEvent.Incremented { By: 5 } ] is { Total: 5 }
              }
            }
            """);

        var code = EmitTestsForModule(projectionModule, projectionModule, sharedModule);

        Assert.Contains("using Shared.Events;", code);
        Assert.Contains("CountEvent.Incremented(5)", code);
        Assert.DoesNotContain("new CountEvent.Incremented(", code);
    }

    [Fact]
    public void ProjectionVerifyBlock_NestedPatternPath_CoercesLeafType()
    {
        // Regression for projection pattern assertions on nested paths: the
        // leaf type must be resolved recursively so string literals are
        // coerced (e.g. to Uuid/DateTimeOffset). Without recursion the
        // emitter falls back to uncoerced `==` which fails to compile.
        var code = EmitTests("""
            module Test.PVN

            union OrderEvent {
              Created(OrderId: Uuid)
            }

            shape Latest {
              OrderId: Uuid
            }

            shape Dashboard {
              Latest: Latest
            }

            projection Dashboard handles OrderEvent {
              init {
                Latest: Latest { OrderId: "00000000-0000-0000-0000-000000000000" }
              }

              when Created(evt) {
                return state with { Latest: Latest { OrderId: evt.OrderId } };
              }

              verify "records latest order" {
                [ OrderEvent.Created { OrderId: "11111111-1111-1111-1111-111111111111" } ]
                  is { Latest.OrderId: "11111111-1111-1111-1111-111111111111" }
              }
            }
            """);

        Assert.Contains("state.Latest.OrderId", code);
        Assert.Contains("new Guid(\"11111111-1111-1111-1111-111111111111\")", code);
    }

    [Fact]
    public void VerifyWithBytesInput_CoercesListLiteralToByteArray()
    {
        var code = EmitTests("""
            module Test.B

            pure ByteCount(data: Bytes): Integer
              verify "counts bytes" {
                ([0x01, 0x02]) == 2
              }
            {
              return data.length;
            }
            """);

        Assert.Contains("new byte[]", code);
        Assert.DoesNotContain("TrulicList.Of(0x01", code);
    }

    [Fact]
    public void VerifyWithListLiteral_GeneratesTrulicListFactory()
    {
        var code = EmitTests("""
            module Test.V

            pure MakeList(n: Integer): List<Integer>
              verify "Creates list" {
                (1) == [1, 2, 3]
              }
            {
              return [n, 2, 3];
            }
            """);

        Assert.Contains("TrulicList.Of(", code);
    }
}
