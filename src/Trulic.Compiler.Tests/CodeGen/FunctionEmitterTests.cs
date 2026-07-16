using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class FunctionEmitterTests
{
    private static string EmitFunction(string source)
    {
        var module = TrulicParser.Parse(source);
        var decl = module.Declarations.OfType<FunctionDecl>().Single();
        var inferredEmits = IntentInferrer.InferEmits(module);
        return FunctionEmitter.Emit(decl, inferredEmits: inferredEmits);
    }

    [Fact]
    public void PureFunction_GeneratesPublicStaticMethod()
    {
        var code = EmitFunction("""
            module Test.F
            pure Add(a: Integer, b: Integer): Integer {
              return a + b;
            }
            """);

        Assert.Contains("public static long Add(long a, long b)", code);
    }

    [Fact]
    public void FunctionWithRejects_WrapsReturnInResult()
    {
        var code = EmitFunction("""
            module Test.F

            pure Divide(a: Integer, b: Integer): Integer
              rejects DivisionError
            {
              return a / b;
            }
            """);

        Assert.Contains("Result<long, DivisionError>", code);
    }

    [Fact]
    public void ContextualFunction_WithMoment_GeneratesDateTimeOffsetParam()
    {
        var code = EmitFunction("""
            module Test.F
            contextual DoWork(input: String): String
              using [Moment]
            {
              return input;
            }
            """);

        // §4.1: capabilities are nullable optionals (`= null`), not `= default`,
        // so "caller omitted" is distinguishable from a real epoch value (#414).
        Assert.Contains("DateTimeOffset? moment = null", code);
        Assert.DoesNotContain("DateTimeOffset moment = default", code);
        // The omitted value is filled with the documented runtime default.
        Assert.Contains("var __cap_moment = moment ?? System.DateTimeOffset.UtcNow;", code);
    }

    [Fact]
    public void ContextualFunction_CapabilityReference_ResolvesToInjectedLocal()
    {
        // A body reference to the capability (`Moment`) must resolve to the
        // coalesced local (`__cap_moment`), which carries the injected default
        // when the caller omits the argument.
        var code = EmitFunction("""
            module Test.F
            contextual Stamp(input: String): String
              using [Moment]
            {
              let m = Moment;
              return input;
            }
            """);

        Assert.Contains("DateTimeOffset? moment = null", code);
        Assert.Contains("var __cap_moment = moment ?? System.DateTimeOffset.UtcNow;", code);
        Assert.Contains("= __cap_moment;", code);
        Assert.DoesNotContain("= Moment;", code);
    }

    [Fact]
    public void ContextualFunction_WithCauseId_GeneratesNullableGuidParam_AndInjectsNewGuid()
    {
        var code = EmitFunction("""
            module Test.F
            contextual Track(input: String): String
              using [CauseId]
            {
              return input;
            }
            """);

        Assert.Contains("Guid? causeId = null", code);
        Assert.Contains("var __cap_causeId = causeId ?? System.Guid.NewGuid();", code);
    }

    [Fact]
    public void FunctionWithEmits_ReturnsDomainOutcome_AndDeclaresIntentsBag()
    {
        var code = EmitFunction("""
            module Test.F

            union MyEvent {
              Something
            }

            contextual Process(input: String): String
              using [Moment]
            {
              emit MyEvent.Something;
              return input;
            }
            """);

        // Intent-capable functions return DomainOutcome<T>, not the
        // function's bare return type.
        Assert.Contains("public static DomainOutcome<string> Process(", code);
        // Intents are stored as the marker base so future intent kinds
        // share the same bag without changing this declaration.
        Assert.Contains("var __intents = new List<IDomainIntent>()", code);
        // Final return wraps result + intents into the outcome record.
        Assert.Contains("return new DomainOutcome<string>(__result, __intents);", code);
    }

    [Fact]
    public void FunctionWithRejectsAndEmits_ReturnsResultOfDomainOutcome()
    {
        var code = EmitFunction("""
            module Test.F

            union MyEvent {
              Created
            }

            error MyError {
              Bad
            }

            contextual Process(input: String): String
              rejects MyError
              using [Moment]
            {
              emit MyEvent.Created;
              return input;
            }
            """);

        // Rejecting + emitting nests as Result<DomainOutcome<T>, E> so the
        // reject branch carries no intents at all.
        Assert.Contains("public static Result<DomainOutcome<string>, MyError> Process(", code);
        Assert.Contains("var __intents = new List<IDomainIntent>()", code);
        // Success path wraps Value into a DomainOutcome that includes intents;
        // error path passes the error through unchanged with no intent bag.
        Assert.Contains("Result.Ok<DomainOutcome<string>, MyError>(new DomainOutcome<string>(__result.Value, __intents))", code);
        Assert.Contains("Result.Error<DomainOutcome<string>, MyError>(__result.Error)", code);
    }

    [Fact]
    public void FunctionWithEmits_PureValueNotWrapped()
    {
        // Functions without `emit` must NOT be wrapped in DomainOutcome —
        // a pure value function will never gain a new intent kind, so
        // the forward-compat wrap would be pure boilerplate.
        var code = EmitFunction("""
            module Test.F
            pure Add(a: Integer, b: Integer): Integer {
              return a + b;
            }
            """);

        Assert.Contains("public static long Add(long a, long b)", code);
        Assert.DoesNotContain("DomainOutcome", code);
        Assert.DoesNotContain("__intents", code);
    }

    [Fact]
    public void PureFunction_ParameterTypeMapping()
    {
        var code = EmitFunction("""
            module Test.F
            pure Transform(id: Uuid, name: String, active: Boolean, ts: DateTime): String {
              return name;
            }
            """);

        Assert.Contains("Guid id", code);
        Assert.Contains("string name", code);
        Assert.Contains("bool active", code);
        Assert.Contains("DateTimeOffset ts", code);
    }

    [Fact]
    public void PureFunction_ParameterNamesAreCamelCase()
    {
        var code = EmitFunction("""
            module Test.F
            pure Process(OrderId: Uuid, ItemCount: Integer): Integer {
              return ItemCount;
            }
            """);

        Assert.Contains("Guid orderId", code);
        Assert.Contains("long itemCount", code);
    }

    [Fact]
    public void FunctionBody_WithLetBinding_EmitsVarDeclaration()
    {
        var code = EmitFunction("""
            module Test.F
            pure Calc(x: Integer): Integer {
              let y = x + 1;
              return y;
            }
            """);

        Assert.Contains("var y = ", code);
    }

    [Fact]
    public void FunctionBody_WithReturn_EmitsReturnStatement()
    {
        var code = EmitFunction("""
            module Test.F
            pure Identity(x: Integer): Integer {
              return x;
            }
            """);

        Assert.Contains("return x;", code);
    }

    [Fact]
    public void FunctionBody_WithReject_EmitsResultError()
    {
        var code = EmitFunction("""
            module Test.F

            error CalcError {
              Overflow
            }

            pure SafeCalc(x: Integer): Integer
              rejects CalcError
            {
              reject CalcError.Overflow;
            }
            """);

        Assert.Contains("return Result.Error<long, CalcError>(", code);
    }

    [Fact]
    public void FunctionBody_WithIfElse_EmitsIfStatement()
    {
        var code = EmitFunction("""
            module Test.F
            pure Max(a: Integer, b: Integer): Integer {
              if (a > b) {
                return a;
              } else {
                return b;
              }
            }
            """);

        Assert.Contains("if (", code);
        Assert.Contains("else", code);
    }

    [Fact]
    public void Function_WithMultipleParameters_AllParamsInSignature()
    {
        var code = EmitFunction("""
            module Test.F
            pure Multi(a: Integer, b: String, c: Boolean, d: Decimal): String {
              return b;
            }
            """);

        Assert.Contains("long a", code);
        Assert.Contains("string b", code);
        Assert.Contains("bool c", code);
        Assert.Contains("decimal d", code);
    }

    [Fact]
    public void FunctionBody_WithMemberAccess_EmitsDotNotation()
    {
        var code = EmitFunction("""
            module Test.F
            pure GetTotal(order: Order): Integer {
              return order.Total;
            }
            """);

        Assert.Contains(".Total", code);
    }

    [Fact]
    public void FunctionBody_WithBinaryExpression_EmitsOperator()
    {
        var code = EmitFunction("""
            module Test.F
            pure Sum(a: Integer, b: Integer): Integer {
              return a + b;
            }
            """);

        Assert.Contains("+", code);
    }

    [Fact]
    public void FunctionBody_WithWithExpression_EmitsWithBlock()
    {
        var code = EmitFunction("""
            module Test.F
            pure Update(order: Order): Order {
              return order with { Total: 100 };
            }
            """);

        Assert.Contains("with {", code);
    }

    [Fact]
    public void ContextualFunction_WithSeedCapability_EmitsNullableLongParam()
    {
        var code = EmitFunction("""
            module Test.F
            contextual Generate(n: Integer): Integer
              using [Seed]
            {
              return n;
            }
            """);

        Assert.Contains("ulong? seed = null", code);
        Assert.Contains("var __cap_seed = seed ?? 0UL;", code);
    }

    // =========================================================================
    // Emit — signature shapes
    // =========================================================================


    [Fact]
    public void Emit_PureFunction_ProducesStaticMethod()
    {
        var code = EmitFunction("""
            module Test.F
            pure Add(a: Integer, b: Integer): Integer {
              return a + b;
            }
            """);

        Assert.Contains("public static long Add(long a, long b)", code);
        Assert.Contains("return", code);
    }

    [Fact]
    public void Emit_WithRejects_WrapsReturnInResult()
    {
        var code = EmitFunction("""
            module Test.F
            error CalcError { Overflow }
            pure SafeCalc(x: Integer): Integer rejects CalcError {
              reject CalcError.Overflow;
            }
            """);

        Assert.Contains("Result<long, CalcError>", code);
    }

    [Fact]
    public void Emit_WithEmits_ReturnsDomainOutcome()
    {
        var code = EmitFunction("""
            module Test.F
            union OrderEvent { Created(Id: String) }
            pure Process(id: String): String {
              emit OrderEvent.Created(id);
              return id;
            }
            """);

        Assert.Contains("public static DomainOutcome<string> Process(", code);
        Assert.Contains("var __intents = new List<IDomainIntent>()", code);
    }

    [Fact]
    public void Emit_ContextualWithCapabilities_EmitsCapabilityParams()
    {
        var code = EmitFunction("""
            module Test.F
            contextual DoWork(input: String): String
              using [Moment, Seed]
            {
              return input;
            }
            """);

        Assert.Contains("DateTimeOffset? moment = null", code);
        Assert.Contains("ulong? seed = null", code);
    }

    // =========================================================================
    // 'this' modifier — extension-method emission
    // =========================================================================

    [Fact]
    public void PureFunction_WithShapeFirstParam_EmitsThisModifier()
    {
        var code = EmitFunction("""
            module Test.F
            pure GetTotal(order: Order): Integer {
              return order.Total;
            }
            """);

        Assert.Contains("this Order order", code);
    }

    [Fact]
    public void PureFunction_WithPrimitiveFirstParam_NoThisModifier()
    {
        var code = EmitFunction("""
            module Test.F
            pure Add(a: Integer, b: Integer): Integer {
              return a + b;
            }
            """);

        Assert.DoesNotContain("this long", code);
    }

    [Fact]
    public void ContextualFunction_WithShapeFirstParam_EmitsThisModifier()
    {
        var code = EmitFunction("""
            module Test.F
            contextual Process(order: Order): Integer
              using [Moment]
            {
              return order.Total;
            }
            """);

        Assert.Contains("this Order order", code);
    }

    [Fact]
    public void ContextualFunction_ShapeFirstParamWithCapabilities_EmitsThisAndTrailingCapabilityParams()
    {
        // A contextual function with a shape first param AND declared
        // capabilities must emit BOTH the `this` receiver modifier
        // and the trailing nullable-optional capability params — and in
        // that order — so C# hosts can dot-call the method while still
        // injecting `moment`/`seed`.
        var code = EmitFunction("""
            module Test.F
            contextual Process(order: Order): Integer
              using [Moment, Seed]
            {
              return order.Total;
            }
            """);

        Assert.Contains("this Order order", code);
        Assert.Contains("DateTimeOffset? moment = null", code);
        Assert.Contains("ulong? seed = null", code);

        // Receiver must come before any capability param in the signature.
        var thisIndex = code.IndexOf("this Order order", StringComparison.Ordinal);
        var momentIndex = code.IndexOf("DateTimeOffset? moment", StringComparison.Ordinal);
        Assert.True(
            thisIndex >= 0 && momentIndex >= 0 && thisIndex < momentIndex,
            $"Expected `this` receiver before capability param; got thisIndex={thisIndex}, momentIndex={momentIndex}");
    }

    [Fact]
    public void ExternFunction_FirstParam_NoThisModifier()
    {
        var code = EmitFunction("""
            module Test.F
            extern GetOrder(order: Order): Order
            """);

        Assert.DoesNotContain("this Order", code);
    }

    [Fact]
    public void ExternFunction_EmitsPartialDeclarationWithoutBody()
    {
        var code = EmitFunction("""
            extern module Test.Externs impl "x.cs"
            public extern Sha256(data: Bytes): Bytes
            """);

        // Declaration only — partial method, no body, terminated by ';'.
        Assert.Contains("private static partial byte[] Sha256__Impl(byte[] data);", code);
        Assert.Contains("public static Result<byte[], ExternFault> Sha256(byte[] data)", code);
        Assert.Contains("return Result.Ok<byte[], ExternFault>(Sha256__Impl(data));", code);
    }

    [Fact]
    public void ExternFunction_BareExtern_EmitsInternalAccessibility()
    {
        var code = EmitFunction("""
            extern module Test.Externs impl "x.cs"
            extern Helper(x: Integer): Integer
            """);

        Assert.Contains("private static partial long Helper__Impl(long x);", code);
        Assert.Contains("internal static Result<long, ExternFault> Helper(long x)", code);
        Assert.DoesNotContain("public static Result<long, ExternFault> Helper", code);
    }

    [Fact]
    public void ExternModule_EmitsPartialFunctionsClass()
    {
        var module = TrulicParser.Parse("""
            extern module Standard.Security impl "Security.impl.cs"
            public extern Sha256(data: Bytes): Bytes
            """);
        var combined = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("public static partial class SecurityFunctions", combined);
    }

    [Fact]
    public void NonExternModule_FunctionsClass_IsNotPartial()
    {
        var module = TrulicParser.Parse("""
            module Test.App
            pure Add(a: Integer, b: Integer): Integer { return a + b; }
            """);
        var combined = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("public static class AppFunctions", combined);
        Assert.DoesNotContain("partial class AppFunctions", combined);
    }

    [Fact]
    public void Emit_WithShapeFirstParam_EmitsThisModifier()
    {
        var code = EmitFunction("""
            module Test.F
            pure GetTotal(order: Order): Integer {
              return order.Total;
            }
            """);

        Assert.Contains("this Order order", code);
    }

    [Fact]
    public void FunctionCheckClause_SingleCheck_EmitsGuardBeforeBody()
    {
        var code = EmitFunction("""
            module Test.F

            error OrderError {
              TooManyItems(Actual: Integer, Max: Integer)
            }

            pure AddItem(items: String, item: String): String
              rejects OrderError
              check items.length < 10
                rejects OrderError.TooManyItems(items.length + 1, 10)
            {
              return items;
            }
            """);

        // Guard must come before the body
        Assert.Contains("if (!(", code);
        Assert.Contains("Result.Error<", code);
        Assert.Contains("TooManyItems(", code);
    }

    [Fact]
    public void FunctionCheckClause_EmitsNegatedCondition()
    {
        var code = EmitFunction("""
            module Test.F

            error E {
              Bad
            }

            pure Check(x: Integer): Integer
              rejects E
              check x >= 0
                rejects E.Bad
            {
              return x;
            }
            """);

        Assert.Contains("if (!((x >= 0)))", code);
    }

    [Fact]
    public void FunctionCheckClause_MultipleChecks_EmitsMultipleGuards()
    {
        var code = EmitFunction("""
            module Test.F

            error E {
              NegA
              NegB
            }

            pure Compute(a: Integer, b: Integer): Integer
              rejects E
              check a >= 0
                rejects E.NegA
              check b >= 0
                rejects E.NegB
            {
              return a + b;
            }
            """);

        var firstGuard = code.IndexOf("if (!(", StringComparison.Ordinal);
        var secondGuard = code.IndexOf("if (!(", firstGuard + 1, StringComparison.Ordinal);
        Assert.True(firstGuard >= 0, "Expected at least one guard");
        Assert.True(secondGuard >= 0, "Expected at least two guards");
    }

    [Fact]
    public void FunctionCheckClause_WithEmits_GuardReturnsRejectionWithoutIntents()
    {
        var code = EmitFunction("""
            module Test.F

            union MyEvent { Created }

            error E { Bad }

            contextual Process(input: String): String
              rejects E
              using [Moment]
              check input.length > 0
                rejects E.Bad
            {
              emit MyEvent.Created;
              return input;
            }
            """);

        // The outer return type is Result<DomainOutcome<string>, E>, and
        // the guard must produce that exact shape — crucially WITHOUT
        // smuggling the intents bag onto the rejection path. Rejections
        // are intent-free by design.
        Assert.Contains("return Result.Error<DomainOutcome<string>, E>(E.Bad);", code);
        Assert.DoesNotContain(", __intents)", code.Substring(code.IndexOf("if (!", StringComparison.Ordinal), code.IndexOf("__Inner", StringComparison.Ordinal) - code.IndexOf("if (!", StringComparison.Ordinal)));
    }

    [Fact]
    public void FunctionCheckClause_WithoutRejects_EmitsThrowStatement()
    {
        // A function with a check clause but no top-level rejects cannot
        // produce a typed Result.Error, so codegen falls back to a throw.
        // The throw must be a standalone statement — `return throw …` is
        // not valid C#.
        var code = EmitFunction("""
            module Test.F

            error E { Bad }

            pure Check(x: Integer): Integer
              check x >= 0
                rejects E.Bad
            {
              return x;
            }
            """);

        Assert.DoesNotContain("return throw", code);
        Assert.Contains("throw new InvalidOperationException", code);
    }

    // =========================================================================
    // #418 — injected capability parameters get XML <param> docs so IDE hover
    // explains what `moment`/`causeId`/`seed` are and how they're supplied.
    // =========================================================================

    [Fact]
    public void ContextualFunction_EmitsParamDocs_ForEveryCapability()
    {
        var code = EmitFunction("""
            module Test.F

            contextual Stamp(value: Integer): Integer
              using [Moment, CauseId, Seed]
            {
              return value;
            }
            """);

        Assert.Contains("/// <param name=\"moment\">Ambient <c>Moment</c> capability: "
            + "the frozen UTC instant for this operation. Injected by the runtime; "
            + "host callers may pass an explicit value, and when omitted it defaults "
            + "to <c>DateTimeOffset.UtcNow</c> at call time.</param>", code);
        Assert.Contains("/// <param name=\"causeId\">Ambient <c>CauseId</c> capability: "
            + "the correlation id linking any emitted events back to their cause. "
            + "Injected by the runtime; host callers may pass an explicit value, and "
            + "when omitted a fresh <c>Guid</c> is generated.</param>", code);
        Assert.Contains("/// <param name=\"seed\">Ambient <c>Seed</c> capability: "
            + "the deterministic seed for reproducible sampling. Injected by the "
            + "runtime; host callers may pass an explicit value, and when omitted it "
            + "defaults to <c>0</c>.</param>", code);
        // Exactly one <param> per capability — no docs for user parameters here.
        Assert.Equal(3, code.Split("<param name=", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void PureFunction_EmitsNoCapabilityParamDocs()
    {
        var code = EmitFunction("""
            module Test.F

            pure Add(a: Integer, b: Integer): Integer {
              return a + b;
            }
            """);

        Assert.DoesNotContain("<param", code);
    }
}
