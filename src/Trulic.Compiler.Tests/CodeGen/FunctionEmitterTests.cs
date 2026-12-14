using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Naming;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.CodeGen;

public class FunctionEmitterTests
{
    private static string EmitFunction(string source)
    {
        var module = TrulicParser.Parse(source);
        var inferredEmits = IntentInferrer.InferEmits(module);
        return EmitFunction(module, inferredEmits: inferredEmits);
    }

    private static string EmitFunction(
        ModuleDecl module,
        IReadOnlyDictionary<string, string>? inferredEmits = null,
        EmitContext? context = null)
    {
        var session = CodeGenSession.ForModule(module);
        var hir = session.Core!.Source;
        session.Expressions.SetTypes(hir.Analysis);
        session.Common.SetTypeAnalysis(hir.Analysis);
        var decl = hir.DeclarationsOf<BoundFunctionDecl>().Single();
        return FunctionEmitter.Emit(
            decl,
            rejectingFunctions: null,
            inferredEmits: inferredEmits,
            context: context,
            moduleName: null,
            sourceFile: null,
            calleeCapabilities: null,
            docCrefs: null,
            session);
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

            error MathError { DivideByZero }

            pure Divide(a: Integer, b: Integer): Integer
              rejects MathError
            {
              return a / b rounded Floor to 0;
            }
            """);

        Assert.Contains("Result<long, MathError>", code);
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

        // ADR-0011 (#452): a required, non-nullable host-supplied parameter —
        // codegen manufactures no default (no `= null`, no `?? UtcNow`).
        Assert.Contains("global::System.DateTimeOffset moment", code);
        Assert.DoesNotContain("DateTimeOffset? moment", code);
        Assert.DoesNotContain("= null", code);
        Assert.DoesNotContain("UtcNow", code);
        Assert.DoesNotContain("__cap_", code);
    }

    [Fact]
    public void ContextualFunction_CapabilityReference_ResolvesToParameter()
    {
        // A body reference to the capability (`Moment`) resolves to the
        // required parameter itself (ADR-0011 removed the injected-default
        // local).
        var code = EmitFunction("""
            module Test.F
            contextual Stamp(input: String): String
              using [Moment]
            {
              let m = Moment;
              return input;
            }
            """);

        Assert.Contains("global::System.DateTimeOffset moment", code);
        Assert.Contains("= moment;", code);
        Assert.DoesNotContain("__cap_", code);
        Assert.DoesNotContain("= Moment;", code);
    }

    [Fact]
    public void ContextualFunction_WithCauseId_GeneratesRequiredGuidParam()
    {
        var code = EmitFunction("""
            module Test.F
            contextual Track(input: String): String
              using [CauseId]
            {
              return input;
            }
            """);

        Assert.Contains("global::System.Guid causeId", code);
        Assert.DoesNotContain("Guid? causeId", code);
        Assert.DoesNotContain("NewGuid", code);
        Assert.DoesNotContain("__cap_", code);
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
        Assert.Contains("public static global::Trulic.Runtime.DomainOutcome<string> Process(", code);
        // Intents are stored as the marker base so future intent kinds
        // share the same bag without changing this declaration.
        Assert.Contains("global::System.Collections.Generic.List<global::Trulic.Runtime.IDomainIntent> __intents = new global::System.Collections.Generic.List<global::Trulic.Runtime.IDomainIntent>()", code);
        // Final return wraps result + intents into the outcome record.
        Assert.Contains("return global::Trulic.Runtime.Internal.Verification.VerificationContext.Exited<global::Trulic.Runtime.DomainOutcome<string>>(__call, __stage, __line, new global::Trulic.Runtime.DomainOutcome<string>(__result, __intents));", code);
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
        Assert.Contains("public static global::Trulic.Runtime.Result<global::Trulic.Runtime.DomainOutcome<string>, MyError> Process(", code);
        Assert.Contains("global::System.Collections.Generic.List<global::Trulic.Runtime.IDomainIntent> __intents = new global::System.Collections.Generic.List<global::Trulic.Runtime.IDomainIntent>()", code);
        // Success path wraps Value into a DomainOutcome that includes intents;
        // error path passes the error through unchanged with no intent bag.
        Assert.Contains("global::Trulic.Runtime.Result.Ok<global::Trulic.Runtime.DomainOutcome<string>, MyError>(new global::Trulic.Runtime.DomainOutcome<string>(__result.Value, __intents))", code);
        Assert.Contains("global::Trulic.Runtime.Result.Error<global::Trulic.Runtime.DomainOutcome<string>, MyError>(__result.Error)", code);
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
            pure Transform(id: Uuid, name: String, active: Boolean, ts: Instant): String {
              return name;
            }
            """);

        Assert.Contains("Guid id", code);
        Assert.Contains("string name", code);
        Assert.Contains("bool active", code);
        Assert.Contains("DateTimeOffset ts", code);
    }

    [Fact]
    public void PureFunction_ParameterNamesKeepSourceSpelling()
    {
        // #465: the signature must use the same spelling body references get.
        // Renaming PascalCase params to camelCase in the signature while the
        // body kept the source name produced CS0103 in the generated C#.
        var code = EmitFunction("""
            module Test.F
            pure Process(OrderId: Uuid, ItemCount: Integer): Integer {
              return ItemCount;
            }
            """);

        Assert.Contains("Guid OrderId", code);
        Assert.Contains("long ItemCount", code);
        Assert.Contains("return global::Trulic.Runtime.Internal.Verification.VerificationContext.Exited<long>(__call, __stage, __line, ItemCount);", code);
    }

    [Fact]
    public void PureFunction_TraitTypedParameter_ResolvesToInterfaceForm()
    {
        // Regression guard paralleling the transition-parameter fix: a
        // trait-typed function parameter already resolves to the emitted
        // interface (`IBillable`) because FunctionEmitter threads the
        // EmitContext into ResolveType. This pins that it stays correct.
        var module = TrulicParser.Parse("""
            module Test.F

            trait Billable {
              Total: Decimal
            }

            pure Charge(item: Billable): Decimal {
              return item.Total;
            }
            """);
        var code = EmitFunction(module, context: EmitContext.Build([module]));

        // First (and only) parameter is trait-typed, so it is also the `this`
        // extension receiver — but the type must be the interface, not `Billable`.
        Assert.Contains("this IBillable item", code);
        Assert.DoesNotContain("Billable item", code.Replace("IBillable item", ""));
    }

    [Fact]
    public void PureFunction_KeywordNamedParamAndLet_AreEscaped()
    {
        // #465: `event` is a C# keyword — both the parameter declaration and
        // a `let`-bound keyword name must emit as `@event`-style identifiers.
        var code = EmitFunction("""
            module Test.F
            pure Handle(event: String): String {
              let lock = event;
              return lock;
            }
            """);

        Assert.Contains("string @event", code);
        Assert.Contains("string @lock = @event;", code);
        Assert.Contains("return global::Trulic.Runtime.Internal.Verification.VerificationContext.Exited<string>(__call, __stage, __line, @lock);", code);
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

        Assert.Contains("long y = global::Trulic.Runtime.Internal.TrulicMath.AddInteger(x, 1);", code);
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

        // Every function with a body records its call (#1278 D, #1281).
        Assert.Contains("return global::Trulic.Runtime.Internal.Verification.VerificationContext.Exited<long>(__call, __stage, __line, x);", code);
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

        Assert.Contains("return global::Trulic.Runtime.Internal.Verification.VerificationContext.Exited<long, CalcError>(__call, __stage, __line, global::Trulic.Runtime.Result.Error<long, CalcError>(", code);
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

        Assert.Contains("global::Trulic.Runtime.Internal.TrulicMath.AddInteger(a, b)", code);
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

    // `Seed` was withdrawn from the capability set (ADR-0017); `using [Seed]`
    // is now rejected by the analyzer — see
    // TypeCheckerTests.SeedCapability_IsUnknown_AfterWithdrawal.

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

        Assert.Contains("public static global::Trulic.Runtime.DomainOutcome<string> Process(", code);
        Assert.Contains("global::System.Collections.Generic.List<global::Trulic.Runtime.IDomainIntent> __intents = new global::System.Collections.Generic.List<global::Trulic.Runtime.IDomainIntent>()", code);
    }

    [Fact]
    public void Emit_ContextualWithCapabilities_EmitsRequiredCapabilityParams()
    {
        var code = EmitFunction("""
            module Test.F
            contextual DoWork(input: String): String
              using [Moment, CauseId]
            {
              return input;
            }
            """);

        // ADR-0011: required, non-nullable, in declaration order.
        Assert.Contains("global::System.DateTimeOffset moment, global::System.Guid causeId", code);
        Assert.DoesNotContain("= null", code);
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
        // and the trailing required capability params (ADR-0011) — and in
        // that order — so C# hosts can dot-call the method while supplying
        // `moment`/`causeId` explicitly.
        var code = EmitFunction("""
            module Test.F
            contextual Process(order: Order): Integer
              using [Moment, CauseId]
            {
              return order.Total;
            }
            """);

        Assert.Contains("this Order order", code);
        Assert.Contains("global::System.DateTimeOffset moment", code);
        Assert.Contains("global::System.Guid causeId", code);

        // Receiver must come before any capability param in the signature.
        var thisIndex = code.IndexOf("this Order order", StringComparison.Ordinal);
        var momentIndex = code.IndexOf("global::System.DateTimeOffset moment", StringComparison.Ordinal);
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
        Assert.Contains("private static partial global::Trulic.Runtime.TrulicBytes Sha256__Impl(global::Trulic.Runtime.TrulicBytes data);", code);
        Assert.Contains("public static global::Trulic.Runtime.Result<global::Trulic.Runtime.TrulicBytes, global::Trulic.Runtime.ExternFault> Sha256(global::Trulic.Runtime.TrulicBytes data)", code);
        Assert.Contains("return global::Trulic.Runtime.Result.Ok<global::Trulic.Runtime.TrulicBytes, global::Trulic.Runtime.ExternFault>(Sha256__Impl(data));", code);
    }

    [Fact]
    public void ExternFunction_BareExtern_EmitsInternalAccessibility()
    {
        var code = EmitFunction("""
            extern module Test.Externs impl "x.cs"
            extern Helper(x: Integer): Integer
            """);

        Assert.Contains("private static partial long Helper__Impl(long x);", code);
        Assert.Contains("internal static global::Trulic.Runtime.Result<long, global::Trulic.Runtime.ExternFault> Helper(long x)", code);
        Assert.DoesNotContain("public static Result<long, ExternFault> Helper", code);
    }

    [Fact]
    public void ExternFunction_WithCheckClause_EmitsGuardBeforeTry()
    {
        // Full CSharpEmitter path (not the bare FunctionEmitter helper): the
        // `.Length -> .Length` member mapping happens in the pre-emit rewrite.
        var module = TrulicParser.Parse("""
            extern module Test.Externs impl "x.cs"

            error HashError {
              WeakSalt(ActualLength: Integer, MinimumLength: Integer)
            }

            public extern Derive(password: String, salt: Bytes): Result<String, HashError>
              check salt.Length >= 8 rejects HashError.WeakSalt(salt.Length, 8)
            """);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.Contains("if (!((global::Trulic.Runtime.Internal.TrulicString.Length(salt) >= 8)))", code);
        Assert.Contains("return global::Trulic.Runtime.Result.Error<string, HashError>(HashError.WeakSalt(global::Trulic.Runtime.Internal.TrulicString.Length(salt), 8));", code);
        // The guard must precede the try/catch so a rejected input never
        // reaches the host implementation.
        var guardIndex = code.IndexOf("if (!((global::Trulic.Runtime.Internal.TrulicString.Length(salt) >= 8)))", StringComparison.Ordinal);
        var tryIndex = code.IndexOf("try", StringComparison.Ordinal);
        Assert.True(guardIndex >= 0 && tryIndex > guardIndex,
            $"Expected check guard before try/catch; guardIndex={guardIndex}, tryIndex={tryIndex}");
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
              check items.Length < 10
                rejects OrderError.TooManyItems(items.Length + 1, 10)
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

        var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("class Host {" + code + "}");
        var condition = Assert.Single(tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.IfStatementSyntax>()).Condition;
        Assert.Equal("!(global::Trulic.Runtime.Internal.Verification.VerificationContext.RecordGuard(0, 0, 1, (x >= 0)))", condition.ToString());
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
              check input.Length > 0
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
        Assert.Contains("return global::Trulic.Runtime.Internal.Verification.VerificationContext.Exited<global::Trulic.Runtime.DomainOutcome<string>, E>(__call, __stage, __line, global::Trulic.Runtime.Result.Error<global::Trulic.Runtime.DomainOutcome<string>, E>(E.Bad));", code);
        Assert.DoesNotContain(", __intents)", code.Substring(code.IndexOf("if (!", StringComparison.Ordinal), code.IndexOf("__Inner", StringComparison.Ordinal) - code.IndexOf("if (!", StringComparison.Ordinal)));
    }

    [Fact]
    public void FunctionCheckClause_WithoutRejects_EmitsThrowStatement()
    {
        // A function with a check clause but no top-level rejects cannot
        // produce a typed Result.Error, so codegen falls back to a throw.
        // The throw must be a standalone statement — `return throw …` is
        // not valid C#.
        var module = TrulicParser.Parse("""
            module Test.F

            error E { Bad }

            pure Check(x: Integer): Integer
              check x >= 0
                rejects E.Bad
            {
              return x;
            }
            """);
        var code = string.Join("\n", CSharpEmitter.Emit(module).Select(o => o.SourceText));

        Assert.DoesNotContain("return throw", code);
        Assert.Contains("object? __checkSubject = global::Trulic.Runtime.Internal.Verification.VerificationContext.EnterThrowingCheck(\"Test.F.Check\");", code);
        Assert.Contains("throw global::Trulic.Runtime.Internal.Verification.VerificationContext.ThrowingCheck(__checkSubject, E.Bad);", code);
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
              using [Moment, CauseId]
            {
              return value;
            }
            """);

        // The docs must match ADR-0011: capabilities are required host-supplied
        // parameters with no manufactured default, so no wording may promise an
        // injected fallback (UtcNow / fresh Guid / 0) — the sibling
        // ContextualFunction_WithMoment test bans those strings outright.
        Assert.Contains("/// <param name=\"moment\"><c>Moment</c> capability: "
            + "the frozen UTC instant for this operation. A required host-supplied "
            + "value — the domain never reads the clock itself (ADR-0011).</param>", code);
        Assert.Contains("/// <param name=\"causeId\"><c>CauseId</c> capability: "
            + "the correlation id linking any emitted events back to their cause. "
            + "A required host-supplied value — the domain never generates identity "
            + "itself (ADR-0011).</param>", code);
        // Exactly one <param> per capability — no docs for user parameters here.
        Assert.Equal(2, code.Split("<param name=", StringSplitOptions.None).Length - 1);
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
